using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.ConversionPipeline;
using Reviteer.Standards.Features.KsaPresets;
using Reviteer.Standards.Features.ProfileLoader;

namespace Reviteer.Desktop.Features.StandardsIpc;

public sealed class StandardsProfileStore
{
    private const string PackExtension = ".reviteer-profile.json";
    private static readonly JsonSerializerOptions PrettyJsonOptions = new(ReviteerJsonContext.Default.Options)
    {
        WriteIndented = true
    };

    private readonly IKsaPresetCatalog presetCatalog;
    private readonly IFirmProfileLoader loader;
    private readonly TrustedPathGuard guard;
    private readonly string userProfilesDirectory;

    public StandardsProfileStore(
        IKsaPresetCatalog presetCatalog,
        IFirmProfileLoader loader,
        TrustedPathGuard guard,
        string? userProfilesDirectory = null)
    {
        this.presetCatalog = presetCatalog;
        this.loader = loader;
        this.guard = guard;
        this.userProfilesDirectory = string.IsNullOrWhiteSpace(userProfilesDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Reviteer",
                "Profiles")
            : Path.GetFullPath(userProfilesDirectory);

        Directory.CreateDirectory(this.userProfilesDirectory);
        this.guard.RegisterRoot(PipelineFileRole.Profile, this.userProfilesDirectory);
        this.guard.RegisterRoot(PipelineFileRole.ProfileWrite, this.userProfilesDirectory);
    }

    public async Task<IReadOnlyList<StandardsProfileItemDto>> ListAllAsync(CancellationToken cancellationToken)
    {
        var items = new List<StandardsProfileItemDto>();

        if (Directory.Exists(userProfilesDirectory))
        {
            var files = Directory.EnumerateFiles(userProfilesDirectory, "*.json", SearchOption.TopDirectoryOnly)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase);

            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var validated = guard.Validate(file, PipelineFileRole.Profile);
                await using var stream = new FileStream(
                    validated,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    4096,
                    FileOptions.Asynchronous);
                var profile = await loader.LoadAsync(stream, cancellationToken).ConfigureAwait(false);
                var id = ResolveFileId(validated);
                items.Add(new StandardsProfileItemDto(
                    Id: id,
                    Category: "firm",
                    Version: string.IsNullOrWhiteSpace(profile.Version) ? "v1.0" : $"v{profile.Version.TrimStart('v')}",
                    IsReadOnlyPreset: false,
                    Profile: profile with { Id = id }));
            }
        }

        var presets = await presetCatalog.ListBuiltInProfilesAsync(cancellationToken).ConfigureAwait(false);
        foreach (var preset in presets)
        {
            var id = string.IsNullOrWhiteSpace(preset.Id) ? Slugify(preset.Name) : preset.Id;
            var badge = preset.ComplianceAdvisories?.CodeReference?.Contains("ISO", StringComparison.OrdinalIgnoreCase) == true
                ? "ISO 19650"
                : "SBC 1101";
            items.Add(new StandardsProfileItemDto(
                Id: id,
                Category: "preset",
                Version: badge,
                IsReadOnlyPreset: true,
                Profile: preset with { Id = id }));
        }

        return items;
    }

    public async Task<StandardsProfileItemDto> SaveAsync(
        SaveStandardsProfileRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new ArgumentException("Profile name is required.", nameof(request));
        }

        Directory.CreateDirectory(userProfilesDirectory);

        var all = await ListAllAsync(cancellationToken).ConfigureAwait(false);
        var existingFirm = !string.IsNullOrWhiteSpace(request.Id)
            ? all.FirstOrDefault(p => !p.IsReadOnlyPreset && string.Equals(p.Id, request.Id, StringComparison.OrdinalIgnoreCase))
            : null;

        FirmProfile baseProfile;
        if (existingFirm is not null)
        {
            baseProfile = existingFirm.Profile;
        }
        else if (!string.IsNullOrWhiteSpace(request.BasePresetId))
        {
            var match = all.FirstOrDefault(p => string.Equals(p.Id, request.BasePresetId, StringComparison.OrdinalIgnoreCase));
            baseProfile = match?.Profile ?? (all.Count > 0 ? all[0].Profile : new FirmProfile());
        }
        else
        {
            baseProfile = all.Count > 0 ? all[0].Profile : new FirmProfile();
        }

        var id = existingFirm?.Id ?? GenerateUniqueId(request.Name, all);
        var cleanVersion = (request.Version ?? baseProfile.Version ?? "1.0").TrimStart('v');

        var updatedProfile = baseProfile with
        {
            Id = id,
            Version = cleanVersion,
            Name = request.Name.Trim(),
            Defaults = request.Defaults ?? baseProfile.Defaults,
            ComplianceAdvisories = request.ComplianceAdvisories ?? baseProfile.ComplianceAdvisories,
            LayerMappings = request.LayerMappings ?? baseProfile.LayerMappings,
            FamilyBindings = request.FamilyBindings ?? baseProfile.FamilyBindings,
            FallbackFamily = request.FallbackFamily ?? baseProfile.FallbackFamily,
        };

        var targetPath = guard.Validate(
            Path.Combine(userProfilesDirectory, $"{id}{PackExtension}"),
            PipelineFileRole.ProfileWrite);

        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(
                tempPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.Asynchronous))
            {
                await JsonSerializer.SerializeAsync(stream, updatedProfile, PrettyJsonOptions, cancellationToken)
                    .ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }

        return new StandardsProfileItemDto(
            Id: id,
            Category: "firm",
            Version: $"v{cleanVersion}",
            IsReadOnlyPreset: false,
            Profile: updatedProfile);
    }

    public Task DeleteAsync(string profileId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(profileId))
        {
            return Task.CompletedTask;
        }

        var candidate = Path.Combine(userProfilesDirectory, $"{Slugify(profileId)}{PackExtension}");
        if (!File.Exists(candidate))
        {
            candidate = Path.Combine(userProfilesDirectory, $"{Path.GetFileName(profileId)}{PackExtension}");
        }

        if (File.Exists(candidate))
        {
            var validated = guard.Validate(candidate, PipelineFileRole.Profile);
            File.Delete(validated);
        }

        return Task.CompletedTask;
    }

    private string GenerateUniqueId(string name, IReadOnlyList<StandardsProfileItemDto> existing)
    {
        var baseSlug = Slugify(name);
        var candidate = baseSlug;
        var suffix = 2;
        while (existing.Any(p => string.Equals(p.Id, candidate, StringComparison.OrdinalIgnoreCase)) ||
               File.Exists(Path.Combine(userProfilesDirectory, $"{candidate}{PackExtension}")))
        {
            candidate = $"{baseSlug}-{suffix++}";
        }
        return candidate;
    }

    private static string ResolveFileId(string filePath)
    {
        var name = Path.GetFileName(filePath);
        if (name.EndsWith(PackExtension, StringComparison.OrdinalIgnoreCase))
        {
            return name[..^PackExtension.Length];
        }
        return Path.GetFileNameWithoutExtension(filePath);
    }

    private static string Slugify(string value)
    {
        var chars = value.Trim().ToLowerInvariant()
            .Select(ch => char.IsLetterOrDigit(ch) ? ch : '-')
            .ToArray();
        var collapsed = string.Join('-', new string(chars).Split('-', StringSplitOptions.RemoveEmptyEntries));
        return string.IsNullOrWhiteSpace(collapsed) ? "firm-profile" : collapsed;
    }
}
