using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Reviteer.Contracts;

namespace Reviteer.RevitBridge.Features.NamedPipeServer;

/// <summary>
/// Asynchronous Windows Named Pipe IPC server secured via current-user SID ACLs (SEC-02).
/// </summary>
public sealed partial class RevitNamedPipeServer : IAsyncDisposable
{
    private readonly NamedPipeServerOptions _options;
    private readonly Dictionary<string, IRevitPipeCommandHandler> _handlers;
    private readonly ILogger<RevitNamedPipeServer> _logger;
    private readonly SemaphoreSlim _connectionSlots;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly ConcurrentDictionary<Task, byte> _activeConnections = new();

    private CancellationTokenSource? _serverCts;
    private Task? _acceptLoopTask;
    private bool _disposed;

    private static readonly TimeSpan MaxAcceptRetryDelay = TimeSpan.FromSeconds(5);

    public RevitNamedPipeServer(
        NamedPipeServerOptions options,
        IEnumerable<IRevitPipeCommandHandler> handlers,
        ILogger<RevitNamedPipeServer> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(handlers);
        ArgumentNullException.ThrowIfNull(logger);

        options.Validate();
        _options = options;
        _handlers = handlers.ToDictionary(h => h.Method, StringComparer.OrdinalIgnoreCase);
        _logger = logger;
        _connectionSlots = new SemaphoreSlim(options.MaxConcurrentInstances, options.MaxConcurrentInstances);
    }

    /// <summary>
    /// Starts the Named Pipe accept loop asynchronously without blocking the caller.
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_acceptLoopTask is not null)
            {
                return;
            }

            await _connectionSlots.WaitAsync(cancellationToken).ConfigureAwait(false);

            NamedPipeServerStream firstStream;
            try
            {
                firstStream = CreateServerStream();
            }
            catch
            {
                _connectionSlots.Release();
                throw;
            }

            _serverCts = new CancellationTokenSource();
            LogServerStarted(_logger, _options.PipeName, _options.MaxConcurrentInstances);
            _acceptLoopTask = Task.Run(() => AcceptLoopAsync(firstStream, _serverCts.Token), CancellationToken.None);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    /// <summary>
    /// Stops accepting new connections and waits briefly for active connections to drain.
    /// </summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        Task? acceptTask;
        CancellationTokenSource? cts;

        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            acceptTask = _acceptLoopTask;
            cts = _serverCts;
            _acceptLoopTask = null;
            _serverCts = null;
        }
        finally
        {
            _lifecycleGate.Release();
        }

        if (cts is not null)
        {
            await cts.CancelAsync().ConfigureAwait(false);
        }

        if (acceptTask is not null)
        {
            try
            {
                await acceptTask.WaitAsync(_options.ShutdownTimeout, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                LogShutdownTimedOut(_logger, _options.PipeName);
            }
            catch (OperationCanceledException)
            {
                // Expected during shutdown or caller cancellation.
            }
        }

        var remaining = _activeConnections.Keys.ToArray();
        if (remaining.Length > 0)
        {
            try
            {
                await Task.WhenAll(remaining).WaitAsync(_options.ShutdownTimeout, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                LogShutdownTimedOut(_logger, _options.PipeName);
            }
            catch (OperationCanceledException)
            {
                // Expected during shutdown.
            }
        }

        cts?.Dispose();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await StopAsync().ConfigureAwait(false);
        _connectionSlots.Dispose();
        _lifecycleGate.Dispose();
    }

    private async Task AcceptLoopAsync(NamedPipeServerStream initialStream, CancellationToken serverToken)
    {
        NamedPipeServerStream? pendingStream = initialStream;
        var retryDelay = _options.AcceptRetryDelay;

        try
        {
            while (!serverToken.IsCancellationRequested)
            {
                try
                {
                    await AcceptOnceAsync(pendingStream, serverToken).ConfigureAwait(false);
                    pendingStream = null;
                    retryDelay = _options.AcceptRetryDelay;
                }
                catch (OperationCanceledException) when (serverToken.IsCancellationRequested)
                {
                    pendingStream = null;
                    break;
                }
                catch (Exception ex)
                {
                    pendingStream = null;
                    LogAcceptLoopError(_logger, ex, _options.PipeName);
                    try
                    {
                        await Task.Delay(retryDelay, serverToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }

                    retryDelay = TimeSpan.FromTicks(Math.Min(retryDelay.Ticks * 2, MaxAcceptRetryDelay.Ticks));
                }
            }
        }
        finally
        {
            if (pendingStream is not null)
            {
                await pendingStream.DisposeAsync().ConfigureAwait(false);
                _connectionSlots.Release();
            }
        }
    }

    /// <summary>
    /// Accepts one connection. Owns the slot and <paramref name="pendingStream"/>; both are released on failure.
    /// </summary>
    private async Task AcceptOnceAsync(NamedPipeServerStream? pendingStream, CancellationToken serverToken)
    {
        if (pendingStream is null)
        {
            await _connectionSlots.WaitAsync(serverToken).ConfigureAwait(false);
            try
            {
                pendingStream = CreateServerStream();
            }
            catch
            {
                _connectionSlots.Release();
                throw;
            }
        }

        try
        {
            await pendingStream.WaitForConnectionAsync(serverToken).ConfigureAwait(false);
        }
        catch
        {
            await pendingStream.DisposeAsync().ConfigureAwait(false);
            _connectionSlots.Release();
            throw;
        }

        var connectionTask = HandleConnectionWithSlotReleaseAsync(pendingStream, serverToken);
        _activeConnections[connectionTask] = 0;
        _ = connectionTask.ContinueWith(
            t => _activeConnections.TryRemove(t, out _),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private async Task HandleConnectionWithSlotReleaseAsync(NamedPipeServerStream stream, CancellationToken serverToken)
    {
        try
        {
            await HandleConnectionAsync(stream, serverToken).ConfigureAwait(false);
        }
        finally
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            _connectionSlots.Release();
        }
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream stream, CancellationToken serverToken)
    {
        while (!serverToken.IsCancellationRequested && stream.IsConnected)
        {
            IpcRequestEnvelope? request;
            try
            {
                request = await PipeFrameCodec.ReadRequestAsync(
                    stream,
                    _options.MaxPayloadBytes,
                    _options.IdleReadTimeout,
                    serverToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (serverToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or EndOfStreamException or IOException or TimeoutException)
            {
                LogProtocolViolation(_logger, ex, _options.PipeName);
                break;
            }

            if (request is null)
            {
                break;
            }

            var response = await DispatchRequestAsync(request, serverToken).ConfigureAwait(false);

            try
            {
                await PipeFrameCodec.WriteResponseAsync(
                    stream,
                    response,
                    _options.MaxPayloadBytes,
                    serverToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (serverToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                LogResponseWriteError(_logger, ex, request.Method);
                break;
            }
        }
    }

    private async Task<IpcResponseEnvelope> DispatchRequestAsync(
        IpcRequestEnvelope request,
        CancellationToken serverToken)
    {
        if (!_handlers.TryGetValue(request.Method, out var handler))
        {
            return new IpcResponseEnvelope(
                Id: request.Id,
                Ok: false,
                Error: "Unknown IPC method.");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
        var requestTimeout = string.Equals(request.Method, "buildModel", StringComparison.Ordinal)
            ? _options.BuildRequestTimeout
            : _options.RequestTimeout;
        timeoutCts.CancelAfter(requestTimeout);

        try
        {
            return await handler.HandleAsync(request, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (TimeoutException ex) when (ex.Message.StartsWith("OUTCOME_UNKNOWN", StringComparison.Ordinal))
        {
            return new IpcResponseEnvelope(
                Id: request.Id,
                Ok: false,
                Error: "IPC_OUTCOME_UNKNOWN: Revit is still working on this request; its result is unknown. Check Revit before retrying.");
        }
        catch (OperationCanceledException) when (serverToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new IpcResponseEnvelope(
                Id: request.Id,
                Ok: false,
                Error: $"{ErrorCodes.Timeout}: IPC method '{request.Method}' timed out after {requestTimeout.TotalSeconds:F1}s.");
        }
        catch (Exception ex)
        {
            LogHandlerError(_logger, ex, request.Method);
            return new IpcResponseEnvelope(
                Id: request.Id,
                Ok: false,
                Error: ex is ArgumentException or JsonException
                    ? $"{ErrorCodes.InvalidRequest}: The request was rejected. See the RevitBridge log for details."
                    : $"{ErrorCodes.HandlerFailed}: The command failed. See the RevitBridge log for details.");
        }
    }

    private static class ErrorCodes
    {
        public const string Timeout = "IPC_TIMEOUT";
        public const string InvalidRequest = "IPC_INVALID_REQUEST";
        public const string HandlerFailed = "IPC_HANDLER_FAILED";
    }

    /// <summary>Test seam: replaces stream creation.</summary>
    internal Func<NamedPipeServerStream>? StreamFactoryOverride { get; set; }

    private NamedPipeServerStream CreateServerStream()
    {
        if (StreamFactoryOverride is { } factory)
        {
            return factory();
        }

        var currentUserSid = WindowsIdentity.GetCurrent().User
            ?? throw new InvalidOperationException("Unable to resolve the current Windows user SID.");

        var pipeSecurity = PipeSecurityFactory.CreateCurrentUserPipeSecurity(currentUserSid);

        return NamedPipeServerStreamAcl.Create(
            pipeName: _options.PipeName,
            direction: PipeDirection.InOut,
            maxNumberOfServerInstances: _options.MaxConcurrentInstances,
            transmissionMode: PipeTransmissionMode.Byte,
            options: PipeOptions.Asynchronous,
            inBufferSize: 0,
            outBufferSize: 0,
            pipeSecurity: pipeSecurity);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "RevitBridge Named Pipe server started on '{PipeName}' (max instances: {MaxInstances}).")]
    private static partial void LogServerStarted(ILogger logger, string pipeName, int maxInstances);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Timed out draining Named Pipe server '{PipeName}' during shutdown.")]
    private static partial void LogShutdownTimedOut(ILogger logger, string pipeName);

    [LoggerMessage(Level = LogLevel.Error, Message = "Unhandled error in Named Pipe accept loop for '{PipeName}'.")]
    private static partial void LogAcceptLoopError(ILogger logger, Exception ex, string pipeName);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Closing Named Pipe connection on '{PipeName}' due to invalid frame or disconnect.")]
    private static partial void LogProtocolViolation(ILogger logger, Exception ex, string pipeName);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed writing Named Pipe response for method '{Method}'.")]
    private static partial void LogResponseWriteError(ILogger logger, Exception ex, string method);

    [LoggerMessage(Level = LogLevel.Error, Message = "Error executing Named Pipe command '{Method}'.")]
    private static partial void LogHandlerError(ILogger logger, Exception ex, string method);
}
