using Reviteer.Contracts;
using Reviteer.Enrichment.Features.PreflightDiagnostics;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public sealed record QaSourceEvidence(string Id, string FileName, string Layer, string? Region, string Status, Point3? Location, string? Warning);

internal static class QaSourceAccounting
{
    public static IReadOnlyList<QaSourceEvidence> Capture(IReadOnlyList<RawCadGraph> graphs,
        IReadOnlyList<PreflightDiagnostic> diagnostics, IReadOnlyList<string> warnings, IReadOnlyList<RevitBuildElementEvidence>? elements,
        ConversionOverrides settings, CadCoordinationDecision coordination)
    {
        var matched = (elements ?? []).SelectMany(row => row.SourceIds.Select(id => (Id: id, Row: row)))
            .ToLookup(item => item.Id, item => item.Row, StringComparer.Ordinal);
        var issues = diagnostics.ToLookup(row => row.ElementId, StringComparer.Ordinal);
        const string droppedPrefix = "Dropped entity ";
        var dropped = warnings.Where(message => message.StartsWith(droppedPrefix, StringComparison.Ordinal))
            .Select(message => (Message: message, End: message.IndexOf(" on layer '", StringComparison.Ordinal)))
            .Where(item => item.End > droppedPrefix.Length)
            .ToLookup(item => item.Message[droppedPrefix.Length..item.End], item => item.Message, StringComparer.Ordinal);
        var excluded = settings.ExcludedElementIds;
        var regions = (coordination.Regions ?? []).ToLookup(a => a.FileName, StringComparer.OrdinalIgnoreCase);
        return graphs.SelectMany(graph => graph.Entities.Select(entity =>
        {
            var output = matched[entity.Id];
            var disposition = (settings.TextDispositions ?? []).LastOrDefault(rule =>
                rule.ApplyToLayer ? rule.CadLayer == entity.Layer : rule.ElementId == entity.Id)?.Disposition;
            var warning = dropped[entity.Id].FirstOrDefault();
            var status = excluded?.Contains(entity.Id) == true || disposition == CadTextDisposition.Ignore ? "Ignored"
                : disposition is CadTextDisposition.ReferenceOnly or CadTextDisposition.HeightAnnotation ? "ReferenceOnly"
                : output.Any(row => row.CreatedElementId is not null) ? "Converted"
                : output.Any() ? "Failed"
                : warning?.Contains(": Unsupported", StringComparison.Ordinal) == true ? "Unsupported"
                : issues[entity.Id].Any(issue => issue.Severity != PreflightSeverity.Green) ? "Unresolved"
                : "Untracked";
            var position = entity.Points.Count == 0 ? null : entity.Points[0];
            var region = position is null ? null : regions[graph.SourceFileName].FirstOrDefault(r =>
                position.X >= r.BoundsMinMm.X && position.X <= r.BoundsMaxMm.X &&
                position.Y >= r.BoundsMinMm.Y && position.Y <= r.BoundsMaxMm.Y);
            return new QaSourceEvidence(entity.Id, graph.SourceFileName, entity.Layer, region?.RegionId, status, position, warning);
        })).ToArray();
    }
}
