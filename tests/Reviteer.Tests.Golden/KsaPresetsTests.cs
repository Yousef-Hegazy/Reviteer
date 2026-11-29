using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Reviteer.Contracts;
using Reviteer.Enrichment.Features.DeterministicMapping;
using Reviteer.Standards.Features.KsaPresets;
using Reviteer.Standards.Features.ProfileLoader;
using Xunit;

namespace Reviteer.Tests.Golden;

public sealed class KsaPresetsTests
{
    [Fact]
    public async Task BuiltInPresetsLoadValidateAndIncludeNajdiPartnerAndGlobalPacks()
    {
        var services = new ServiceCollection()
            .AddProfileLoader()
            .AddKsaPresets()
            .BuildServiceProvider();

        var catalog = services.GetRequiredService<IKsaPresetCatalog>();
        var profiles = await catalog.ListBuiltInProfilesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(7, profiles.Count);
        foreach (var profile in profiles)
        {
            FirmProfileValidator.Validate(profile);
        }

        var ids = profiles.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("ksa-central-najdi-villa-traditional", ids);
        Assert.Contains("ksa-central-najdi-villa-transitional", ids);
        Assert.Contains("ksa-central-najdi-villa-contemporary", ids);
        Assert.Contains("ksa-central-najdi-commercial-transitional", ids);
        Assert.Contains("ksa-partner-office-riyadh", ids);
        Assert.Contains("global-aia-metric", ids);
        Assert.Contains("global-iso19650-metric", ids);

        var traditional = await catalog.GetByIdAsync("ksa-central-najdi-villa-traditional", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(NajdiStyleTier.Traditional, traditional.RegionalStyle?.StyleTier);
        Assert.True(traditional.ComplianceAdvisories?.RequiresSteppedNajdiParapet);
        Assert.Equal(20.0, traditional.ComplianceAdvisories?.MaxSouthWestWwrPercent);
        Assert.Contains(traditional.WallThicknessCatalog!, w => w.IsExterior && w.RevitWallType == "KSA_Najdi_Ext_Insulated_300mm");

        var contemporary = await catalog.GetByIdAsync("ksa-central-najdi-villa-contemporary", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(NajdiStyleTier.Contemporary, contemporary.RegionalStyle?.StyleTier);
        Assert.False(contemporary.ComplianceAdvisories?.RequiresSteppedNajdiParapet);
    }

    [Fact]
    public async Task NajdiAndPartnerOfficePresetsMapEnglishAndArabicCadLayersDeterministically()
    {
        var catalog = new KsaPresetCatalog(new FirmProfileLoader());
        var partner = await catalog.GetByIdAsync("ksa-partner-office-riyadh", cancellationToken: TestContext.Current.CancellationToken);
        var mapper = new DeterministicRuleMapper();

        var results = mapper.Map(partner, ["جدار-خارجي", "A-WALL-BLK", "محاور", "سترة", "اسماء-الغرف"]);
        var byLayer = results.ToDictionary(r => r.Layer, StringComparer.Ordinal);

        Assert.Equal("WallsExterior", byLayer["جدار-خارجي"].Category);
        Assert.Equal("KSA_Partner_Ext_Insulated_300mm", byLayer["جدار-خارجي"].Family);
        Assert.False(byLayer["جدار-خارجي"].IsUnmapped);

        Assert.Equal("WallsInterior", byLayer["A-WALL-BLK"].Category);
        Assert.Equal("KSA_Partner_Int_Block_200mm", byLayer["A-WALL-BLK"].Family);

        Assert.Equal("Grids", byLayer["محاور"].Category);
        Assert.Equal("Parapets", byLayer["سترة"].Category);
        Assert.Equal("Rooms", byLayer["اسماء-الغرف"].Category);
    }

    [Fact]
    public async Task PortableProfilePacksRoundTripViaJsonAndZipAndSupportDropInRegions()
    {
        var catalog = new KsaPresetCatalog(new FirmProfileLoader());
        var source = await catalog.GetByIdAsync("ksa-central-najdi-villa-transitional", cancellationToken: TestContext.Current.CancellationToken);

        await using var jsonStream = new MemoryStream();
        await catalog.ExportPackAsync(source, jsonStream, asZip: false, TestContext.Current.CancellationToken);
        jsonStream.Position = 0;
        var fromJson = await catalog.LoadPackAsync(jsonStream, "custom.reviteer-profile.json", TestContext.Current.CancellationToken);
        Assert.Equal(source.Name, fromJson.Name);
        Assert.Equal(source.ComplianceAdvisories, fromJson.ComplianceAdvisories);

        await using var zipStream = new MemoryStream();
        await catalog.ExportPackAsync(source, zipStream, asZip: true, TestContext.Current.CancellationToken);
        zipStream.Position = 0;
        var fromZip = await catalog.LoadPackAsync(zipStream, "najdi-pack.zip", TestContext.Current.CancellationToken);
        Assert.Equal(source.Name, fromZip.Name);
        Assert.Equal(source.WallThicknessCatalog?.Count, fromZip.WallThicknessCatalog?.Count);

        var tempDir = Path.Combine(Path.GetTempPath(), $"reviteer-packs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var hejaziProfile = source with
            {
                Id = "ksa-coastal-hejazi-villa",
                Name = "Coastal Hejazi (Jeddah) — Villa",
                RegionalStyle = new ProfileRegionalStyle("coastal-hejazi", "Coastal Hejazi (Jeddah)", "العمارة الحجازية الساحلية (جدة)", "Villa")
            };
            var packPath = Path.Combine(tempDir, "ksa-coastal-hejazi-villa.reviteer-profile.json");
            await using (var fs = new FileStream(packPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
            {
                await catalog.ExportPackAsync(hejaziProfile, fs, asZip: false, TestContext.Current.CancellationToken);
            }

            var descriptors = await catalog.ListDescriptorsAsync([tempDir], TestContext.Current.CancellationToken);
            Assert.Contains(descriptors, d => d.Id == "ksa-coastal-hejazi-villa" && d.RegionCode == "coastal-hejazi");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task RejectsZipWithoutProfileAndInvalidComplianceThresholds()
    {
        var catalog = new KsaPresetCatalog(new FirmProfileLoader());
        await using var emptyZip = new MemoryStream();
        using (var archive = new ZipArchive(emptyZip, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("notes.txt");
            await using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            await writer.WriteAsync("hello");
        }
        emptyZip.Position = 0;

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            catalog.LoadPackAsync(emptyZip, "invalid.zip", TestContext.Current.CancellationToken));

        var loader = new FirmProfileLoader();
        await using var badThresholds = new MemoryStream(Encoding.UTF8.GetBytes(
            """
            {
              "name": "Invalid SBC",
              "complianceAdvisories": {
                "codeReference": "SBC 1101",
                "maxSouthWestWwrPercent": 150
              }
            }
            """));
        await Assert.ThrowsAsync<JsonException>(() => loader.LoadAsync(badThresholds, TestContext.Current.CancellationToken));
    }
}
