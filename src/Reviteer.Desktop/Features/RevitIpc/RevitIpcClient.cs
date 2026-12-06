using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.RevitIpc;

/// <summary>
/// Non-blocking Named Pipe client connecting to RevitBridge with CurrentUserOnly security, timeouts, and source-generated JSON framing.
/// </summary>
public sealed partial class RevitIpcClient : IRevitIpcClient, IAsyncDisposable
{
    private readonly RevitIpcOptions _options;
    private readonly ILogger<RevitIpcClient> _logger;

    // Long-running commands (build) get their own connection so status checks, pings and
    // cancel requests never queue behind a build on a shared lock.
    private readonly Lane _control = new();
    private readonly Lane _build = new();
    private bool _disposed;

    private sealed class Lane
    {
        public SemaphoreSlim IoLock { get; } = new(1, 1);
        public NamedPipeClientStream? Stream { get; set; }
    }

    private static bool IsBuildMethod(string method) =>
        string.Equals(method, "buildModel", StringComparison.Ordinal);

    public RevitIpcClient(RevitIpcOptions options, ILogger<RevitIpcClient> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        options.Validate();
        _options = options;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<IpcResponseEnvelope> SendAsync(
        IpcRequestEnvelope request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Method);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var isBuild = IsBuildMethod(request.Method);
        var lane = isBuild ? _build : _control;
        var timeout = isBuild ? _options.BuildRequestTimeout : _options.RequestTimeout;
        await lane.IoLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var wasReused = lane.Stream is { IsConnected: true };
            var stream = await EnsureConnectedAsync(lane, cancellationToken).ConfigureAwait(false);

            try
            {
                return await SendOnStreamAsync(lane, stream, request, timeout, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (wasReused && ex is IOException or EndOfStreamException && !RevitIpcFailureClassifier.IsOutcomeUnknownFailure(ex))
            {
                LogReconnectingStalePipe(_logger, ex, _options.PipeName);
                await ResetConnectionAsync(lane).ConfigureAwait(false);

                stream = await EnsureConnectedAsync(lane, cancellationToken).ConfigureAwait(false);
                return await SendOnStreamAsync(lane, stream, request, timeout, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            lane.IoLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<PongResponse> PingAsync(
        string? clientTimestamp = null,
        CancellationToken cancellationToken = default)
    {
        var payload = new PingPayload(clientTimestamp ?? DateTimeOffset.UtcNow.ToString("O"));
        var pong = await SendCommandAsync(
            method: "ping",
            payload: payload,
            requestTypeInfo: ReviteerJsonContext.Default.PingPayload,
            responseTypeInfo: ReviteerJsonContext.Default.PongResponse,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return pong ?? throw new RevitIpcException("RevitBridge returned an empty pong payload.");
    }

    /// <inheritdoc />
    public async Task<TResponse?> SendCommandAsync<TRequest, TResponse>(
        string method,
        TRequest payload,
        JsonTypeInfo<TRequest> requestTypeInfo,
        JsonTypeInfo<TResponse> responseTypeInfo,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ArgumentNullException.ThrowIfNull(requestTypeInfo);
        ArgumentNullException.ThrowIfNull(responseTypeInfo);

        var payloadJson = payload is null
            ? null
            : JsonSerializer.Serialize(payload, requestTypeInfo);

        var request = new IpcRequestEnvelope(
            Id: Guid.NewGuid().ToString("N"),
            Method: method,
            PayloadJson: payloadJson);

        var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.Ok)
        {
            throw new RevitIpcException(response.Error ?? $"RevitBridge rejected IPC method '{method}'.");
        }

        if (string.IsNullOrWhiteSpace(response.PayloadJson))
        {
            return default;
        }

        return JsonSerializer.Deserialize(response.PayloadJson, responseTypeInfo);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var lane in new[] { _control, _build })
        {
            await lane.IoLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                await ResetConnectionAsync(lane).ConfigureAwait(false);
            }
            finally
            {
                lane.IoLock.Release();
                lane.IoLock.Dispose();
            }
        }
    }

    private async Task<NamedPipeClientStream> EnsureConnectedAsync(Lane lane, CancellationToken cancellationToken)
    {
        if (lane.Stream is { IsConnected: true } existing)
        {
            return existing;
        }

        await ResetConnectionAsync(lane).ConfigureAwait(false);

        var clientStream = new NamedPipeClientStream(
            serverName: ".",
            pipeName: _options.PipeName,
            direction: PipeDirection.InOut,
            options: PipeOptions.Asynchronous);

        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        connectCts.CancelAfter(_options.ConnectTimeout);

        try
        {
            await clientStream.ConnectAsync(connectCts.Token).ConfigureAwait(false);
            ValidateServerPipeOwnership(clientStream);
            lane.Stream = clientStream;
            LogConnected(_logger, _options.PipeName);
            return clientStream;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            await clientStream.DisposeAsync().ConfigureAwait(false);
            var timeout = new TimeoutException(
                $"Timed out after {_options.ConnectTimeout.TotalSeconds:F1}s connecting to RevitBridge pipe '{_options.PipeName}'.");
            RevitIpcFailureClassifier.MarkConnectFailure(timeout);
            throw timeout;
        }
        catch (Exception ex)
        {
            await clientStream.DisposeAsync().ConfigureAwait(false);
            if (ex is not OperationCanceledException)
            {
                RevitIpcFailureClassifier.MarkConnectFailure(ex);
            }

            throw;
        }
    }

    private async Task<IpcResponseEnvelope> SendOnStreamAsync(
        Lane lane,
        NamedPipeClientStream stream,
        IpcRequestEnvelope request,
        TimeSpan requestTimeout,
        CancellationToken cancellationToken)
    {
        using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        requestCts.CancelAfter(requestTimeout);
        var requestDispatched = false;

        try
        {
            await PipeClientFrameCodec.WriteRequestAsync(
                stream,
                request,
                _options.MaxPayloadBytes,
                requestCts.Token).ConfigureAwait(false);
            requestDispatched = true;

            var response = await PipeClientFrameCodec.ReadResponseAsync(
                stream,
                _options.MaxPayloadBytes,
                requestCts.Token).ConfigureAwait(false);

            if (!string.Equals(response.Id, request.Id, StringComparison.Ordinal))
            {
                var mismatch = new RevitIpcException(
                    $"Mismatched IPC response id '{response.Id}' for request '{request.Id}'.");
                RevitIpcFailureClassifier.MarkAfterDispatchFailure(mismatch);
                throw mismatch;
            }

            return response;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            await ResetConnectionAsync(lane).ConfigureAwait(false);
            var timeout = new TimeoutException(
                $"IPC request '{request.Method}' timed out after {requestTimeout.TotalSeconds:F1}s.");
            if (requestDispatched)
            {
                RevitIpcFailureClassifier.MarkAfterDispatchFailure(timeout);
            }

            throw timeout;
        }
        catch (Exception ex)
        {
            await ResetConnectionAsync(lane).ConfigureAwait(false);
            if (requestDispatched && ex is not OperationCanceledException)
            {
                RevitIpcFailureClassifier.MarkAfterDispatchFailure(ex);
            }

            throw;
        }
    }

    private static void ValidateServerPipeOwnership(NamedPipeClientStream clientStream)
    {
        var currentUserSid = WindowsIdentity.GetCurrent().User
            ?? throw new InvalidOperationException("Unable to resolve the current Windows user SID.");

        var pipeSecurity = clientStream.GetAccessControl();
        var ownerSid = pipeSecurity.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;

        if (ownerSid is null || !currentUserSid.Equals(ownerSid))
        {
            throw new UnauthorizedAccessException(
                "Could not connect to the RevitBridge pipe because it is not owned by the current Windows user SID.");
        }
    }

    private static async Task ResetConnectionAsync(Lane lane)
    {
        if (lane.Stream is not null)
        {
            await lane.Stream.DisposeAsync().ConfigureAwait(false);
            lane.Stream = null;
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Connected to RevitBridge Named Pipe '{PipeName}'.")]
    private static partial void LogConnected(ILogger logger, string pipeName);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Reconnecting stale RevitBridge Named Pipe '{PipeName}'.")]
    private static partial void LogReconnectingStalePipe(ILogger logger, Exception ex, string pipeName);
}
