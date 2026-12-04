using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.ScopedMcp;

public interface IScopedMcpTool
{
    McpToolDescriptor Descriptor { get; }
    Task<McpToolCallResponse> ExecuteAsync(McpToolCallRequest request, CancellationToken cancellationToken);
}
