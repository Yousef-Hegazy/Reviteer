using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.Health;

/// <summary>
/// Marker interface for IPC handlers whose execution must remain strictly ordered
/// relative to other state-mutating requests.
/// </summary>
public interface IOrderedIpcRequestHandler : IIpcRequestHandler
{
    /// <summary>
    /// Optional synchronous hook called on the IPC reader loop in arrival order
    /// before queuing onto the ordered mutation lane.
    /// </summary>
    void PrepareForDispatch() { }
}

/// <summary>
/// Non-blocking Channel-backed IPC dispatcher routing Photino messages to vertical slice handlers.
/// Non-mutating requests dispatch concurrently so slow probes or large responses do not stall the queue,
/// while ordered mutation handlers execute sequentially in arrival order.
/// </summary>
public sealed partial class IpcDispatcher
{
    private sealed record QueuedIncoming(string RawMessage, long EnqueuedTimestamp);

    private readonly Channel<QueuedIncoming> _incomingMessages = Channel.CreateUnbounded<QueuedIncoming>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false
    });

    private readonly Dictionary<string, IIpcRequestHandler> _handlers;
    private readonly ILogger<IpcDispatcher> _logger;
    private readonly object _sendGate = new();
    private readonly object _tasksGate = new();
    private readonly HashSet<Task> _inFlightTasks = [];
    private static readonly bool EmitHostMetrics = string.Equals(
        Environment.GetEnvironmentVariable("REVITEER_IPC_METRICS"),
        "1",
        StringComparison.Ordinal);

    public IpcDispatcher(IEnumerable<IIpcRequestHandler> handlers, ILogger<IpcDispatcher> logger)
    {
        _handlers = handlers.ToDictionary(h => h.Method, StringComparer.OrdinalIgnoreCase);
        _logger = logger;
    }

    public void EnqueueRawMessage(string rawMessage)
    {
        if (!_incomingMessages.Writer.TryWrite(new QueuedIncoming(rawMessage, Stopwatch.GetTimestamp())))
        {
            LogEnqueueFailed(_logger);
        }
    }

    public void Complete() => _incomingMessages.Writer.TryComplete();

    public async Task RunAsync(Action<string> sendResponse, CancellationToken cancellationToken)
    {
        var mutationQueue = Channel.CreateUnbounded<Func<Task>>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = true
        });

        var mutationWorker = Task.Run(async () =>
        {
            await foreach (var work in mutationQueue.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    await work().ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // One failed item must never stall later ordered requests.
                    LogWorkerError(_logger, ex);
                }
            }
        }, cancellationToken);

        try
        {
            await foreach (var item in _incomingMessages.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                var parsed = ParseAndResolve(item.RawMessage);
                if (parsed.ErrorResponse is not null)
                {
                    SendResponseSerialized(parsed.ErrorResponse, sendResponse);
                    continue;
                }

                var request = parsed.Request!;
                var handler = parsed.Handler!;

                if (handler is IOrderedIpcRequestHandler ordered)
                {
                    try
                    {
                        ordered.PrepareForDispatch();
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        LogDispatchError(_logger, ex, request.Method);
                    }

                    await mutationQueue.Writer.WriteAsync(
                        () => ExecuteAndSendAsync(request, handler, item.EnqueuedTimestamp, sendResponse, cancellationToken),
                        cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    TrackTask(Task.Run(
                        () => ExecuteAndSendAsync(request, handler, item.EnqueuedTimestamp, sendResponse, cancellationToken),
                        CancellationToken.None));
                }
            }
        }
        finally
        {
            mutationQueue.Writer.TryComplete();
            try
            {
                await mutationWorker.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Expected on shutdown.
            }

            Task[] remaining;
            lock (_tasksGate)
            {
                remaining = [.. _inFlightTasks];
            }

            if (remaining.Length > 0)
            {
                try
                {
                    await Task.WhenAll(remaining).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    // Expected on shutdown.
                }
            }
        }
    }

    private (IpcRequestEnvelope? Request, IIpcRequestHandler? Handler, IpcResponseEnvelope? ErrorResponse) ParseAndResolve(string rawMessage)
    {
        IpcRequestEnvelope? request = null;
        try
        {
            request = JsonSerializer.Deserialize(rawMessage, ReviteerJsonContext.Default.IpcRequestEnvelope);
            if (request is null || string.IsNullOrWhiteSpace(request.Id) || string.IsNullOrWhiteSpace(request.Method))
            {
                return (null, null, new IpcResponseEnvelope(
                    Id: request?.Id ?? string.Empty,
                    Ok: false,
                    Error: "Invalid IPC request envelope."));
            }

            if (!_handlers.TryGetValue(request.Method, out var handler))
            {
                return (null, null, new IpcResponseEnvelope(
                    Id: request.Id,
                    Ok: false,
                    Error: $"Unknown IPC method '{request.Method}'."));
            }

            return (request, handler, null);
        }
        catch (Exception ex)
        {
            LogDispatchError(_logger, ex, request?.Method ?? "<unknown>");
            return (null, null, new IpcResponseEnvelope(
                Id: request?.Id ?? string.Empty,
                Ok: false,
                Error: SafeError(ex)));
        }
    }

    /// <summary>Exception text shown in the UI: never raw; paths, URLs and secrets are redacted.</summary>
    internal static string SafeError(Exception ex)
    {
        var redacted = HostRedactor.Redact(ex.Message);
        return string.IsNullOrWhiteSpace(redacted) ? "Request failed." : redacted;
    }

    private async Task ExecuteAndSendAsync(
        IpcRequestEnvelope request,
        IIpcRequestHandler handler,
        long enqueuedTimestamp,
        Action<string> sendResponse,
        CancellationToken cancellationToken)
    {
        var startTimestamp = Stopwatch.GetTimestamp();
        var queueWaitMs = Stopwatch.GetElapsedTime(enqueuedTimestamp, startTimestamp).TotalMilliseconds;
        IpcResponseEnvelope response;

        try
        {
            response = handler is IProgressIpcRequestHandler progressHandler
                ? await progressHandler.HandleAsync(request, payload => SendResponseSerialized(
                    new IpcResponseEnvelope($"progress-{request.Id}", true, payload), sendResponse),
                    cancellationToken).ConfigureAwait(false)
                : await handler.HandleAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            response = new IpcResponseEnvelope(
                Id: request.Id,
                Ok: false,
                Error: "Operation cancelled.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogDispatchError(_logger, ex, request.Method);
            response = new IpcResponseEnvelope(
                Id: request.Id,
                Ok: false,
                Error: SafeError(ex));
        }

        var handlerDoneTimestamp = Stopwatch.GetTimestamp();
        string responseJson;
        try
        {
            responseJson = JsonSerializer.Serialize(response, ReviteerJsonContext.Default.IpcResponseEnvelope);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogDispatchError(_logger, ex, request.Method);
            responseJson = JsonSerializer.Serialize(
                new IpcResponseEnvelope(request.Id, false, Error: "Response could not be serialized."),
                ReviteerJsonContext.Default.IpcResponseEnvelope);
        }

        var envelopeDoneTimestamp = Stopwatch.GetTimestamp();

        if (EmitHostMetrics)
        {
            var handlerMs = Stopwatch.GetElapsedTime(startTimestamp, handlerDoneTimestamp).TotalMilliseconds;
            var envelopeMs = Stopwatch.GetElapsedTime(handlerDoneTimestamp, envelopeDoneTimestamp).TotalMilliseconds;
            Console.Error.WriteLine(
                $"[ipc-metric] id={request.Id} method={request.Method} queueWaitMs={queueWaitMs:F2} handlerMs={handlerMs:F2} envelopeMs={envelopeMs:F2} payloadChars={response.PayloadJson?.Length ?? 0} envelopeChars={responseJson.Length}");
        }

        SafeSend(responseJson, sendResponse);
    }

    private void SendResponseSerialized(IpcResponseEnvelope response, Action<string> sendResponse)
    {
        try
        {
            SafeSend(JsonSerializer.Serialize(response, ReviteerJsonContext.Default.IpcResponseEnvelope), sendResponse);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogSendError(_logger, ex);
        }
    }

    private void SafeSend(string responseJson, Action<string> sendResponse)
    {
        try
        {
            lock (_sendGate)
            {
                sendResponse(responseJson);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogSendError(_logger, ex);
        }
    }

    private void TrackTask(Task task)
    {
        lock (_tasksGate)
        {
            _inFlightTasks.Add(task);
        }

        _ = task.ContinueWith(
            static (completed, state) =>
            {
                var self = (IpcDispatcher)state!;
                lock (self._tasksGate)
                {
                    self._inFlightTasks.Remove(completed);
                }
            },
            this,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to enqueue incoming IPC message.")]
    private static partial void LogEnqueueFailed(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to send IPC response.")]
    private static partial void LogSendError(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Ordered IPC work item failed.")]
    private static partial void LogWorkerError(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Error dispatching IPC request {Method}")]
    private static partial void LogDispatchError(ILogger logger, Exception ex, string method);
}
