using Reviteer.RevitBridge.Features.AnnotationPrototype;

namespace Reviteer.RevitBridge.Features.SheetPacking;

public enum SheetPaperSize
{
    A1,
    A3
}

public enum SheetViewportItemKind
{
    FloorPlan,
    RoofPlan,
    Elevation,
    Section,
    Schedule
}

public sealed record SheetTitleblockSpec(
    string TemplateName,
    SheetPaperSize PaperSize,
    double SheetWidthMm,
    double SheetHeightMm,
    double MarginMm,
    double TitleblockStripWidthMm,
    double GutterMm)
{
    public double UsableWidthMm => SheetWidthMm - (2.0 * MarginMm) - TitleblockStripWidthMm;
    public double UsableHeightMm => SheetHeightMm - (2.0 * MarginMm);
    public BoundingBox2D UsableBoundsMm => new(
        MarginMm,
        MarginMm,
        SheetWidthMm - MarginMm - TitleblockStripWidthMm,
        SheetHeightMm - MarginMm);
}

public sealed record SheetViewportCandidate(
    string ViewId,
    string ViewName,
    SheetViewportItemKind Kind,
    double WidthMm,
    double HeightMm);

public sealed record PackedViewport(
    string ViewId,
    string ViewName,
    SheetViewportItemKind Kind,
    BoundingBox2D PlacementMm);

public sealed record PackedSheet(
    string SheetNumber,
    string SheetName,
    SheetTitleblockSpec Titleblock,
    IReadOnlyList<PackedViewport> Viewports);

public sealed record SheetPackingPlan(
    IReadOnlyList<PackedSheet> Sheets,
    SheetTitleblockSpec Titleblock);
