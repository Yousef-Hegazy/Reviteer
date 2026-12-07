using System.Text.Json.Serialization;

namespace Reviteer.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter<NajdiStyleTier>))]
public enum NajdiStyleTier { Traditional, Transitional, Contemporary }

public sealed record ProfileRegionalStyle(
    string RegionCode,
    string RegionName,
    string? RegionNameAr = null,
    string BuildingTypology = "Residential",
    NajdiStyleTier? StyleTier = null,
    string? SheetTemplate = null);

public sealed record ComplianceAdvisoryRules
{
    public string CodeReference { get; init; } = "SBC 1101 + Saudi Architecture Characters Map (Najdi)";
    public double MaxGroundFloorHeightMm { get; init; } = 4500;
    public double MinBedroomAreaM2 { get; init; } = 6.5;
    public double MinHabitableCeilingHeightMm { get; init; } = 2700;
    public double MinWetAreaCeilingHeightMm { get; init; } = 2400;
    public double MaxSouthWestWwrPercent { get; init; } = 25.0;
    public double FrontSetbackMinMm { get; init; } = 3000;
    public double SideRearSetbackMinMm { get; init; } = 2000;
    public double MaxGroundCoveragePercent { get; init; } = 75.0;
    public double MinExteriorWallThicknessMm { get; init; } = 280;
    public bool RequiresSteppedNajdiParapet { get; init; }
    public double MinParapetHeightMm { get; init; } = 1050;
    public double MaxParapetHeightMm { get; init; } = 1800;
}

public sealed record WallThicknessCatalogEntry(
    double MinMm,
    double MaxMm,
    bool IsExterior,
    string RevitWallType);

public sealed record FirmProfile
{
    public string? Id { get; init; }
    public string? Version { get; init; }
    public string Name { get; init; } = string.Empty;
    public ProfileRegionalStyle? RegionalStyle { get; init; }
    public FirmProfileDefaults Defaults { get; init; } = new();
    public ComplianceAdvisoryRules? ComplianceAdvisories { get; init; }
    public FirmProfileLayerMappings LayerMappings { get; init; } = new();
    public IReadOnlyDictionary<string, string> FamilyBindings { get; init; } = new Dictionary<string, string>();
    public string FallbackFamily { get; init; } = "Default";
    public IReadOnlyList<WallThicknessCatalogEntry>? WallThicknessCatalog { get; init; }
}

public sealed record FirmProfileDefaults
{
    public double GroundFloorElevationAboveStreetMm { get; init; } = 450;
    public double FloorToFloorGroundMm { get; init; } = 3600;
    public double FloorToFloorTypicalMm { get; init; } = 3400;
    public double FloorFinishThicknessMm { get; init; } = 100;
    public double SlabThicknessMm { get; init; } = 200;
    public double WetAreaSlabDropMm { get; init; } = 120;
    public double ParapetHeightMm { get; init; } = 1200;
    public double BoundaryWallHeightMm { get; init; } = 2800;
    public double BoundaryWallThicknessMm { get; init; } = 200;
    public double RoofSlabThicknessMm { get; init; } = 250;
    public double RoofInsulationBuildupMm { get; init; } = 150;
    public double RoofSlopePercent { get; init; } = 1.5;
    public double DoorHeadHeightMm { get; init; } = 2200;
    public double MainDoorWidthMm { get; init; } = 1200;
    public double InteriorDoorWidthMm { get; init; } = 900;
    public double BathroomDoorWidthMm { get; init; } = 800;
    public double WindowSillHeightMm { get; init; } = 1000;
    public double WetAreaWindowSillHeightMm { get; init; } = 1550;
    public double WindowHeadHeightMm { get; init; } = 2200;
    public double CurtainWallMullionSpacingMm { get; init; } = 1200;
    public double CurtainWallTransomHeightMm { get; init; } = 2200;
    public double StairMaxRiserHeightMm { get; init; } = 175;
    public double StairMinTreadDepthMm { get; init; } = 280;
    public double StairMinWidthMm { get; init; } = 1200;
    public double StairLandingThicknessMm { get; init; } = 200;
    public double StairRailingHeightMm { get; init; } = 900;
    public double BalconyRailingHeightMm { get; init; } = 1050;
    public double RampMaxSlopeRatio { get; init; } = 12.0;
    public double RampThicknessMm { get; init; } = 200;
    public double CeilingHeightHabitableMm { get; init; } = 3000;
    public double CeilingHeightWetAreasMm { get; init; } = 2650;
    public double CeilingThicknessMm { get; init; } = 15;
    public double DefaultBeamDepthMm { get; init; } = 500;
    public double DefaultBeamWidthMm { get; init; } = 200;
}

public sealed record FirmProfileLayerMappings
{
    public IReadOnlyList<string>? WallsExterior { get; init; }
    public IReadOnlyList<string>? WallsInterior { get; init; }
    public IReadOnlyList<string>? Doors { get; init; }
    public IReadOnlyList<string>? Windows { get; init; }
    public IReadOnlyList<string>? Columns { get; init; }
    public IReadOnlyList<string>? Slabs { get; init; }
    public IReadOnlyList<string>? Rooms { get; init; }
    public IReadOnlyList<string>? WallsBoundary { get; init; }
    public IReadOnlyList<string>? CurtainWalls { get; init; }
    public IReadOnlyList<string>? Stairs { get; init; }
    public IReadOnlyList<string>? Ramps { get; init; }
    public IReadOnlyList<string>? Ceilings { get; init; }
    public IReadOnlyList<string>? Roofs { get; init; }
    public IReadOnlyList<string>? Shafts { get; init; }
    public IReadOnlyList<string>? Beams { get; init; }
    public IReadOnlyList<string>? Grids { get; init; }
    public IReadOnlyList<string>? Parapets { get; init; }
    /// <summary>Text layers whose values are level or wall heights (e.g. HH, HGT). Entries may be wildcard patterns.</summary>
    public IReadOnlyList<string>? HeightAnnotations { get; init; }
}
