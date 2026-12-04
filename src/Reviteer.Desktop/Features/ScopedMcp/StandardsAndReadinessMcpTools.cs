using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.StandardsIpc;

namespace Reviteer.Desktop.Features.ScopedMcp;

public sealed class ReadinessCheckMcpTool(IRevitReadinessService readinessService) : IScopedMcpTool
{
    public McpToolDescriptor Descriptor { get; } = new(
        Name: "reviteer.readiness.check",
        Description: "Check local Revit Named Pipe readiness, Revit version, bridge protocol, and build capability.",
        IsMutation: false,
        RequiresUserApproval: false);

    public async Task<McpToolCallResponse> ExecuteAsync(McpToolCallRequest request, CancellationToken cancellationToken)
    {
        var result = await readinessService.CheckAsync(cancellationToken).ConfigureAwait(false);
        return new McpToolCallResponse(
            Ok: true,
            ToolName: Descriptor.Name,
            PayloadJson: JsonSerializer.Serialize(result, ReviteerJsonContext.Default.McpRevitReadinessResult));
    }
}

public sealed class StandardsListMcpTool(StandardsProfileStore profileStore) : IScopedMcpTool
{
    public McpToolDescriptor Descriptor { get; } = new(
        Name: "reviteer.standards.list",
        Description: "List authorized local standards profiles and built-in KSA/ISO presets without exposing filesystem paths.",
        IsMutation: false,
        RequiresUserApproval: false);

    public async Task<McpToolCallResponse> ExecuteAsync(McpToolCallRequest request, CancellationToken cancellationToken)
    {
        var args = string.IsNullOrWhiteSpace(request.ArgumentsJson)
            ? new McpListStandardsRequest()
            : JsonSerializer.Deserialize<McpListStandardsRequest>(request.ArgumentsJson, ScopedMcpInputGuard.WebInputOptions)
              ?? new McpListStandardsRequest();
        var maxItems = ScopedMcpInputGuard.ClampLimit(args.MaxItems);
        var offset = ScopedMcpInputGuard.ClampOffset(args.Offset);

        var all = await profileStore.ListAllAsync(cancellationToken).ConfigureAwait(false);
        var page = all
            .Skip(offset)
            .Take(maxItems)
            .Select(p => new McpStandardsProfileDescriptor(
                ProfileId: p.Id,
                Name: ScopedMcpInputGuard.SanitizeText(p.Profile.Name, 128),
                Category: p.Category,
                Version: p.Version,
                IsReadOnlyPreset: p.IsReadOnlyPreset,
                CodeReference: p.Profile.ComplianceAdvisories?.CodeReference,
                LayerRuleCount: StandardsProfileHelper.CountLayerRules(p.Profile.LayerMappings)))
            .ToArray();

        var truncated = offset + page.Length < all.Count;
        var response = new McpListStandardsResponse(page, all.Count, page.Length, truncated);
        return new McpToolCallResponse(
            Ok: true,
            ToolName: Descriptor.Name,
            PayloadJson: JsonSerializer.Serialize(response, ReviteerJsonContext.Default.McpListStandardsResponse),
            Truncated: truncated,
            TotalCount: all.Count,
            ReturnedCount: page.Length);
    }
}

public sealed class StandardsGetMcpTool(StandardsProfileStore profileStore) : IScopedMcpTool
{
    public McpToolDescriptor Descriptor { get; } = new(
        Name: "reviteer.standards.get",
        Description: "Inspect defaults, compliance rules, and bounded layer mappings for an authorized standards profile.",
        IsMutation: false,
        RequiresUserApproval: false);

    public async Task<McpToolCallResponse> ExecuteAsync(McpToolCallRequest request, CancellationToken cancellationToken)
    {
        var args = string.IsNullOrWhiteSpace(request.ArgumentsJson)
            ? throw new McpToolException("INVALID_ARGUMENT", "ArgumentsJson with profileId is required.")
            : JsonSerializer.Deserialize<McpGetStandardsProfileRequest>(request.ArgumentsJson, ScopedMcpInputGuard.WebInputOptions)
              ?? throw new McpToolException("INVALID_ARGUMENT", "ArgumentsJson is invalid.");

        var profileId = ScopedMcpInputGuard.ValidateOpaqueId(args.ProfileId, "UNAUTHORIZED_PROFILE", nameof(args.ProfileId));
        var maxRules = ScopedMcpInputGuard.ClampLimit(args.MaxLayerRules);
        var offset = ScopedMcpInputGuard.ClampOffset(args.Offset);

        var all = await profileStore.ListAllAsync(cancellationToken).ConfigureAwait(false);
        var match = all.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase))
            ?? throw new McpToolException("UNAUTHORIZED_PROFILE", $"Standards profile '{profileId}' was not found.");

        var rules = StandardsProfileHelper.ExtractLayerRules(match.Profile.LayerMappings);
        var page = rules.Skip(offset).Take(maxRules).ToArray();
        var truncated = offset + page.Length < rules.Count;

        var response = new McpGetStandardsProfileResponse(
            ProfileId: match.Id,
            Name: ScopedMcpInputGuard.SanitizeText(match.Profile.Name, 128),
            Category: match.Category,
            Version: match.Version,
            IsReadOnlyPreset: match.IsReadOnlyPreset,
            Defaults: match.Profile.Defaults,
            ComplianceAdvisories: match.Profile.ComplianceAdvisories,
            LayerRules: page,
            FallbackFamily: match.Profile.FallbackFamily,
            TotalLayerRules: rules.Count,
            ReturnedLayerRules: page.Length,
            Truncated: truncated);

        return new McpToolCallResponse(
            Ok: true,
            ToolName: Descriptor.Name,
            PayloadJson: JsonSerializer.Serialize(response, ReviteerJsonContext.Default.McpGetStandardsProfileResponse),
            Truncated: truncated,
            TotalCount: rules.Count,
            ReturnedCount: page.Length);
    }
}

internal static class StandardsProfileHelper
{
    public static int CountLayerRules(FirmProfileLayerMappings mappings) =>
        ExtractLayerRules(mappings).Count;

    public static IReadOnlyList<McpStandardsLayerRule> ExtractLayerRules(FirmProfileLayerMappings m)
    {
        var list = new List<McpStandardsLayerRule>();
        AddIfAny(list, "WallsExterior", m.WallsExterior);
        AddIfAny(list, "WallsInterior", m.WallsInterior);
        AddIfAny(list, "WallsBoundary", m.WallsBoundary);
        AddIfAny(list, "CurtainWalls", m.CurtainWalls);
        AddIfAny(list, "Doors", m.Doors);
        AddIfAny(list, "Windows", m.Windows);
        AddIfAny(list, "Columns", m.Columns);
        AddIfAny(list, "Slabs", m.Slabs);
        AddIfAny(list, "Roofs", m.Roofs);
        AddIfAny(list, "Shafts", m.Shafts);
        AddIfAny(list, "Stairs", m.Stairs);
        AddIfAny(list, "Ramps", m.Ramps);
        AddIfAny(list, "Ceilings", m.Ceilings);
        AddIfAny(list, "Rooms", m.Rooms);
        AddIfAny(list, "Beams", m.Beams);
        AddIfAny(list, "Grids", m.Grids);
        AddIfAny(list, "Parapets", m.Parapets);
        return list;
    }

    private static void AddIfAny(List<McpStandardsLayerRule> list, string category, IReadOnlyList<string>? layers)
    {
        if (layers is { Count: > 0 })
        {
            list.Add(new McpStandardsLayerRule(category, layers.Take(50).Select(l => ScopedMcpInputGuard.SanitizeText(l, 128)).ToArray()));
        }
    }
}
