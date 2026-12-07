using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public sealed record Tier1Override(string ElementId, string CadLayer, bool ApplyToLayer, string Category, string Family, string LevelName, double HeightMm, double SillMm);
public sealed record Tier2Override(string TemplatePath, bool GenerateFloorPlans, bool GenerateElevations, bool GenerateSchedules, bool GenerateAnnotations, double GapHealingToleranceMm, double WallPairingMaxThicknessMm, double AngleSnapToleranceDeg);
public sealed record Tier3Override(string SourceWallType, string NewWallTypeName, double ThicknessMm, string ProfileName);
public sealed record TextDispositionOverride(
    string ElementId,
    string CadLayer,
    bool ApplyToLayer,
    CadTextDisposition Disposition,
    string? RoomRole = null,
    string? LevelName = null);
public sealed record ConversionOverrides(
    IReadOnlyList<Tier1Override> Tier1,
    Tier2Override? Tier2,
    IReadOnlyList<Tier3Override> Tier3,
    IReadOnlySet<string>? ExcludedElementIds = null,
    IReadOnlyList<TextDispositionOverride>? TextDispositions = null)
{
    public static ConversionOverrides Empty { get; } = new([], null, []);
}

/// <summary>Session remaps and host-owned per-project/per-profile settings.</summary>
public sealed class OverrideStore : IDisposable
{
    private sealed record CadFileSignature(string FullPath, long Length, long LastWriteTimeUtcTicks);
    private sealed record SessionInputSignature(string ProfilePath, CadFileSignature[] CadFiles)
    {
        public bool Matches(SessionInputSignature other) =>
            string.Equals(ProfilePath, other.ProfilePath, StringComparison.OrdinalIgnoreCase) &&
            CadFiles.Length == other.CadFiles.Length &&
            CadFiles.Zip(other.CadFiles).All(pair =>
                string.Equals(pair.First.FullPath, pair.Second.FullPath, StringComparison.OrdinalIgnoreCase) &&
                pair.First.Length == pair.Second.Length &&
                pair.First.LastWriteTimeUtcTicks == pair.Second.LastWriteTimeUtcTicks);
    }
    private sealed record SessionEntry(
        SessionInputSignature Signature,
        List<Tier1Override> Overrides,
        HashSet<string> ExcludedElementIds,
        List<TextDispositionOverride> TextDispositions);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly TrustedPathGuard paths;
    private readonly string directory;
    private readonly SemaphoreSlim mutex = new(1, 1);
    private readonly Dictionary<string, SessionEntry> session = new(StringComparer.OrdinalIgnoreCase);
    // Output path -> CAD set key, so output-path based clears can still find the CAD-set keyed state.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> keyByOutput = new(StringComparer.OrdinalIgnoreCase);

    public OverrideStore(TrustedPathGuard paths, string? directory = null)
    {
        this.paths = paths;
        this.directory = directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Reviteer", "Overrides");
        Directory.CreateDirectory(this.directory);
        paths.RegisterRoot(PipelineFileRole.State, this.directory);
    }

    public void Dispose() => mutex.Dispose();

    private (string Project, string Profile, SessionInputSignature Signature) Check(ConversionRequest request)
    {
        if (request.CadPaths is null || request.CadPaths.Count == 0) throw new ArgumentException("At least one CAD file is required.");
        var cadSignatures = new CadFileSignature[request.CadPaths.Count];
        for (var i = 0; i < request.CadPaths.Count; i++)
        {
            var validated = paths.Validate(request.CadPaths[i], PipelineFileRole.Cad);
            var info = new FileInfo(validated);
            cadSignatures[i] = new CadFileSignature(validated, info.Exists ? info.Length : -1L, info.Exists ? info.LastWriteTimeUtc.Ticks : -1L);
        }
        var output = paths.Validate(request.OutputPath, PipelineFileRole.Output);
        // Project state follows the CAD drawing set, not the output file name, so renaming or
        // re-pointing the output never drops layer/height corrections (CORE-02).
        var project = CadSetKey(cadSignatures);
        keyByOutput[output] = project;
        var profile = paths.Validate(request.ProfilePath, PipelineFileRole.Profile);
        return (project, profile, new SessionInputSignature(profile, cadSignatures));
    }

    private static string CadSetKey(IEnumerable<CadFileSignature> cadFiles) =>
        "cadset:" + string.Join('|', cadFiles.Select(f => f.FullPath.ToUpperInvariant()).Order(StringComparer.Ordinal));

    /// <summary>Reads project tolerances for a CAD set, migrating a legacy output-path keyed file on first use.</summary>
    private async Task<Tier2Override?> ReadTier2Async(string cadSetKey, ConversionRequest request, CancellationToken token)
    {
        var current = FileFor("project", cadSetKey);
        var value = await ReadAsync<Tier2Override>(current, token).ConfigureAwait(false);
        if (value is not null) return value;
        var legacy = FileFor("project", paths.Validate(request.OutputPath, PipelineFileRole.Output));
        value = await ReadAsync<Tier2Override>(legacy, token).ConfigureAwait(false);
        if (value is null) return null;
        await WriteAsync(current, value, token).ConfigureAwait(false);
        File.Delete(legacy);
        return value;
    }

    private string FileFor(string kind, string source)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.ToUpperInvariant())));
        return paths.Validate(Path.Combine(directory, $"{kind}-{hash}.json"), PipelineFileRole.State);
    }

    private async Task<T?> ReadAsync<T>(string file, CancellationToken token)
    {
        if (!File.Exists(file)) return default;
        await using var stream = new FileStream(paths.Validate(file, PipelineFileRole.State), FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        return await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, token).ConfigureAwait(false);
    }

    private async Task WriteAsync<T>(string file, T value, CancellationToken token)
    {
        var temporary = paths.Validate(Path.Combine(directory, $"{Guid.NewGuid():N}.json"), PipelineFileRole.State);
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
                await JsonSerializer.SerializeAsync(stream, value, JsonOptions, token).ConfigureAwait(false);
            paths.Validate(file, PipelineFileRole.State);
            File.Move(temporary, file, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public async Task<ConversionOverrides> LoadAsync(ConversionRequest request, CancellationToken token)
    {
        var (project, profile, signature) = Check(request);
        await mutex.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var tier2 = await ReadTier2Async(project, request, token).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(tier2?.TemplatePath)) paths.Validate(tier2.TemplatePath, PipelineFileRole.Template);
            var tier3 = await ReadAsync<Tier3Override[]>(FileFor("profile", profile), token).ConfigureAwait(false) ?? [];
            if (session.TryGetValue(project, out var entry) && !entry.Signature.Matches(signature))
            {
                session.Remove(project);
                entry = null;
            }
            return new(
                entry?.Overrides.ToArray() ?? [],
                tier2,
                tier3,
                entry is null || entry.ExcludedElementIds.Count == 0
                    ? null
                    : new HashSet<string>(entry.ExcludedElementIds, StringComparer.Ordinal),
                entry?.TextDispositions.ToArray() ?? []);
        }
        finally { mutex.Release(); }
    }

    public async Task SetTier1Async(ConversionRequest request, Tier1Override value, CancellationToken token)
    {
        var (project, _, signature) = Check(request);
        if (value.Category is not ("Walls" or "Doors" or "Windows" or "Columns" or "Floors" or "Roofs" or "Shafts" or "Stairs" or "Rooms" or "TextNotes" or "HeightAnnotations" or "Ignore") || string.IsNullOrWhiteSpace(value.ElementId) || string.IsNullOrWhiteSpace(value.CadLayer) || string.IsNullOrWhiteSpace(value.Category) || string.IsNullOrWhiteSpace(value.Family) || string.IsNullOrWhiteSpace(value.LevelName) || !double.IsFinite(value.HeightMm) || value.HeightMm <= 0 || !double.IsFinite(value.SillMm) || value.SillMm < 0) throw new ArgumentException("Invalid element override.");
        await mutex.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!session.TryGetValue(project, out var entry) || !entry.Signature.Matches(signature))
                session[project] = entry = new SessionEntry(signature, [], new HashSet<string>(StringComparer.Ordinal), []);
            if (!value.ApplyToLayer && string.Equals(value.Category, "Ignore", StringComparison.OrdinalIgnoreCase))
            {
                // Keep any manual per-element mapping intact so Restore recovers it cleanly.
                entry.ExcludedElementIds.Add(value.ElementId);
                return;
            }
            if (value.ApplyToLayer)
                entry.Overrides.RemoveAll(x => x.ApplyToLayer && string.Equals(x.CadLayer, value.CadLayer, StringComparison.OrdinalIgnoreCase));
            else
            {
                entry.ExcludedElementIds.Remove(value.ElementId);
                entry.Overrides.RemoveAll(x => !x.ApplyToLayer && string.Equals(x.ElementId, value.ElementId, StringComparison.Ordinal));
            }
            entry.Overrides.Add(value);
        }
        finally { mutex.Release(); }
    }

    public async Task ExcludeElementsAsync(ConversionRequest request, IEnumerable<string> elementIds, CancellationToken token)
    {
        var (project, _, signature) = Check(request);
        var ids = elementIds.Where(id => !string.IsNullOrWhiteSpace(id)).ToArray();
        if (ids.Length == 0) return;
        await mutex.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!session.TryGetValue(project, out var entry) || !entry.Signature.Matches(signature))
                session[project] = entry = new SessionEntry(signature, [], new HashSet<string>(StringComparer.Ordinal), []);
            foreach (var id in ids) entry.ExcludedElementIds.Add(id);
        }
        finally { mutex.Release(); }
    }

    public async Task SetTextDispositionAsync(ConversionRequest request, TextDispositionOverride value, CancellationToken token)
    {
        var (project, _, signature) = Check(request);
        if (string.IsNullOrWhiteSpace(value.ElementId) || string.IsNullOrWhiteSpace(value.CadLayer) || !Enum.IsDefined(value.Disposition))
            throw new ArgumentException("Invalid text disposition override.");
        if (value.RoomRole is not null && value.RoomRole is not ("Auto" or "Name" or "Number"))
            throw new ArgumentException("Invalid room role.");

        await mutex.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!session.TryGetValue(project, out var entry) || !entry.Signature.Matches(signature))
                session[project] = entry = new SessionEntry(signature, [], new HashSet<string>(StringComparer.Ordinal), []);

            if (value.ApplyToLayer)
            {
                entry.TextDispositions.RemoveAll(x => x.ApplyToLayer && string.Equals(x.CadLayer, value.CadLayer, StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                entry.ExcludedElementIds.Remove(value.ElementId);
                entry.TextDispositions.RemoveAll(x => !x.ApplyToLayer && string.Equals(x.ElementId, value.ElementId, StringComparison.Ordinal));
            }

            entry.TextDispositions.Add(value);
        }
        finally { mutex.Release(); }
    }

    public async Task ResetTextDispositionAsync(ConversionRequest request, string elementId, bool applyToLayer, string cadLayer, CancellationToken token)
    {
        var (project, _, signature) = Check(request);
        if (string.IsNullOrWhiteSpace(cadLayer) || (!applyToLayer && string.IsNullOrWhiteSpace(elementId)))
            throw new ArgumentException("Invalid text disposition reset target.");

        await mutex.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!session.TryGetValue(project, out var entry) || !entry.Signature.Matches(signature)) return;
            if (applyToLayer)
            {
                entry.TextDispositions.RemoveAll(x => x.ApplyToLayer && string.Equals(x.CadLayer, cadLayer, StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                entry.ExcludedElementIds.Remove(elementId);
                entry.TextDispositions.RemoveAll(x => !x.ApplyToLayer && string.Equals(x.ElementId, elementId, StringComparison.Ordinal));
            }
        }
        finally { mutex.Release(); }
    }

    public async Task RemoveElementOverridesAsync(ConversionRequest request, IEnumerable<string> elementIds, CancellationToken token)
    {
        var (project, _, signature) = Check(request);
        var ids = elementIds.Where(id => !string.IsNullOrWhiteSpace(id)).ToHashSet(StringComparer.Ordinal);
        if (ids.Count == 0) return;
        await mutex.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!session.TryGetValue(project, out var entry) || !entry.Signature.Matches(signature)) return;
            foreach (var id in ids) entry.ExcludedElementIds.Remove(id);
            entry.Overrides.RemoveAll(x => !x.ApplyToLayer && string.Equals(x.Category, "Ignore", StringComparison.OrdinalIgnoreCase) && ids.Contains(x.ElementId));
        }
        finally { mutex.Release(); }
    }

    public async Task ClearSessionOverridesAsync(IEnumerable<string>? outputPaths, bool clearAllIfEmpty, CancellationToken token)
    {
        var validated = new List<string>();
        if (outputPaths is not null)
        {
            foreach (var raw in outputPaths)
            {
                if (string.IsNullOrWhiteSpace(raw) || !Path.IsPathFullyQualified(raw)) continue;
                validated.Add(paths.Validate(raw, PipelineFileRole.Output));
            }
        }
        await mutex.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (validated.Count == 0)
            {
                if (clearAllIfEmpty) session.Clear();
                return;
            }
            foreach (var output in validated)
                if (keyByOutput.TryGetValue(output, out var key)) session.Remove(key);
        }
        finally { mutex.Release(); }
    }

    public async Task SetTier2Async(ConversionRequest request, Tier2Override value, CancellationToken token)
    {
        var (project, _, _) = Check(request);
        if (!string.IsNullOrWhiteSpace(value.TemplatePath)) paths.Validate(value.TemplatePath, PipelineFileRole.Template);
        if (!double.IsFinite(value.GapHealingToleranceMm) || value.GapHealingToleranceMm < 0 || !double.IsFinite(value.WallPairingMaxThicknessMm) || value.WallPairingMaxThicknessMm < 50 || !double.IsFinite(value.AngleSnapToleranceDeg) || value.AngleSnapToleranceDeg < 0 || value.AngleSnapToleranceDeg >= 90) throw new ArgumentException("Invalid project tolerances.");
        await mutex.WaitAsync(token).ConfigureAwait(false);
        try { await WriteAsync(FileFor("project", project), value, token).ConfigureAwait(false); }
        finally { mutex.Release(); }
    }

    public async Task SetTier3Async(ConversionRequest request, Tier3Override value, CancellationToken token)
    {
        var (_, profile, _) = Check(request);
        if (string.IsNullOrWhiteSpace(value.SourceWallType) || string.IsNullOrWhiteSpace(value.NewWallTypeName) || string.IsNullOrWhiteSpace(value.ProfileName) || !double.IsFinite(value.ThicknessMm) || value.ThicknessMm <= 0) throw new ArgumentException("Invalid wall type rule.");
        await mutex.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var file = FileFor("profile", profile);
            var rules = (await ReadAsync<Tier3Override[]>(file, token).ConfigureAwait(false) ?? []).Where(x => !string.Equals(x.SourceWallType, value.SourceWallType, StringComparison.OrdinalIgnoreCase)).Append(value).OrderBy(x => x.SourceWallType, StringComparer.OrdinalIgnoreCase).ToArray();
            await WriteAsync(file, rules, token).ConfigureAwait(false);
        }
        finally { mutex.Release(); }
    }

    public async Task ResetAsync(ConversionRequest request, CancellationToken token)
    {
        var (project, profile, _) = Check(request);
        await mutex.WaitAsync(token).ConfigureAwait(false);
        try
        {
            session.Remove(project);
            foreach (var file in new[] { FileFor("project", project), FileFor("profile", profile) }) if (File.Exists(file)) File.Delete(file);
        }
        finally { mutex.Release(); }
    }
}
