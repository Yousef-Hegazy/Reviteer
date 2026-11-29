using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Reviteer.Contracts;
using Reviteer.Standards.Features.ProfileLoader;

namespace Reviteer.Standards.Features.KsaPresets;

public sealed record KsaPresetDescriptor(
    string Id,
    string Name,
    string? RegionCode,
    string? RegionName,
    string? RegionNameAr,
    string? BuildingTypology,
    NajdiStyleTier? StyleTier,
    string? CodeReference,
    string Source);

public interface IKsaPresetCatalog
{
    Task<IReadOnlyList<FirmProfile>> ListBuiltInProfilesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<KsaPresetDescriptor>> ListDescriptorsAsync(
        IEnumerable<string>? additionalPackDirectories = null,
        CancellationToken cancellationToken = default);
    Task<FirmProfile> GetByIdAsync(
        string id,
        IEnumerable<string>? additionalPackDirectories = null,
        CancellationToken cancellationToken = default);
    Task<FirmProfile> LoadPackAsync(Stream stream, string fileName, CancellationToken cancellationToken = default);
    Task ExportPackAsync(FirmProfile profile, Stream destination, bool asZip = false, CancellationToken cancellationToken = default);
}

public sealed class KsaPresetCatalog(IFirmProfileLoader loader) : IKsaPresetCatalog
{
    private const string PackExtension = ".reviteer-profile.json";
    private const long MaxPackBytes = 5 * 1024 * 1024;
    private static readonly JsonSerializerOptions PrettyJsonOptions = new(ReviteerJsonContext.Default.Options)
    {
        WriteIndented = true
    };

    public async Task<IReadOnlyList<FirmProfile>> ListBuiltInProfilesAsync(CancellationToken cancellationToken = default)
    {
        var assembly = typeof(KsaPresetCatalog).Assembly;
        var resourceNames = assembly.GetManifestResourceNames()
            .Where(name => name.EndsWith(PackExtension, StringComparison.OrdinalIgnoreCase))
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var profiles = new List<FirmProfile>(resourceNames.Length);
        foreach (var resourceName in resourceNames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"Missing embedded preset resource '{resourceName}'.");
            var profile = await loader.LoadAsync(stream, cancellationToken).ConfigureAwait(false);
            profiles.Add(NormalizeId(profile, ResourceStem(resourceName)));
        }

        return profiles
            .OrderBy(p => p.Id ?? p.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public async Task<IReadOnlyList<KsaPresetDescriptor>> ListDescriptorsAsync(
        IEnumerable<string>? additionalPackDirectories = null,
        CancellationToken cancellationToken = default)
    {
        var entries = await LoadAllWithSourcesAsync(additionalPackDirectories, cancellationToken).ConfigureAwait(false);
        return entries
            .Select(entry => ToDescriptor(entry.Profile, entry.Source))
            .ToArray();
    }

    public async Task<FirmProfile> GetByIdAsync(
        string id,
        IEnumerable<string>? additionalPackDirectories = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var entries = await LoadAllWithSourcesAsync(additionalPackDirectories, cancellationToken).ConfigureAwait(false);
        var match = entries.FirstOrDefault(e =>
            string.Equals(e.Profile.Id, id, StringComparison.OrdinalIgnoreCase)
            || string.Equals(e.Profile.Name, id, StringComparison.OrdinalIgnoreCase));

        return match.Profile ?? throw new KeyNotFoundException($"Preset profile '{id}' was not found.");
    }

    public async Task<FirmProfile> LoadPackAsync(Stream stream, string fileName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        if (fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            var entry = archive.Entries
                .Where(e => !string.IsNullOrEmpty(e.Name)
                            && (e.Name.EndsWith(PackExtension, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(e.Name, "profile.json", StringComparison.OrdinalIgnoreCase)))
                .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault()
                ?? throw new InvalidDataException("Archive does not contain a '.reviteer-profile.json' or 'profile.json' entry.");

            if (entry.Length > MaxPackBytes)
            {
                throw new InvalidDataException($"Profile pack entry '{entry.Name}' exceeds maximum allowed size.");
            }

            await using var entryStream = entry.Open();
            await using var bounded = new MemoryStream();
            await CopyBoundedAsync(entryStream, bounded, MaxPackBytes, cancellationToken).ConfigureAwait(false);
            bounded.Position = 0;
            var profile = await loader.LoadAsync(bounded, cancellationToken).ConfigureAwait(false);
            return NormalizeId(profile, Path.GetFileNameWithoutExtension(fileName));
        }

        if (!fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException($"Unsupported profile pack extension for '{fileName}'. Expected '.reviteer-profile.json', '.json', or '.zip'.");
        }

        var loaded = await loader.LoadAsync(stream, cancellationToken).ConfigureAwait(false);
        return NormalizeId(loaded, StripProfileExtensions(fileName));
    }

    public async Task ExportPackAsync(
        FirmProfile profile,
        Stream destination,
        bool asZip = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        FirmProfileValidator.Validate(profile);

        var fileSlug = SanitizeSlug(profile.Id ?? profile.Name);
        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(profile, PrettyJsonOptions);

        if (!asZip)
        {
            await destination.WriteAsync(jsonBytes, cancellationToken).ConfigureAwait(false);
            return;
        }

        using var archive = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);
        var entry = archive.CreateEntry($"{fileSlug}{PackExtension}", CompressionLevel.Optimal);
        await using var entryStream = entry.Open();
        await entryStream.WriteAsync(jsonBytes, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<(FirmProfile Profile, string Source)>> LoadAllWithSourcesAsync(
        IEnumerable<string>? additionalPackDirectories,
        CancellationToken cancellationToken)
    {
        var byId = new Dictionary<string, (FirmProfile Profile, string Source)>(StringComparer.OrdinalIgnoreCase);

        foreach (var builtIn in await ListBuiltInProfilesAsync(cancellationToken).ConfigureAwait(false))
        {
            var key = builtIn.Id ?? builtIn.Name;
            byId[key] = (builtIn, "built-in");
        }

        if (additionalPackDirectories is not null)
        {
            foreach (var directory in additionalPackDirectories)
            {
                if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) continue;
                var files = Directory.EnumerateFiles(directory, "*.*", SearchOption.TopDirectoryOnly)
                    .Where(path => path.EndsWith(PackExtension, StringComparison.OrdinalIgnoreCase)
                                   || path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase);

                foreach (var file in files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
                    var loaded = await LoadPackAsync(fs, Path.GetFileName(file), cancellationToken).ConfigureAwait(false);
                    var key = loaded.Id ?? loaded.Name;
                    byId[key] = (loaded, file);
                }
            }
        }

        return byId.Values
            .OrderBy(item => item.Profile.Id ?? item.Profile.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static async Task CopyBoundedAsync(Stream source, Stream destination, long maxBytes, CancellationToken cancellationToken)
    {
        var buffer = new byte[8192];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                throw new InvalidDataException("Profile pack entry exceeds maximum allowed uncompressed size.");
            }
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
    }

    private static KsaPresetDescriptor ToDescriptor(FirmProfile profile, string source) => new(
        profile.Id ?? SanitizeSlug(profile.Name),
        profile.Name,
        profile.RegionalStyle?.RegionCode,
        profile.RegionalStyle?.RegionName,
        profile.RegionalStyle?.RegionNameAr,
        profile.RegionalStyle?.BuildingTypology,
        profile.RegionalStyle?.StyleTier,
        profile.ComplianceAdvisories?.CodeReference,
        source);

    private static FirmProfile NormalizeId(FirmProfile profile, string fallbackId) =>
        string.IsNullOrWhiteSpace(profile.Id) ? profile with { Id = fallbackId } : profile;

    private static string ResourceStem(string resourceName)
    {
        var withoutExt = resourceName[..^PackExtension.Length];
        var lastDot = withoutExt.LastIndexOf('.');
        return lastDot >= 0 ? withoutExt[(lastDot + 1)..] : withoutExt;
    }

    private static string StripProfileExtensions(string fileName)
    {
        var name = Path.GetFileName(fileName);
        if (name.EndsWith(PackExtension, StringComparison.OrdinalIgnoreCase))
        {
            return name[..^PackExtension.Length];
        }
        return Path.GetFileNameWithoutExtension(name);
    }

    private static string SanitizeSlug(string value)
    {
        var chars = value.Trim().ToLowerInvariant()
            .Select(ch => char.IsLetterOrDigit(ch) ? ch : '-')
            .ToArray();
        var collapsed = string.Join('-', new string(chars).Split('-', StringSplitOptions.RemoveEmptyEntries));
        return string.IsNullOrWhiteSpace(collapsed) ? "profile" : collapsed;
    }
}

public static class KsaPresetsRegistration
{
    public static IServiceCollection AddKsaPresets(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.AddSingleton<IKsaPresetCatalog, KsaPresetCatalog>();
    }
}
