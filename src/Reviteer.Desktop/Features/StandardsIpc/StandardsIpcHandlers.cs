using System.Globalization;
using System.Text.Json;
using System.Threading.Channels;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.ConversionPipeline;
using Reviteer.Desktop.Features.Health;
using Reviteer.Standards.Features.KsaPresets;
using Reviteer.Standards.Features.PdfImporter;

namespace Reviteer.Desktop.Features.StandardsIpc;

public sealed class ListStandardsProfilesHandler(StandardsProfileStore store) : IIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "standards.listProfiles";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var items = await store.ListAllAsync(cancellationToken).ConfigureAwait(false);
        return new(request.Id, true, JsonSerializer.Serialize(items, Options));
    }
}

public sealed class ListKsaPresetsHandler(IKsaPresetCatalog catalog) : IIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "profiles.listPresets";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var descriptors = await catalog.ListDescriptorsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        return new(request.Id, true, JsonSerializer.Serialize(descriptors, Options));
    }
}

public sealed class SaveStandardsProfileHandler(StandardsProfileStore store) : IOrderedIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "standards.saveProfile";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Deserialize<SaveStandardsProfileRequest>(request.PayloadJson ?? "null", Options)
            ?? throw new JsonException("Profile save payload is required.");
        var saved = await store.SaveAsync(payload, cancellationToken).ConfigureAwait(false);
        return new(request.Id, true, JsonSerializer.Serialize(saved, Options));
    }
}

public sealed class SaveProfileAliasHandler(SaveStandardsProfileHandler saveHandler) : IOrderedIpcRequestHandler
{
    public string Method => "profiles.save";

    public Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken) =>
        saveHandler.HandleAsync(request, cancellationToken);
}

public sealed class DeleteStandardsProfileHandler(StandardsProfileStore store) : IOrderedIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "standards.deleteProfile";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Deserialize<DeleteStandardsProfileRequest>(request.PayloadJson ?? "null", Options)
            ?? throw new JsonException("Profile ID payload is required.");
        await store.DeleteAsync(payload.ProfileId, cancellationToken).ConfigureAwait(false);
        return new(request.Id, true);
    }
}

public sealed class ImportPdfStandardsHandler(
    IPdfPicker pdfPicker,
    TrustedPathGuard guard,
    PdfStandardsImporter importer) : IProgressIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "standards.importPdf";

    public Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken) =>
        HandleAsync(request, static _ => { }, cancellationToken);

    public async Task<IpcResponseEnvelope> HandleAsync(
        IpcRequestEnvelope request, Action<string> reportProgress, CancellationToken cancellationToken)
    {
        var payload = string.IsNullOrWhiteSpace(request.PayloadJson)
            ? new ImportPdfStandardsRequest()
            : JsonSerializer.Deserialize<ImportPdfStandardsRequest>(request.PayloadJson, Options)
              ?? new ImportPdfStandardsRequest();

        var selectedPath = payload.FilePath;
        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            selectedPath = await pdfPicker.PickPdfAsync().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(selectedPath))
            {
                return new(request.Id, true, "null");
            }
            var dir = Path.GetDirectoryName(selectedPath)
                ?? throw new InvalidDataException("Invalid PDF selection.");
            guard.RegisterRoot(PipelineFileRole.Pdf, dir);
        }

        var validatedPath = guard.Validate(selectedPath, PipelineFileRole.Pdf);
        var progress = Channel.CreateUnbounded<(int PagesProcessed, int TotalPages)>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

        var import = Task.Run(async () =>
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var result = await importer.ImportAsync(
                    validatedPath,
                    new PdfImportOptions(),
                    (processed, total) => progress.Writer.TryWrite((processed, total)),
                    cancellationToken).ConfigureAwait(false);
                return new PdfImportExtractionResultDto(
                    FileName: Path.GetFileName(validatedPath),
                    FilePath: validatedPath,
                    UsedCloudOcr: result.Pages.Any(p => p.Source == PdfImportSource.CloudOcr),
                    CloudChecksRemaining: null,
                    Rules: PdfRuleExtractor.ExtractRules(result),
                    CloudOcrAvailable: importer.IsCloudOcrAvailable);
            }
            finally
            {
                progress.Writer.TryComplete();
            }
        }, CancellationToken.None);

        await Task.WhenAll(import, ForwardProgressAsync()).ConfigureAwait(false);
        var extraction = await import.ConfigureAwait(false);
        return new(request.Id, true, JsonSerializer.Serialize(extraction, Options));

        async Task ForwardProgressAsync()
        {
            await foreach (var (processed, total) in progress.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                reportProgress(JsonSerializer.Serialize(new
                {
                    Method,
                    RequestId = request.Id,
                    PagesProcessed = processed,
                    TotalPages = total
                }, Options));
            }
        }
    }
}

public sealed class RecheckCloudOcrHandler(
    TrustedPathGuard guard,
    PdfStandardsImporter importer) : IIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "standards.recheckCloudOcr";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Deserialize<RecheckCloudOcrRequest>(request.PayloadJson ?? "null", Options)
            ?? throw new JsonException("PDF recheck payload is required.");
        if (!payload.CloudConsent || payload.PageNumbers is not { Count: > 0 and <= 20 } ||
            payload.PageNumbers.Any(page => page <= 0))
            return new(request.Id, false, Error: "Select pages and confirm cloud OCR first.");
        if (!importer.IsCloudOcrAvailable)
            return new(request.Id, false, Error: "Cloud OCR is unavailable. Continue with local results.");
        var validatedPath = guard.Validate(payload.FilePath, PipelineFileRole.Pdf);

        var extraction = await Task.Run(async () =>
        {
            var result = await importer.ImportAsync(
                validatedPath,
                new PdfImportOptions(CloudConsent: true, CloudPages: payload.PageNumbers.ToHashSet()),
                cancellationToken).ConfigureAwait(false);
            var rules = PdfRuleExtractor.ExtractRules(result);
            var usedCloud = result.Pages.Any(p => p.Source == PdfImportSource.CloudOcr);
            return new PdfImportExtractionResultDto(
                FileName: Path.GetFileName(validatedPath),
                FilePath: validatedPath,
                UsedCloudOcr: usedCloud,
                CloudChecksRemaining: result.CloudChecksRemaining,
                Rules: rules,
                CloudOcrAvailable: importer.IsCloudOcrAvailable);
        }, cancellationToken).ConfigureAwait(false);

        return new(request.Id, true, JsonSerializer.Serialize(extraction, Options));
    }
}

public sealed class ConfirmPdfRulesHandler(StandardsProfileStore store) : IOrderedIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "standards.confirmPdfRules";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Deserialize<ConfirmPdfRulesRequest>(request.PayloadJson ?? "null", Options)
            ?? throw new JsonException("Confirm PDF rules payload is required.");

        var all = await store.ListAllAsync(cancellationToken).ConfigureAwait(false);
        var target = all.FirstOrDefault(p => string.Equals(p.Id, payload.ProfileId, StringComparison.OrdinalIgnoreCase))
            ?? (all.Count > 0 ? all[0] : throw new InvalidOperationException("No profile available."));

        var selected = payload.Rules.Where(rule => rule.Selected).ToArray();
        if (selected.Length == 0)
            return new(request.Id, false, Error: "Approve at least one rule before saving.");
        if (selected.Any(rule => !IsSupportedRule(rule)) ||
            selected.Where(rule => rule.TargetKind == "default").GroupBy(rule => rule.TargetField)
                .Any(group => group.Select(rule => rule.TargetValue).Distinct(StringComparer.Ordinal).Skip(1).Any()))
            return new(request.Id, false, Error: "Resolve invalid or conflicting approved rules before saving.");

        var defaults = target.Profile.Defaults;
        var layers = target.Profile.LayerMappings;

        foreach (var rule in selected)
        {
            if (string.Equals(rule.TargetKind, "layer", StringComparison.OrdinalIgnoreCase))
            {
                layers = ApplyLayerRule(layers, rule.TargetField, rule.TargetValue);
            }
            else if (string.Equals(rule.TargetKind, "default", StringComparison.OrdinalIgnoreCase) &&
                     double.TryParse(rule.TargetValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var numeric) &&
                     double.IsFinite(numeric) &&
                     numeric > 0)
            {
                defaults = ApplyDefaultRule(defaults, rule.TargetField, numeric);
            }
        }

        var saveRequest = new SaveStandardsProfileRequest(
            Id: target.IsReadOnlyPreset ? null : target.Id,
            Name: target.IsReadOnlyPreset ? $"{target.Profile.Name} (Imported)" : target.Profile.Name,
            BasePresetId: target.IsReadOnlyPreset ? target.Id : null,
            Defaults: defaults,
            LayerMappings: layers);

        var saved = await store.SaveAsync(saveRequest, cancellationToken).ConfigureAwait(false);
        return new(request.Id, true, JsonSerializer.Serialize(saved, Options));
    }

    private static bool IsSupportedRule(ExtractedPdfRuleDto rule) => rule.TargetKind switch
    {
        "layer" => rule.TargetField is "wallsExterior" or "wallsInterior" or "parapets" or "doors" or "windows" or "columns" or "slabs" &&
            !string.IsNullOrWhiteSpace(rule.TargetValue) && rule.TargetValue.Length <= 255 && !rule.TargetValue.Any(char.IsControl),
        "default" => rule.TargetField is "floorToFloorGroundMm" or "floorToFloorTypicalMm" or "parapetHeightMm"
            or "doorHeadHeightMm" or "windowSillHeightMm" or "wetAreaSlabDropMm" &&
            double.TryParse(rule.TargetValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var numeric) &&
            double.IsFinite(numeric) && numeric is > 0 and <= 100000,
        _ => false
    };

    private static FirmProfileLayerMappings ApplyLayerRule(
        FirmProfileLayerMappings current,
        string field,
        string layerName)
    {
        if (string.IsNullOrWhiteSpace(layerName)) return current;
        static IReadOnlyList<string> AppendUnique(IReadOnlyList<string>? list, string value)
        {
            var items = list?.ToList() ?? [];
            if (!items.Contains(value, StringComparer.OrdinalIgnoreCase)) items.Add(value);
            return items;
        }

        return field switch
        {
            "wallsExterior" => current with { WallsExterior = AppendUnique(current.WallsExterior, layerName) },
            "wallsInterior" => current with { WallsInterior = AppendUnique(current.WallsInterior, layerName) },
            "parapets" => current with { Parapets = AppendUnique(current.Parapets, layerName) },
            "doors" => current with { Doors = AppendUnique(current.Doors, layerName) },
            "windows" => current with { Windows = AppendUnique(current.Windows, layerName) },
            "columns" => current with { Columns = AppendUnique(current.Columns, layerName) },
            "slabs" => current with { Slabs = AppendUnique(current.Slabs, layerName) },
            _ => current
        };
    }

    private static FirmProfileDefaults ApplyDefaultRule(
        FirmProfileDefaults current,
        string field,
        double value) => field switch
        {
            "floorToFloorGroundMm" => current with { FloorToFloorGroundMm = value },
            "floorToFloorTypicalMm" => current with { FloorToFloorTypicalMm = value },
            "parapetHeightMm" => current with { ParapetHeightMm = value },
            "doorHeadHeightMm" => current with { DoorHeadHeightMm = value },
            "windowSillHeightMm" => current with { WindowSillHeightMm = value },
            "wetAreaSlabDropMm" => current with { WetAreaSlabDropMm = value },
            _ => current
        };
}
