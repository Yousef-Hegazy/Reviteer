using System.Text.Json;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.ScopedMcp;

public sealed class ScopedMcpToolHost
{
    private readonly Dictionary<string, IScopedMcpTool> _tools;
    private readonly IReadOnlyList<McpToolDescriptor> _descriptors;

    public ScopedMcpToolHost(IEnumerable<IScopedMcpTool> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        _tools = tools.ToDictionary(t => t.Descriptor.Name, StringComparer.Ordinal);
        _descriptors = _tools.Values
            .Select(t => t.Descriptor)
            .OrderBy(d => d.Name, StringComparer.Ordinal)
            .ToArray();
    }

    public IReadOnlyList<McpToolDescriptor> ListTools() => _descriptors;

    public async Task<McpToolCallResponse> InvokeAsync(
        McpToolCallRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.ToolName) || !_tools.TryGetValue(request.ToolName, out var tool))
        {
            return new McpToolCallResponse(
                Ok: false,
                ToolName: ScopedMcpInputGuard.SanitizeText(request.ToolName, 64),
                ErrorCode: "UNKNOWN_TOOL",
                ErrorMessage: $"Tool '{ScopedMcpInputGuard.SanitizeText(request.ToolName, 64)}' is not in the allowlisted Reviteer MCP toolset.");
        }

        try
        {
            return await tool.ExecuteAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (McpToolException ex)
        {
            return new McpToolCallResponse(
                Ok: false,
                ToolName: tool.Descriptor.Name,
                ErrorCode: ex.ErrorCode,
                ErrorMessage: ScopedMcpInputGuard.RedactPaths(ex.Message));
        }
        catch (JsonException ex)
        {
            return new McpToolCallResponse(
                Ok: false,
                ToolName: tool.Descriptor.Name,
                ErrorCode: "INVALID_ARGUMENT",
                ErrorMessage: ScopedMcpInputGuard.RedactPaths(ex.Message));
        }
        catch (UnauthorizedAccessException ex)
        {
            return new McpToolCallResponse(
                Ok: false,
                ToolName: tool.Descriptor.Name,
                ErrorCode: "UNAUTHORIZED_SCOPE",
                ErrorMessage: ScopedMcpInputGuard.RedactPaths(ex.Message));
        }
        catch (Exception ex)
        {
            return new McpToolCallResponse(
                Ok: false,
                ToolName: tool.Descriptor.Name,
                ErrorCode: "TOOL_EXECUTION_FAILED",
                ErrorMessage: ScopedMcpInputGuard.RedactPaths(ex.Message));
        }
    }
}
