#if REVIT_API_AVAILABLE
using Autodesk.Revit.DB;
using Reviteer.Contracts;

namespace Reviteer.RevitBridge.Features.ModelBuilder;

/// <summary>
/// Revit API adapter over <see cref="ElementTypeResolver"/> that caches per-pass type/symbol catalogs,
/// duplicates missing wall types safely, and activates <see cref="FamilySymbol"/> instances once per symbol.
/// </summary>
internal sealed class RevitTypeLookupHelper(Document doc, List<string> warnings)
{
    private readonly Document _doc = doc;
    private readonly List<string> _warnings = warnings;
    private readonly HashSet<long> _activatedSymbolIds = [];

    private Dictionary<long, WallType>? _wallTypesById;
    private List<WallTypeSnapshot>? _wallTypeSnapshots;
    private HashSet<string>? _usedWallTypeNames;

    private Dictionary<long, FloorType>? _floorTypesById;
    private List<FloorTypeSnapshot>? _floorTypeSnapshots;

    private readonly Dictionary<RevitElementCategoryKind, Dictionary<long, FamilySymbol>> _symbolsByCategory = [];
    private readonly Dictionary<RevitElementCategoryKind, List<FamilySymbolSnapshot>> _symbolSnapshotsByCategory = [];

    public void ResetPassCaches()
    {
        _wallTypesById = null;
        _wallTypeSnapshots = null;
        _usedWallTypeNames = null;
        _floorTypesById = null;
        _floorTypeSnapshots = null;
        _symbolsByCategory.Clear();
        _symbolSnapshotsByCategory.Clear();
    }

    public WallType? ResolveWallType(WallElement wall)
    {
        EnsureWallTypeCache();

        var resolution = ElementTypeResolver.ResolveWallType(
            wall.TypeName,
            wall.SourceTypeName,
            wall.ThicknessMm,
            _wallTypeSnapshots!,
            _usedWallTypeNames!,
            wall.Id);

        if (resolution.Warning is not null)
        {
            _warnings.Add(resolution.Warning);
        }

        if (resolution.Kind == TypeResolutionKind.SkippedNoCategory)
        {
            return null;
        }

        if (resolution.Kind == TypeResolutionKind.DuplicateRequested
            && resolution.SourceTypeForDuplication is { } sourceSnapshot
            && resolution.DuplicatedTypeName is { } duplicatedName)
        {
            var sourceType = _wallTypesById![sourceSnapshot.ElementId];
            var duplicated = (WallType)sourceType.Duplicate(duplicatedName);
            TryApplyWallWidth(duplicated, resolution.TargetWidthFeet, forceSingleLayer: wall.SourceTypeName is null, wall.Id);

            _wallTypesById[duplicated.Id.Value] = duplicated;
            _wallTypeSnapshots!.Add(new WallTypeSnapshot(
                duplicated.Id.Value,
                duplicated.FamilyName,
                duplicated.Name,
                duplicated.Width,
                duplicated.Kind == WallKind.Basic));
            return duplicated;
        }

        return resolution.MatchedType is { } matched
            ? _wallTypesById![matched.ElementId]
            : null;
    }

    public FloorType? ResolveFloorType(FloorSlab floor)
    {
        EnsureFloorTypeCache();

        var resolution = ElementTypeResolver.ResolveFloorType(
            floor.FamilyName,
            floor.ThicknessMm,
            _floorTypeSnapshots!,
            floor.Id);

        if (resolution.Warning is not null)
        {
            _warnings.Add(resolution.Warning);
        }

        if (resolution.Kind == TypeResolutionKind.SkippedNoCategory || resolution.MatchedType is null)
        {
            return null;
        }

        return _floorTypesById![resolution.MatchedType.ElementId];
    }

    public FamilySymbol? ResolveAndActivateSymbol(
        RevitElementCategoryKind categoryKind,
        string? requestedFamilyName,
        double widthMm,
        double secondaryMm,
        string elementId)
    {
        EnsureSymbolCache(categoryKind);
        var snapshots = _symbolSnapshotsByCategory[categoryKind];

        var resolution = ElementTypeResolver.ResolveFamilySymbol(
            categoryKind,
            requestedFamilyName,
            widthMm,
            secondaryMm,
            snapshots,
            elementId);

        if (resolution.Warning is not null)
        {
            _warnings.Add(resolution.Warning);
        }

        if (resolution.Kind == TypeResolutionKind.SkippedNoCategory || resolution.MatchedSymbol is null)
        {
            return null;
        }

        var symbol = _symbolsByCategory[categoryKind][resolution.MatchedSymbol.ElementId];
        EnsureSymbolActivated(symbol);
        return symbol;
    }

    public void EnsureSymbolActivated(FamilySymbol symbol)
    {
        if (!symbol.IsActive && _activatedSymbolIds.Add(symbol.Id.Value))
        {
            symbol.Activate();
            _doc.Regenerate();
        }
    }

    public static Parameter? FindParameter(Element element, BuiltInParameter builtin, string name)
        => element.get_Parameter(builtin)
           ?? element.Parameters.Cast<Parameter>().FirstOrDefault(p => string.Equals(p.Definition?.Name, name, StringComparison.OrdinalIgnoreCase));

    private void EnsureWallTypeCache()
    {
        if (_wallTypesById is not null)
        {
            return;
        }

        var allWallTypes = new FilteredElementCollector(_doc)
            .OfClass(typeof(WallType))
            .Cast<WallType>()
            .OrderBy(t => t.FamilyName, StringComparer.Ordinal)
            .ThenBy(t => t.Name, StringComparer.Ordinal)
            .ToArray();

        _wallTypesById = allWallTypes.ToDictionary(t => t.Id.Value);
        _wallTypeSnapshots = allWallTypes
            .Select(t => new WallTypeSnapshot(t.Id.Value, t.FamilyName, t.Name, t.Width, t.Kind == WallKind.Basic))
            .ToList();
        _usedWallTypeNames = allWallTypes
            .Select(t => t.Name)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private void EnsureFloorTypeCache()
    {
        if (_floorTypesById is not null)
        {
            return;
        }

        var floorTypes = new FilteredElementCollector(_doc)
            .OfClass(typeof(FloorType))
            .Cast<FloorType>()
            .OrderBy(t => t.IsFoundationSlab)
            .ThenBy(t => t.FamilyName, StringComparer.Ordinal)
            .ThenBy(t => t.Name, StringComparer.Ordinal)
            .ToArray();

        _floorTypesById = floorTypes.ToDictionary(t => t.Id.Value);
        _floorTypeSnapshots = floorTypes
            .Select(t => new FloorTypeSnapshot(t.Id.Value, t.FamilyName, t.Name, GetFloorThicknessFeet(t), t.IsFoundationSlab))
            .ToList();
    }

    private void EnsureSymbolCache(RevitElementCategoryKind categoryKind)
    {
        if (_symbolsByCategory.ContainsKey(categoryKind))
        {
            return;
        }

        var categories = categoryKind switch
        {
            RevitElementCategoryKind.Door => new[] { (BuiltInCategory.OST_Doors, true) },
            RevitElementCategoryKind.Window => new[] { (BuiltInCategory.OST_Windows, true) },
            RevitElementCategoryKind.Column => new[]
            {
                (BuiltInCategory.OST_Columns, true),
                (BuiltInCategory.OST_StructuralColumns, false)
            },
            _ => throw new ArgumentOutOfRangeException(nameof(categoryKind), categoryKind, "Unsupported symbol category.")
        };

        var byId = new Dictionary<long, FamilySymbol>();
        var snapshots = new List<FamilySymbolSnapshot>();

        foreach (var (category, isPrimary) in categories)
        {
            var symbols = new FilteredElementCollector(_doc)
                .OfCategory(category)
                .OfClass(typeof(FamilySymbol))
                .Cast<FamilySymbol>()
                .OrderBy(s => s.FamilyName, StringComparer.Ordinal)
                .ThenBy(s => s.Name, StringComparer.Ordinal);

            foreach (var symbol in symbols)
            {
                if (!byId.TryAdd(symbol.Id.Value, symbol))
                {
                    continue;
                }

                var (widthFeet, secondaryFeet) = ExtractSymbolDimensions(categoryKind, symbol);
                snapshots.Add(new FamilySymbolSnapshot(
                    symbol.Id.Value,
                    symbol.FamilyName,
                    symbol.Name,
                    widthFeet,
                    secondaryFeet,
                    isPrimary));
            }
        }

        _symbolsByCategory[categoryKind] = byId;
        _symbolSnapshotsByCategory[categoryKind] = snapshots;
    }

    private static (double? WidthFeet, double? SecondaryFeet) ExtractSymbolDimensions(
        RevitElementCategoryKind categoryKind,
        FamilySymbol symbol) => categoryKind switch
        {
            RevitElementCategoryKind.Door => (
                TryGetPositiveDoubleParameter(symbol, BuiltInParameter.DOOR_WIDTH, "Width"),
                TryGetPositiveDoubleParameter(symbol, BuiltInParameter.DOOR_HEIGHT, "Height")),
            RevitElementCategoryKind.Window => (
                TryGetPositiveDoubleParameter(symbol, BuiltInParameter.WINDOW_WIDTH, "Width"),
                TryGetPositiveDoubleParameter(symbol, BuiltInParameter.WINDOW_HEIGHT, "Height")),
            RevitElementCategoryKind.Column => (
                TryGetPositiveDoubleParameter(symbol, BuiltInParameter.FAMILY_WIDTH_PARAM, "Width", "b", "Diameter"),
                TryGetPositiveDoubleParameter(symbol, BuiltInParameter.FAMILY_HEIGHT_PARAM, "Depth", "h")),
            _ => (null, null)
        };

    private static double? GetFloorThicknessFeet(FloorType floorType)
    {
        var param = floorType.get_Parameter(BuiltInParameter.FLOOR_ATTR_THICKNESS_PARAM);
        if (param is { StorageType: StorageType.Double } && param.AsDouble() > 0)
        {
            return param.AsDouble();
        }

        var structureWidth = floorType.GetCompoundStructure()?.GetWidth();
        return structureWidth is > 0 ? structureWidth : null;
    }

    private static double? TryGetPositiveDoubleParameter(Element element, BuiltInParameter builtin, params string[] names)
    {
        var builtinParam = element.get_Parameter(builtin);
        if (builtinParam is { StorageType: StorageType.Double } && builtinParam.AsDouble() > 0)
        {
            return builtinParam.AsDouble();
        }

        foreach (var name in names)
        {
            var named = element.Parameters.Cast<Parameter>()
                .FirstOrDefault(p => string.Equals(p.Definition?.Name, name, StringComparison.OrdinalIgnoreCase));
            if (named is { StorageType: StorageType.Double } && named.AsDouble() > 0)
            {
                return named.AsDouble();
            }
        }

        return null;
    }

    private void TryApplyWallWidth(WallType wallType, double targetWidthFeet, bool forceSingleLayer, string elementId)
    {
        try
        {
            var structure = wallType.GetCompoundStructure();
            if (structure is null)
            {
                _warnings.Add($"Wall {elementId}: duplicated '{wallType.Name}' has no editable compound structure; thickness may differ.");
                return;
            }

            var layers = structure.GetLayers();
            if (layers.Count == 0)
            {
                var emptySingle = CompoundStructure.CreateSimpleCompoundStructure(
                    [new CompoundStructureLayer(targetWidthFeet, MaterialFunctionAssignment.Structure, ElementId.InvalidElementId)]);
                wallType.SetCompoundStructure(emptySingle);
                return;
            }

            var widestIndex = Enumerable.Range(0, layers.Count).OrderByDescending(i => layers[i].Width).First();
            if (!forceSingleLayer && layers.Count > 1)
            {
                var adjustedWidth = layers[widestIndex].Width + targetWidthFeet - wallType.Width;
                if (adjustedWidth > 0)
                {
                    structure.SetLayerWidth(widestIndex, adjustedWidth);
                    wallType.SetCompoundStructure(structure);
                    return;
                }
            }

            if (layers.Count == 1)
            {
                structure.SetLayerWidth(0, targetWidthFeet);
                wallType.SetCompoundStructure(structure);
                return;
            }

            var singleLayer = CompoundStructure.CreateSimpleCompoundStructure(
                [new CompoundStructureLayer(targetWidthFeet, MaterialFunctionAssignment.Structure, layers[widestIndex].MaterialId)]);
            wallType.SetCompoundStructure(singleLayer);
        }
        catch (Exception ex)
        {
            _warnings.Add($"Wall {elementId}: could not adjust thickness on '{wallType.Name}' ({ex.Message}); using duplicated type width.");
        }
    }
}
#endif
