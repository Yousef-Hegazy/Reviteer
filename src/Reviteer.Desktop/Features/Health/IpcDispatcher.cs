using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.Health;

/// <summary>
/// Non-blocking Channel-backed IPC dispatcher routing Photino messages to vertical slice handlers.
/// </summary>
public sealed partial class IpcDispatcher
{
    private readonly Channel<string> _incomingMessages = Channel.CreateUnbounded<string>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false
    });

    private readonly Dictionary<string, IIpcRequestHandler> _handlers;
    private readonly ILogger<IpcDispatcher> _logger;

    public IpcDispatcher(IEnumerable<IIpcRequestHandler> handlers, ILogger<IpcDispatcher> logger)
    {
        _handlers = handlers.ToDictionary(h => h.Method, StringComparer.OrdinalIgnoreCase);
        _logger = logger;
    }

    public void EnqueueRawMessage(string rawMessage)
    {
        if (!_incomingMessages.Writer.TryWrite(rawMessage))
        {
            LogEnqueueFailed(_logger);
        }
    }

    public void Complete() => _incomingMessages.Writer.TryComplete();

    public async Task RunAsync(Action<string> sendResponse, CancellationToken cancellationToken)
    {
        await foreach (var rawMessage in _incomingMessages.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            var response = await DispatchSingleAsync(rawMessage, cancellationToken).ConfigureAwait(false);
            var responseJson = JsonSerializer.Serialize(response, ReviteerJsonContext.Default.IpcResponseEnvelope);
            sendResponse(responseJson);
        }
    }

    private async Task<IpcResponseEnvelope> DispatchSingleAsync(string rawMessage, CancellationToken cancellationToken)
    {
        IpcRequestEnvelope? request = null;
        try
        {
            request = JsonSerializer.Deserialize(rawMessage, ReviteerJsonContext.Default.IpcRequestEnvelope);
            if (request is null || string.IsNullOrWhiteSpace(request.Id) || string.IsNullOrWhiteSpace(request.Method))
            {
                return new IpcResponseEnvelope(
                    Id: request?.Id ?? string.Empty,
                    Ok: false,
                    Error: "Invalid IPC request envelope.");
            }

            if (!_handlers.TryGetValue(request.Method, out var handler))
            {
                return new IpcResponseEnvelope(
                    Id: request.Id,
                    Ok: false,
                    Error: $"Unknown IPC method '{request.Method}'.");
            }

            return await handler.HandleAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogDispatchError(_logger, ex, request?.Method ?? "<unknown>");
            return new IpcResponseEnvelope(
                Id: request?.Id ?? string.Empty,
                Ok: false,
                Error: ex.Message);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to enqueue incoming IPC message.")]
    private static partial void LogEnqueueFailed(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Error dispatching IPC request {Method}")]
    private static partial void LogDispatchError(ILogger logger, Exception ex, string method);
}
