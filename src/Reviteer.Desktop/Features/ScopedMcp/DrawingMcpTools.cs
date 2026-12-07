using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.ConversionPipeline;

namespace Reviteer.Desktop.Features.ScopedMcp;

/// <summary>
/// Read-only <c>reviteer.drawing.*</c> tool: one instance per query. The host keeps the full parsed drawing for the
/// session; the model pulls paged slices (at most <see cref="MaxResponseBytes"/> each). Parsed content may be sent only
/// with the user's consent; the DWG/RVT binary never leaves the machine (NFR-14).
/// </summary>
public sealed class DrawingMcpTool(
    McpScopeRegistry registry,
    PreviewSession session,
    string name,
    string description,
    Func<RawCadGraph, McpDrawingQueryRequest, IReadOnlyList<string>> query) : IScopedMcpTool
{
    public const int MaxResponseBytes = 8 * 1024;
    public const int DefaultPageSize = 40;
    public const int MaxPageSize = 100;

    public McpToolDescriptor Descriptor { get; } = new(name, description, IsMutation: false, RequiresUserApproval: false);

    public Task<McpToolCallResponse> ExecuteAsync(McpToolCallRequest request, CancellationToken cancellationToken)
    {
        var args = string.IsNullOrWhiteSpace(request.ArgumentsJson)
            ? throw new McpToolException("INVALID_ARGUMENT", "ArgumentsJson with fileScopeId is required.")
            : JsonSerializer.Deserialize<McpDrawingQueryRequest>(request.ArgumentsJson, ScopedMcpInputGuard.WebInputOptions)
              ?? throw new McpToolException("INVALID_ARGUMENT", "ArgumentsJson is invalid.");
        var (scope, _, preview, revision) = ActivePreviewScopeHelper.CaptureValidated(
            registry, session, args.FileScopeId, args.ExpectedRevision, expectedFingerprint: null);
        if (args.Layer is { Length: > 128 } || args.Layer?.Any(char.IsControl) == true)
            throw new McpToolException("INVALID_ARGUMENT", "Invalid CAD layer name.");
        if (args.BboxMm is { } box && (box.Count != 4 || box.Any(v => !double.IsFinite(v))))
            throw new McpToolException("INVALID_ARGUMENT", "bboxMm needs four finite numbers: minX, minY, maxX, maxY.");
        var all = query(preview.RawCadGraph, args);
        var pageSize = args.PageSize <= 0 ? DefaultPageSize : Math.Min(args.PageSize, MaxPageSize);
        var page = Math.Max(0, args.Page);
        var items = DrawingQueries.Cap(all, page * pageSize, pageSize, MaxResponseBytes - 400, out var hasMore);
        var response = new McpDrawingQueryResponse(scope.FileScopeId, revision, Descriptor.Name, items, all.Count, page, hasMore);
        return Task.FromResult(new McpToolCallResponse(true, Descriptor.Name,
            PayloadJson: JsonSerializer.Serialize(response, ReviteerJsonContext.Default.McpDrawingQueryResponse),
            Truncated: hasMore, TotalCount: all.Count, ReturnedCount: items.Count));
    }

    internal static IEnumerable<DrawingMcpTool> CreateAll(McpScopeRegistry registry, PreviewSession session)
    {
        DrawingMcpTool Make(string n, string d, Func<RawCadGraph, McpDrawingQueryRequest, IReadOnlyList<string>> q) => new(registry, session, n, d, q);
        yield return Make("reviteer.drawing.overview",
            "Whole-drawing overview from the full parsed drawing: units, layer/entity/block counts, extent, entity-type mix, xrefs and parse diagnostics. Start here.",
            (g, _) => DrawingQueries.Overview(g));
        yield return Make("reviteer.drawing.layers",
            "List every CAD layer with entity count and type mix, largest first. Paged (page, pageSize).",
            (g, _) => DrawingQueries.Layers(g));
        yield return Make("reviteer.drawing.entities",
            "List entities (id, type, layer, coordinates in mm, text or block name), filtered by layer, kind (text, block, line, polyline, arc, circle...) and bboxMm [minX,minY,maxX,maxY]. Paged.",
            (g, a) => DrawingQueries.Entities(g, a.Layer, a.Kind, a.BboxMm));
        yield return Make("reviteer.drawing.texts",
            "List text, mtext and block attribute values with position and height, filtered by layer and a case-insensitive regex or substring pattern. Paged.",
            (g, a) => DrawingQueries.Texts(g, a.Layer, a.Pattern));
        yield return Make("reviteer.drawing.blocks",
            "List block definitions with insert counts, layers used, content mix, attributes and xref flag, filtered by a name pattern. Paged.",
            (g, a) => DrawingQueries.Blocks(g, a.Pattern));
        yield return Make("reviteer.drawing.nearby",
            "List entities within radiusMm of the point (x, y) in mm, nearest first. Use it to find which texts label which geometry. Paged.",
            (g, a) => a.X is { } x && a.Y is { } y && double.IsFinite(x) && double.IsFinite(y)
                ? DrawingQueries.Nearby(g, x, y, a.RadiusMm ?? 1000)
                : throw new McpToolException("INVALID_ARGUMENT", "x and y (mm) are required."));
        yield return Make("reviteer.drawing.measure",
            "Parallel line-pair count and spacing histogram (20 mm bins) for a layer (or the whole drawing): the wall-thickness evidence.",
            (g, a) => DrawingQueries.Measure(g, a.Layer));
    }
}
