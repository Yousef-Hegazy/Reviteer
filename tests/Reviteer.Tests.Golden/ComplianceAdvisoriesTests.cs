using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Reviteer.Contracts;
using Reviteer.Enrichment.Features.ComplianceAdvisories;
using Reviteer.Standards.Features.KsaPresets;
using Reviteer.Standards.Features.ProfileLoader;
using Xunit;

namespace Reviteer.Tests.Golden;

public sealed class ComplianceAdvisoriesTests
{
    private static Point2[] Rect(double x, double y, double width, double height) =>
    [
        new(x, y),
        new(x + width, y),
        new(x + width, y + height),
        new(x, y + height)
    ];

    [Fact]
    public async Task CompliantNajdiTransitionalVillaProducesNoAdvisoriesAndMatchesMetrics()
    {
        var services = new ServiceCollection()
            .AddProfileLoader()
            .AddKsaPresets()
            .AddComplianceAdvisories()
            .BuildServiceProvider();

        var catalog = services.GetRequiredService<IKsaPresetCatalog>();
        var evaluator = services.GetRequiredService<IComplianceAdvisoryEvaluator>();
        var profile = await catalog.GetByIdAsync("ksa-central-najdi-villa-transitional", cancellationToken: TestContext.Current.CancellationToken);

        // Plot: 20m x 25m (500 m2). Building footprint: 12m x 15m (180 m2 -> 36% coverage)
        // Front (South) setback: 4000mm (>=3000mm), Side/Rear setbacks: 4000mm & 6000mm (>=2000mm).
        var siteBoundary = Rect(0, 0, 20_000, 25_000);
        var model = new SemanticBuildingModel
        {
            ProjectInfo = new ProjectInfo { Name = "Najdi Villa", TrueNorthAngleDeg = 0 },
            Levels =
            [
                new("L1", "Ground", 450),
                new("L2", "First", 4050),
                new("L3", "Roof", 7450)
            ],
            FloorSlabs =
            [
                new("slab-1", "L1", Rect(4000, 4000, 12_000, 15_000), 200),
                new("slab-wet", "L1", Rect(4000, 14_000, 3000, 3000), 200, -120, IsWetArea: true)
            ],
            Walls =
            [
                // South wall (12m x 3.6m = 43.2 m2)
                new("w-south", "L1", new(4000, 4000), new(16_000, 4000), 300, 3600, WallRole.Exterior),
                // West wall (15m x 3.6m = 54.0 m2)
                new("w-west", "L1", new(4000, 19_000), new(4000, 4000), 300, 3600, WallRole.Exterior),
                // North wall (12m x 3.6m)
                new("w-north", "L1", new(16_000, 19_000), new(4000, 19_000), 300, 3600, WallRole.Exterior),
                // East wall (15m x 3.6m)
                new("w-east", "L1", new(16_000, 4000), new(16_000, 19_000), 300, 3600, WallRole.Exterior),
                // Stepped Najdi parapets on Roof level
                new("p-1", "L3", new(4000, 4000), new(10_000, 4000), 200, 1200, WallRole.Parapet),
                new("p-2", "L3", new(10_000, 4000), new(16_000, 4000), 200, 1500, WallRole.Parapet),
                new("p-3", "L3", new(16_000, 4000), new(16_000, 19_000), 200, 1200, WallRole.Parapet)
            ],
            Openings =
            [
                // South/West windows: 2 * 1200x1200 = 2.88 m2 out of 97.2 m2 => ~2.96% (<= 25%)
                new("win-s1", "w-south", OpeningKind.Window, new(8000, 4000), 1200, 1200, 1000),
                new("win-w1", "w-west", OpeningKind.Window, new(4000, 10_000), 1200, 1200, 1000),
                // Large North courtyard glazing does not violate South/West solar limit
                new("win-n1", "w-north", OpeningKind.Window, new(10_000, 19_000), 6000, 2400, 300)
            ],
            Rooms =
            [
                new("r-bed1", "L1", "Master Bedroom", Rect(4500, 4500, 4000, 4500)),
                new("r-bath1", "L1", "حمام", Rect(4000, 14_000, 3000, 3000))
            ],
            Ceilings =
            [
                new("c-bed", "L1", Rect(4500, 4500, 4000, 4500), 3000, 15),
                new("c-bath", "L1", Rect(4000, 14_000, 3000, 3000), 2600, 15)
            ],
            Roofs =
            [
                new("roof-1", "L3", Rect(4000, 4000, 12_000, 15_000), 250, 1.5)
            ]
        };

        var report = await evaluator.EvaluateAsync(new ComplianceEvaluationRequest
        {
            Profile = profile,
            Model = model,
            SiteBoundary = siteBoundary
        }, TestContext.Current.CancellationToken);

        Assert.Empty(report.ComplianceAdvisories);
        Assert.Equal(3600, report.Metrics.GroundFloorHeightMm);
        Assert.Equal(3000, report.Metrics.MinHabitableCeilingHeightMm);
        Assert.Equal(2600, report.Metrics.MinWetAreaCeilingHeightMm);
        Assert.Equal(18, report.Metrics.MinBedroomAreaM2);
        Assert.Equal(4000, report.Metrics.FrontSetbackMm);
        Assert.Equal(4000, report.Metrics.SideRearSetbackMm);
        Assert.Equal(36, report.Metrics.GroundCoveragePercent);
        Assert.InRange(report.Metrics.SouthWestWwrPercent!.Value, 2.9, 3.0);
    }

    [Fact]
    public async Task DetectsNonBlockingSbc1101AndNajdiViolationsDeterministically()
    {
        var catalog = new KsaPresetCatalog(new FirmProfileLoader());
        var profile = await catalog.GetByIdAsync("ksa-central-najdi-villa-traditional", cancellationToken: TestContext.Current.CancellationToken);
        var evaluator = new ComplianceAdvisoryEvaluator();

        // Site via WallRole.Boundary: 10m x 10m = 100 m2.
        // Building footprint: 9m x 9m = 81% coverage (>75%), front setback 500mm (<3000), side setback 500mm (<2000).
        var model = new SemanticBuildingModel
        {
            Levels =
            [
                new("L1", "Ground", 0),
                new("L2", "First", 4800), // 4800mm (>4500mm)
                new("L3", "Roof", 8200)
            ],
            FloorSlabs =
            [
                new("slab-1", "L1", Rect(500, 500, 9000, 9000), 200)
            ],
            Walls =
            [
                // Closed boundary walls
                new("b-1", "L1", new(0, 0), new(10_000, 0), 200, 2800, WallRole.Boundary),
                new("b-2", "L1", new(10_000, 0), new(10_000, 10_000), 200, 2800, WallRole.Boundary),
                new("b-3", "L1", new(10_000, 10_000), new(0, 10_000), 200, 2800, WallRole.Boundary),
                new("b-4", "L1", new(0, 10_000), new(0, 0), 200, 2800, WallRole.Boundary),
                // Thin uninsulated South wall (200mm < 280mm)
                new("w-south", "L1", new(500, 500), new(9500, 500), 200, 3000, WallRole.Exterior),
                // Uniform flat parapets on Traditional profile
                new("p-1", "L3", new(500, 500), new(5000, 500), 200, 900, WallRole.Parapet),
                new("p-2", "L3", new(5000, 500), new(9500, 500), 200, 900, WallRole.Parapet),
                new("p-3", "L3", new(9500, 500), new(9500, 9500), 200, 900, WallRole.Parapet)
            ],
            Openings =
            [
                // South window: 6m x 2m = 12 m2 on 9m x 3m = 27 m2 => 44.4% WWR (>20%)
                new("win-s1", "w-south", OpeningKind.Window, new(5000, 500), 6000, 2000, 500)
            ],
            Rooms =
            [
                new("r-bed", "L1", "غرفة نوم", Rect(1500, 1500, 2000, 2500)), // 5.0 m2 (<6.5 m2)
                new("r-bath", "L1", "Bathroom", Rect(4000, 1500, 2000, 2000))
            ],
            Ceilings =
            [
                new("c-hab", "L1", Rect(1500, 1500, 2000, 2500), 2550, 15), // <2700mm
                new("c-wet", "L1", Rect(4000, 1500, 2000, 2000), 2200, 15)  // <2400mm
            ],
            Roofs =
            [
                new("roof-1", "L3", Rect(500, 500, 9000, 9000), 250, 1.5)
            ]
        };

        var request = new ComplianceEvaluationRequest { Profile = profile, Model = model };
        var report = await evaluator.EvaluateAsync(request, TestContext.Current.CancellationToken);
        var repeat = await evaluator.EvaluateAsync(request, TestContext.Current.CancellationToken);

        Assert.All(report.ComplianceAdvisories, a => Assert.False(a.IsBlocking));
        var codes = report.ComplianceAdvisories.Select(a => a.RuleCode).ToHashSet(StringComparer.Ordinal);

        Assert.Contains("SBC_MAX_GROUND_FLOOR_HEIGHT", codes);
        Assert.Contains("SBC_MIN_HABITABLE_CEILING", codes);
        Assert.Contains("SBC_MIN_WET_AREA_CEILING", codes);
        Assert.Contains("SBC_MIN_BEDROOM_AREA", codes);
        Assert.Contains("NAJDI_MAX_SW_WWR", codes);
        Assert.Contains("SBC_MAX_GROUND_COVERAGE", codes);
        Assert.Contains("SBC_MIN_FRONT_SETBACK", codes);
        Assert.Contains("SBC_MIN_SIDE_REAR_SETBACK", codes);
        Assert.Contains("NAJDI_EXTERIOR_WALL_INSULATION", codes);
        Assert.Contains("NAJDI_PARAPET_HEIGHT", codes);
        Assert.Contains("NAJDI_STEPPED_PARAPET_REQUIRED", codes);

        var json1 = JsonSerializer.Serialize(report, ReviteerJsonContext.Default.ComplianceAdvisoryReport);
        var json2 = JsonSerializer.Serialize(repeat, ReviteerJsonContext.Default.ComplianceAdvisoryReport);
        Assert.Equal(json1, json2);
        Assert.Contains("\"complianceAdvisories\":", json1, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HandlesGlobalProfilesMissingSiteContextAndTrueNorthRotation()
    {
        var catalog = new KsaPresetCatalog(new FirmProfileLoader());
        var aia = await catalog.GetByIdAsync("global-aia-metric", cancellationToken: TestContext.Current.CancellationToken);
        var najdi = await catalog.GetByIdAsync("ksa-central-najdi-villa-transitional", cancellationToken: TestContext.Current.CancellationToken);
        var evaluator = new ComplianceAdvisoryEvaluator();

        var baseModel = new SemanticBuildingModel
        {
            ProjectInfo = new ProjectInfo { Name = "Rotated", TrueNorthAngleDeg = -90 },
            Levels = [new("L1", "Ground", 0), new("L2", "Roof", 3600)],
            FloorSlabs = [new("s1", "L1", Rect(0, 0, 10_000, 10_000), 200)],
            Walls =
            [
                // Project East wall becomes True South when TrueNorthAngleDeg = -90
                new("w-east", "L1", new(10_000, 0), new(10_000, 10_000), 300, 3600, WallRole.Exterior)
            ],
            Openings =
            [
                new("win-e", "w-east", OpeningKind.Window, new(10_000, 5000), 4000, 3000, 300) // 12/36 = 33.3% > 25%
            ],
            Roofs = [new("r1", "L2", Rect(0, 0, 10_000, 10_000), 250, 1.5)]
        };

        var globalReport = await evaluator.EvaluateAsync(new ComplianceEvaluationRequest
        {
            Profile = aia,
            Model = baseModel
        }, TestContext.Current.CancellationToken);
        Assert.Empty(globalReport.ComplianceAdvisories);

        var najdiReport = await evaluator.EvaluateAsync(new ComplianceEvaluationRequest
        {
            Profile = najdi,
            Model = baseModel
        }, TestContext.Current.CancellationToken);

        var codes = najdiReport.ComplianceAdvisories.Select(a => a.RuleCode).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("NAJDI_MAX_SW_WWR", codes);
        Assert.Contains("NAJDI_MISSING_PARAPET", codes);
        Assert.Contains("SBC_SITE_BOUNDARY_NOT_PROVIDED", codes);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            evaluator.EvaluateAsync(new ComplianceEvaluationRequest { Profile = najdi, Model = baseModel }, cts.Token));
    }
}
