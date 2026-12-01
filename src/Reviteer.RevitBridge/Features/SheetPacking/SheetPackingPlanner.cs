using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.AnnotationPrototype;
using Reviteer.RevitBridge.Features.ScheduleGeneration;
using Reviteer.RevitBridge.Features.ViewGeneration;

namespace Reviteer.RevitBridge.Features.SheetPacking;

public interface ISheetPackingPlanner
{
    SheetPackingPlan Plan(
        ViewGenerationPlan viewPlan,
        ScheduleGenerationPlan schedulePlan,
        DocumentGenerationOptions? options = null,
        FirmProfile? profile = null);

    SheetPackingPlan PackCandidates(
        IReadOnlyList<SheetViewportCandidate> candidates,
        SheetTitleblockSpec titleblock);
}

/// <summary>
/// Deterministic 2D shelf bin-packer for A1/A3 metric titleblock sheets.
/// </summary>
public sealed class SheetPackingPlanner : ISheetPackingPlanner
{
    public static SheetTitleblockSpec ResolveTitleblockSpec(
        DocumentGenerationOptions? options = null,
        FirmProfile? profile = null)
    {
        var templateName = !string.IsNullOrWhiteSpace(options?.SheetTitleblock)
            ? options.SheetTitleblock!
            : !string.IsNullOrWhiteSpace(profile?.RegionalStyle?.SheetTemplate)
                ? profile.RegionalStyle.SheetTemplate!
                : "Reviteer_A1_Metric_KSA";

        var isA3 = templateName.Contains("A3", StringComparison.OrdinalIgnoreCase);
        return isA3
            ? new SheetTitleblockSpec(templateName, SheetPaperSize.A3, 420.0, 297.0, 10.0, 55.0, 8.0)
            : new SheetTitleblockSpec(templateName, SheetPaperSize.A1, 841.0, 594.0, 15.0, 90.0, 12.0);
    }

    public SheetPackingPlan Plan(
        ViewGenerationPlan viewPlan,
        ScheduleGenerationPlan schedulePlan,
        DocumentGenerationOptions? options = null,
        FirmProfile? profile = null)
    {
        ArgumentNullException.ThrowIfNull(viewPlan);
        ArgumentNullException.ThrowIfNull(schedulePlan);

        var titleblock = ResolveTitleblockSpec(options, profile);
        var candidates = new List<SheetViewportCandidate>();

        foreach (var fp in viewPlan.FloorPlans)
        {
            candidates.Add(FromViewDescriptor(fp, SheetViewportItemKind.FloorPlan));
        }

        if (viewPlan.RoofPlan is { } roof)
        {
            candidates.Add(FromViewDescriptor(roof, SheetViewportItemKind.RoofPlan));
        }

        if (viewPlan.ElevationMarker is { } marker)
        {
            foreach (var elev in marker.Views)
            {
                candidates.Add(FromViewDescriptor(elev, SheetViewportItemKind.Elevation));
            }
        }

        foreach (var section in viewPlan.Sections)
        {
            var spanMm = Math.Sqrt(
                Math.Pow(section.EndMm.X - section.StartMm.X, 2) +
                Math.Pow(section.EndMm.Y - section.StartMm.Y, 2));
            var heightMm = Math.Max(1000.0, section.MaxElevationMm - section.MinElevationMm);
            var scale = Math.Max(1, section.Scale);
            candidates.Add(new SheetViewportCandidate(
                section.SectionId,
                section.Name,
                SheetViewportItemKind.Section,
                Math.Clamp(spanMm / scale, 120.0, 320.0),
                Math.Clamp(heightMm / scale, 80.0, 220.0)));
        }

        foreach (var schedule in schedulePlan.Schedules)
        {
            var width = Math.Clamp(schedule.Fields.Sum(f => f.WidthMm), 120.0, 320.0);
            candidates.Add(new SheetViewportCandidate(
                schedule.ScheduleId,
                schedule.Name,
                SheetViewportItemKind.Schedule,
                width,
                140.0));
        }

        return PackCandidates(candidates, titleblock);
    }

    public SheetPackingPlan PackCandidates(
        IReadOnlyList<SheetViewportCandidate> candidates,
        SheetTitleblockSpec titleblock)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(titleblock);

        if (candidates.Count == 0)
        {
            return new SheetPackingPlan([], titleblock);
        }

        var usable = titleblock.UsableBoundsMm;
        var sheets = new List<PackedSheet>();
        var currentViewports = new List<PackedViewport>();

        var cursorX = usable.MinX;
        var shelfTopY = usable.MaxY;
        var shelfHeight = 0.0;
        var sheetIndex = 1;

        void FlushSheet()
        {
            if (currentViewports.Count == 0)
            {
                return;
            }

            var sheetNumber = $"A-{100 + sheetIndex}";
            var sheetName = BuildSheetName(currentViewports, sheetIndex);
            sheets.Add(new PackedSheet(sheetNumber, sheetName, titleblock, currentViewports.ToArray()));
            currentViewports.Clear();
            sheetIndex++;
            cursorX = usable.MinX;
            shelfTopY = usable.MaxY;
            shelfHeight = 0.0;
        }

        foreach (var candidate in candidates)
        {
            var itemW = Math.Clamp(candidate.WidthMm, 40.0, titleblock.UsableWidthMm);
            var itemH = Math.Clamp(candidate.HeightMm, 40.0, titleblock.UsableHeightMm);

            // If item does not fit horizontally on current shelf, advance to next shelf down.
            if (cursorX + itemW > usable.MaxX + 1e-6)
            {
                cursorX = usable.MinX;
                shelfTopY -= shelfHeight + titleblock.GutterMm;
                shelfHeight = 0.0;
            }

            // If item does not fit vertically on current sheet, start a new sheet.
            if (shelfTopY - itemH < usable.MinY - 1e-6)
            {
                FlushSheet();
            }

            var minX = cursorX;
            var maxX = cursorX + itemW;
            var maxY = shelfTopY;
            var minY = shelfTopY - itemH;

            currentViewports.Add(new PackedViewport(
                candidate.ViewId,
                candidate.ViewName,
                candidate.Kind,
                new BoundingBox2D(minX, minY, maxX, maxY)));

            cursorX = maxX + titleblock.GutterMm;
            shelfHeight = Math.Max(shelfHeight, itemH);
        }

        FlushSheet();
        return new SheetPackingPlan(sheets, titleblock);
    }

    private static SheetViewportCandidate FromViewDescriptor(ViewDescriptor view, SheetViewportItemKind kind)
    {
        var scale = Math.Max(1, view.Scale);
        var bounds = view.CropBoundsMm ?? new BoundingBox2D(0, 0, 15000, 12000);
        var w = Math.Clamp(bounds.Width / scale, 120.0, 340.0);
        var h = Math.Clamp(bounds.Height / scale, 90.0, 250.0);
        return new SheetViewportCandidate(view.ViewId, view.Name, kind, w, h);
    }

    private static string BuildSheetName(IReadOnlyList<PackedViewport> viewports, int sheetIndex)
    {
        var primaryKind = viewports[0].Kind;
        return primaryKind switch
        {
            SheetViewportItemKind.FloorPlan => $"Floor Plans - Sheet {sheetIndex}",
            SheetViewportItemKind.RoofPlan => $"Roof Plan - Sheet {sheetIndex}",
            SheetViewportItemKind.Elevation => $"Elevations - Sheet {sheetIndex}",
            SheetViewportItemKind.Section => $"Sections - Sheet {sheetIndex}",
            SheetViewportItemKind.Schedule => $"Schedules - Sheet {sheetIndex}",
            _ => $"Documentation - Sheet {sheetIndex}"
        };
    }
}
