using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.ConversionPipeline;

namespace Reviteer.Desktop.Features.ScopedMcp;

/// <summary>Read-only: per-layer raw drawing facts so the AI can check the app's classification.</summary>
public sealed class LayersSummaryMcpTool(McpScopeRegistry registry, PreviewSession session) : IScopedMcpTool
{
    public McpToolDescriptor Descriptor { get; } = new(
        Name: "reviteer.layers.summary",
        Description: "Get raw per-layer facts (entity type counts, up to 8 sample texts with heights, block names, bounding box, parallel line-pair spacing) for the reviewed drawing. Facts only; the DWG stays local.",
        IsMutation: false,
        RequiresUserApproval: false);

    public Task<McpToolCallResponse> ExecuteAsync(McpToolCallRequest request, CancellationToken cancellationToken)
    {
        var args = string.IsNullOrWhiteSpace(request.ArgumentsJson)
            ? throw new McpToolException("INVALID_ARGUMENT", "ArgumentsJson with fileScopeId is required.")
            : JsonSerializer.Deserialize<McpLayersRequest>(request.ArgumentsJson, ScopedMcpInputGuard.WebInputOptions)
              ?? throw new McpToolException("INVALID_ARGUMENT", "ArgumentsJson is invalid.");
        var (scope, _, preview, revision) = ActivePreviewScopeHelper.CaptureValidated(
            registry, session, args.FileScopeId, args.ExpectedRevision, expectedFingerprint: null);
        var all = LayerRawInventory.Summarize(preview.RawCadGraph);
        var max = ScopedMcpInputGuard.ClampLimit(args.MaxItems);
        var offset = ScopedMcpInputGuard.ClampOffset(args.Offset);
        var page = all.Skip(offset).Take(max).ToArray();
        var truncated = offset + page.Length < all.Count;
        var response = new McpLayersResponse(scope.FileScopeId, revision, page, all.Count, truncated);
        return Task.FromResult(new McpToolCallResponse(true, Descriptor.Name,
            PayloadJson: JsonSerializer.Serialize(response, ReviteerJsonContext.Default.McpLayersResponse),
            Truncated: truncated, TotalCount: all.Count, ReturnedCount: page.Length));
    }
}

public sealed class LayersSampleMcpTool(McpScopeRegistry registry, PreviewSession session) : IScopedMcpTool
{
    public McpToolDescriptor Descriptor { get; } = new(
        Name: "reviteer.layers.sample",
        Description: "Sample up to n entities of one kind (text, block, line, polyline, arc, circle...) from one CAD layer, with coordinates and text or block names.",
        IsMutation: false,
        RequiresUserApproval: false);

    public Task<McpToolCallResponse> ExecuteAsync(McpToolCallRequest request, CancellationToken cancellationToken)
    {
        var args = string.IsNullOrWhiteSpace(request.ArgumentsJson)
            ? throw new McpToolException("INVALID_ARGUMENT", "ArgumentsJson with fileScopeId and layer is required.")
            : JsonSerializer.Deserialize<McpLayerSampleRequest>(request.ArgumentsJson, ScopedMcpInputGuard.WebInputOptions)
              ?? throw new McpToolException("INVALID_ARGUMENT", "ArgumentsJson is invalid.");
        if (string.IsNullOrWhiteSpace(args.Layer) || args.Layer.Length > 128 || args.Layer.Any(char.IsControl))
            throw new McpToolException("INVALID_ARGUMENT", "Invalid CAD layer name.");
        var (scope, _, preview, revision) = ActivePreviewScopeHelper.CaptureValidated(
            registry, session, args.FileScopeId, args.ExpectedRevision, expectedFingerprint: null);
        var kind = ScopedMcpInputGuard.SanitizeText(args.Kind, 24);
        var items = LayerRawInventory.Sample(preview.RawCadGraph, args.Layer, kind, args.N);
        var total = preview.RawCadGraph.Entities.Count(e => string.Equals(e.Layer, args.Layer, StringComparison.OrdinalIgnoreCase));
        var response = new McpLayerSampleResponse(scope.FileScopeId, revision, ScopedMcpInputGuard.SanitizeText(args.Layer, 128), kind, items, total);
        return Task.FromResult(new McpToolCallResponse(true, Descriptor.Name,
            PayloadJson: JsonSerializer.Serialize(response, ReviteerJsonContext.Default.McpLayerSampleResponse),
            Truncated: items.Count < total, TotalCount: total, ReturnedCount: items.Count));
    }
}
