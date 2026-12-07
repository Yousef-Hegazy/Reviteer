using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.ConversionPipeline;
using Reviteer.Enrichment.Features.ConversionSkills;
using Reviteer.Standards.Features.ProfileLoader;

namespace Reviteer.Desktop.Features.AiProviders;

public sealed partial class GuidedQuestionService
{
    private sealed record BuildElementSource(string Id, string Category, IReadOnlyList<string> Layers,
        IReadOnlyList<string> SourceElementIds);
    private sealed record ProfileRule(string Category, string Layer);
    private sealed record GuidedMappingEvidence(
        IReadOnlyList<string> BuiltCategories,
        GuidedMappingSource Source,
        int VerifiedProfileMappingCount,
        int VerifiedOverrideMappingCount,
        IReadOnlyList<ConversionEvidence> Evidence,
        IReadOnlySet<string> VerifiedProfileEvidenceIds,
        IReadOnlyDictionary<string, string> ProfileLayerByEvidenceId,
        IReadOnlyDictionary<string, IReadOnlyList<string>> SourceElementIdsByEvidenceId,
        IReadOnlySet<string> OverriddenProfileEvidenceIds);

    private async Task<GuidedMappingEvidence> BuildGuidedMappingEvidenceAsync(
        ConversionPreview current,
        ConversionRequest request,
        CancellationToken token)
    {
        var elements = GetBuildElementSources(current);
        var profileRules = await LoadProfileRulesAsync(request.ProfilePath, token).ConfigureAwait(false);
        ConversionOverrides settings = ConversionOverrides.Empty;
        if (overrideStore is not null)
        {
            try
            {
                settings = await overrideStore.LoadAsync(request, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException
                or UnauthorizedAccessException or JsonException)
            {
                settings = ConversionOverrides.Empty;
            }
        }

        var profileMatched = elements.Where(element => profileRules.Any(rule =>
                rule.Category == element.Category && element.Layers.Any(layer => LayerRuleMatches(rule.Layer, layer))))
            .ToArray();
        var overrideMatched = elements.Where(element => settings.Tier1.Any(item =>
                !string.Equals(item.Category, "Ignore", StringComparison.OrdinalIgnoreCase) &&
                NormalizeCategory(item.Category) == element.Category &&
                (element.Layers.Contains(item.CadLayer, StringComparer.OrdinalIgnoreCase) ||
                 string.Equals(item.ElementId, element.Id, StringComparison.Ordinal) ||
                 string.Equals(item.ElementId, element.Id.Split(':')[0], StringComparison.Ordinal))))
            .ToArray();

        var mappingPairs = profileMatched.SelectMany(element => profileRules
                .Where(rule => rule.Category == element.Category && element.Layers.Any(layer => LayerRuleMatches(rule.Layer, layer)))
                .Select(rule => (rule.Category, rule.Layer)))
            .Distinct()
            .OrderBy(item => item.Category, StringComparer.Ordinal)
            .ThenBy(item => item.Layer, StringComparer.OrdinalIgnoreCase)
            .Take(24)
            .ToArray();
        var evidence = mappingPairs.Select(mapping => new ConversionEvidence(
                StableEvidenceId("profile-map", mapping.Category.ToUpperInvariant(), mapping.Layer.Trim().ToUpperInvariant()),
                DecisionFor(mapping.Category),
                $"Existing profile rule: CAD layer '{mapping.Layer}' maps to {mapping.Category}."))
            .ToArray();
        var profileLayers = mappingPairs.ToDictionary(
            mapping => StableEvidenceId("profile-map", mapping.Category.ToUpperInvariant(), mapping.Layer.Trim().ToUpperInvariant()),
            mapping => mapping.Layer,
            StringComparer.Ordinal);
        var sourceElementIds = mappingPairs.ToDictionary(
            mapping => StableEvidenceId("profile-map", mapping.Category.ToUpperInvariant(), mapping.Layer.Trim().ToUpperInvariant()),
            mapping => (IReadOnlyList<string>)current.RawCadGraph.Entities
                .Where(entity => LayerRuleMatches(mapping.Layer, entity.Layer))
                .Select(entity => entity.Id).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
            StringComparer.Ordinal);
        var source = (profileMatched.Length > 0, overrideMatched.Length > 0) switch
        {
            (true, true) => GuidedMappingSource.ExistingProfileRulesAndReviewedOverrides,
            (true, false) => GuidedMappingSource.ExistingProfileRules,
            (false, true) => GuidedMappingSource.ReviewedLocalOverrides,
            _ => GuidedMappingSource.Unknown
        };
        var builtCategories = elements.Select(element => element.Category)
            .Distinct(StringComparer.Ordinal).OrderBy(category => category, StringComparer.Ordinal).ToArray();
        var verifiedEvidenceIds = evidence.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        var overriddenProfileEvidenceIds = profileRules
            .Where(rule => settings.Tier1.Any(item => string.Equals(item.CadLayer, rule.Layer, StringComparison.OrdinalIgnoreCase)))
            .Select(rule => StableEvidenceId("profile-map", rule.Category.ToUpperInvariant(), rule.Layer.Trim().ToUpperInvariant()))
            .ToHashSet(StringComparer.Ordinal);
        return new(builtCategories, source, profileMatched.Length, overrideMatched.Length, evidence, verifiedEvidenceIds,
            profileLayers, sourceElementIds, overriddenProfileEvidenceIds);
    }

    private async Task<IReadOnlyList<ProfileRule>> LoadProfileRulesAsync(string? profilePath, CancellationToken token)
    {
        if (profileLoader is null || string.IsNullOrWhiteSpace(profilePath) || !File.Exists(profilePath))
            return [];
        try
        {
            await using var stream = new FileStream(profilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            var profile = await profileLoader.LoadAsync(stream, token).ConfigureAwait(false);
            return FirmProfileValidator.GetMappings(profile.LayerMappings)
                .Where(mapping => mapping.Layers is not null)
                .SelectMany(mapping => mapping.Layers!.Select(layer => new ProfileRule(NormalizeCategory(mapping.Category), layer)))
                .ToArray();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException
            or ArgumentException or InvalidOperationException)
        {
            return [];
        }
    }

    private static List<BuildElementSource> GetBuildElementSources(ConversionPreview preview)
    {
        var entities = preview.RawCadGraph.Entities.GroupBy(entity => entity.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var model = preview.SemanticModel;
        var result = new List<BuildElementSource>();

        void Add(string id, string category, string? declaredLayer, IEnumerable<string?> sourceIds)
        {
            var layers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sourceElementIds = new HashSet<string>(StringComparer.Ordinal);
            if (!string.IsNullOrWhiteSpace(declaredLayer)) layers.Add(declaredLayer);
            foreach (var sourceId in sourceIds.Append(id))
            {
                if (sourceId is not null && entities.TryGetValue(sourceId, out var entity))
                {
                    sourceElementIds.Add(entity.Id);
                    if (!string.IsNullOrWhiteSpace(entity.Layer)) layers.Add(entity.Layer);
                }
            }
            if (sourceElementIds.Count == 0 && layers.Count > 0)
            {
                foreach (var entity in entities.Values.Where(entity => layers.Contains(entity.Layer)))
                    sourceElementIds.Add(entity.Id);
            }
            result.Add(new(id, category, layers.Order(StringComparer.OrdinalIgnoreCase).ToArray(),
                sourceElementIds.Order(StringComparer.Ordinal).ToArray()));
        }

        foreach (var wall in model.Walls) Add(wall.Id, "Walls", wall.SourceLayer, [wall.SourceEntityId]);
        foreach (var opening in model.Openings) Add(opening.Id, opening.Kind == OpeningKind.Door ? "Doors" : "Windows", null,
            opening.SourceEntityIds is { Count: > 0 } sourceIds ? sourceIds : [opening.SourceEntityId]);
        foreach (var column in model.Columns) Add(column.Id, "Columns", column.SourceLayer, []);
        foreach (var floor in model.FloorSlabs) Add(floor.Id, "Floors", null, []);
        foreach (var roof in model.Roofs) Add(roof.Id, "Roofs", null, []);
        foreach (var shaft in model.ShaftOpenings) Add(shaft.Id, "Shafts", null, []);
        foreach (var stair in model.Stairs) Add(stair.Id, "Stairs", stair.SourceLayer, stair.SourceEntityIds);
        return result;
    }

    /// <summary>Profile layer entries are exact names or wildcard/regex patterns.</summary>
    private static bool LayerRuleMatches(string rule, string layer) =>
        LayerNamePattern.IsPattern(rule)
            ? LayerNamePattern.Create(rule).IsMatch(layer)
            : string.Equals(rule, layer, StringComparison.OrdinalIgnoreCase);

    private static string NormalizeCategory(string category) => category switch
    {
        "WallsExterior" or "WallsInterior" or "WallsBoundary" or "CurtainWalls" or "Parapets" => "Walls",
        "Slabs" => "Floors",
        _ => category
    };

    private static ConversionDecision DecisionFor(string category) => category switch
    {
        "Doors" or "Windows" => ConversionDecision.Openings,
        "Floors" or "Roofs" or "Shafts" => ConversionDecision.SlabsAndVoids,
        "Stairs" => ConversionDecision.Stairs,
        _ => ConversionDecision.WallsAndFamilies
    };
}
