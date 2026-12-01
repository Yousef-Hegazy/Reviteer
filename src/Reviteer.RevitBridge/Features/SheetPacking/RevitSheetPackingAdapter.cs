#if REVIT_API_AVAILABLE
using Autodesk.Revit.DB;
using Reviteer.RevitBridge.Features.AnnotationPrototype;
using Reviteer.RevitBridge.Features.ModelBuilder;

namespace Reviteer.RevitBridge.Features.SheetPacking;

public sealed class RevitSheetPackingAdapter
{
    public IReadOnlyList<ViewSheet> CreateSheets(
        Document doc,
        SheetPackingPlan plan,
        IReadOnlyDictionary<string, ElementId> viewIdsByPlanId,
        ICollection<string> warnings)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(viewIdsByPlanId);
        ArgumentNullException.ThrowIfNull(warnings);

        if (plan.Sheets.Count == 0)
        {
            return [];
        }

        var titleblocks = new FilteredElementCollector(doc)
            .OfCategory(BuiltInCategory.OST_TitleBlocks)
            .OfClass(typeof(FamilySymbol))
            .Cast<FamilySymbol>()
            .OrderBy(t => t.Id.Value)
            .ToList();

        var matchedTitleblock = titleblocks.FirstOrDefault(t =>
                string.Equals(t.FamilyName, plan.Titleblock.TemplateName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(t.Name, plan.Titleblock.TemplateName, StringComparison.OrdinalIgnoreCase))
            ?? titleblocks.FirstOrDefault();

        var titleblockId = matchedTitleblock?.Id ?? ElementId.InvalidElementId;
        var createdSheets = new List<ViewSheet>(plan.Sheets.Count);

        foreach (var sheetPlan in plan.Sheets)
        {
            var sheet = ViewSheet.Create(doc, titleblockId);
            sheet.SheetNumber = sheetPlan.SheetNumber;
            RevitParameterHelper.TrySetName(sheet, sheetPlan.SheetName, "Sheet", sheetPlan.SheetNumber, warnings);

            foreach (var vp in sheetPlan.Viewports)
            {
                if (!viewIdsByPlanId.TryGetValue(vp.ViewId, out var targetViewId))
                {
                    continue;
                }

                var centerX = RevitUnitConversion.MillimetersToFeet((vp.PlacementMm.MinX + vp.PlacementMm.MaxX) * 0.5);
                var centerY = RevitUnitConversion.MillimetersToFeet((vp.PlacementMm.MinY + vp.PlacementMm.MaxY) * 0.5);
                var origin = new XYZ(centerX, centerY, 0.0);

                try
                {
                    if (vp.Kind == SheetViewportItemKind.Schedule)
                    {
                        ScheduleSheetInstance.Create(doc, sheet.Id, targetViewId, origin);
                    }
                    else if (Viewport.CanAddViewToSheet(doc, sheet.Id, targetViewId))
                    {
                        Viewport.Create(doc, sheet.Id, targetViewId, origin);
                    }
                }
                catch (Exception ex)
                {
                    warnings.Add($"[Sheets] Could not place '{vp.ViewName}' on '{sheetPlan.SheetNumber}': {ex.Message}");
                }
            }

            createdSheets.Add(sheet);
        }

        return createdSheets;
    }
}
#endif
