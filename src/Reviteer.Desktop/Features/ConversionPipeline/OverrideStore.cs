using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public sealed record Tier1Override(string ElementId, string CadLayer, bool ApplyToLayer, string Category, string Family, string LevelName, double HeightMm, double SillMm);
public sealed record Tier2Override(string TemplatePath, bool GenerateFloorPlans, bool GenerateElevations, bool GenerateSchedules, bool GenerateAnnotations, double GapHealingToleranceMm, double WallPairingMaxThicknessMm, double AngleSnapToleranceDeg);
public sealed record Tier3Override(string SourceWallType, string NewWallTypeName, double ThicknessMm, string ProfileName);
public sealed record ConversionOverrides(IReadOnlyList<Tier1Override> Tier1, Tier2Override? Tier2, IReadOnlyList<Tier3Override> Tier3)
{
    public static ConversionOverrides Empty { get; } = new([], null, []);
}

/// <summary>Session remaps and host-owned per-project/per-profile settings.</summary>
public sealed class OverrideStore : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly TrustedPathGuard paths;
    private readonly string directory;
    private readonly SemaphoreSlim mutex = new(1, 1);
    private readonly Dictionary<string, List<Tier1Override>> session = new(StringComparer.OrdinalIgnoreCase);

    public OverrideStore(TrustedPathGuard paths, string? directory = null)
    {
        this.paths = paths;
        this.directory = directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Reviteer", "Overrides");
        Directory.CreateDirectory(this.directory);
        paths.RegisterRoot(PipelineFileRole.State, this.directory);
    }

    public void Dispose() => mutex.Dispose();

    private (string Project, string Profile) Check(ConversionRequest request)
    {
        if (request.CadPaths is null || request.CadPaths.Count == 0) throw new ArgumentException("At least one CAD file is required.");
        foreach (var cad in request.CadPaths) paths.Validate(cad, PipelineFileRole.Cad);
        return (paths.Validate(request.OutputPath, PipelineFileRole.Output), paths.Validate(request.ProfilePath, PipelineFileRole.Profile));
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
        var (project, profile) = Check(request);
        await mutex.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var tier2 = await ReadAsync<Tier2Override>(FileFor("project", project), token).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(tier2?.TemplatePath)) paths.Validate(tier2.TemplatePath, PipelineFileRole.Template);
            var tier3 = await ReadAsync<Tier3Override[]>(FileFor("profile", profile), token).ConfigureAwait(false) ?? [];
            return new(session.GetValueOrDefault(project)?.ToArray() ?? [], tier2, tier3);
        }
        finally { mutex.Release(); }
    }

    public async Task SetTier1Async(ConversionRequest request, Tier1Override value, CancellationToken token)
    {
        var (project, _) = Check(request);
        if (value.Category is not ("Walls" or "Doors" or "Windows" or "Columns" or "Floors" or "Stairs" or "Grids" or "Ignore") || string.IsNullOrWhiteSpace(value.ElementId) || string.IsNullOrWhiteSpace(value.CadLayer) || string.IsNullOrWhiteSpace(value.Category) || string.IsNullOrWhiteSpace(value.Family) || string.IsNullOrWhiteSpace(value.LevelName) || !double.IsFinite(value.HeightMm) || value.HeightMm <= 0 || !double.IsFinite(value.SillMm) || value.SillMm < 0) throw new ArgumentException("Invalid element override.");
        await mutex.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!session.TryGetValue(project, out var list)) session[project] = list = [];
            list.RemoveAll(x => x.ElementId == value.ElementId && x.ApplyToLayer == value.ApplyToLayer);
            list.Add(value);
        }
        finally { mutex.Release(); }
    }

    public async Task SetTier2Async(ConversionRequest request, Tier2Override value, CancellationToken token)
    {
        var (project, _) = Check(request);
        if (!string.IsNullOrWhiteSpace(value.TemplatePath)) paths.Validate(value.TemplatePath, PipelineFileRole.Template);
        if (!double.IsFinite(value.GapHealingToleranceMm) || value.GapHealingToleranceMm < 0 || !double.IsFinite(value.WallPairingMaxThicknessMm) || value.WallPairingMaxThicknessMm < 50 || !double.IsFinite(value.AngleSnapToleranceDeg) || value.AngleSnapToleranceDeg < 0 || value.AngleSnapToleranceDeg >= 90) throw new ArgumentException("Invalid project tolerances.");
        await mutex.WaitAsync(token).ConfigureAwait(false);
        try { await WriteAsync(FileFor("project", project), value, token).ConfigureAwait(false); }
        finally { mutex.Release(); }
    }

    public async Task SetTier3Async(ConversionRequest request, Tier3Override value, CancellationToken token)
    {
        var (_, profile) = Check(request);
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
        var (project, profile) = Check(request);
        await mutex.WaitAsync(token).ConfigureAwait(false);
        try
        {
            session.Remove(project);
            foreach (var file in new[] { FileFor("project", project), FileFor("profile", profile) }) if (File.Exists(file)) File.Delete(file);
        }
        finally { mutex.Release(); }
    }
}
