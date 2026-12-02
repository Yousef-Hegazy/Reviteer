#if REVIT_API_AVAILABLE
using Autodesk.Revit.DB;
using Reviteer.Contracts;

namespace Reviteer.RevitBridge.Features.ModelBuilder;

/// <summary>
/// Revit API adapter over <see cref="ElementTypeResolver"/> that caches per-pass type/symbol catalogs,
/// duplicates missing Basic wall types safely with clamped widths, and activates each unique
/// <see cref="FamilySymbol"/> once per pass with at most one <c>Document.Regenerate()</c>.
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
    private Dictionary<long, RoofType>? _roofTypesById;
    private List<FloorTypeSnapshot>? _roofTypeSnapshots;

    private readonly Dictionary<RevitElementCategoryKind, Dictionary<long, FamilySymbol>> _symbolsByCategory = [];
    private readonly Dictionary<RevitElementCategoryKind, List<FamilySymbolSnapshot>> _symbolSnapshotsByCategory = [];
    private readonly Dictionary<string, (FamilySymbol? Symbol, string? Warning)> _preResolvedPassSymbols = new(StringComparer.Ordinal);
    private List<TextNoteType>? _textNoteTypes;

    public void ResetPassCaches()
    {
        _wallTypesById = null;
        _wallTypeSnapshots = null;
        _usedWallTypeNames = null;
        _floorTypesById = null;
        _floorTypeSnapshots = null;
        _roofTypesById = null;
        _roofTypeSnapshots = null;
        _textNoteTypes = null;
        _symbolsByCategory.Clear();
        _symbolSnapshotsByCategory.Clear();
        _preResolvedPassSymbols.Clear();
    }

    public IReadOnlyList<string> PreflightRequiredCategories(SemanticBuildingModel model)
    {
        var preflightWarnings = new List<string>();
        if (model.Walls.Count > 0)
        {
            EnsureWallTypeCache();
            if (_wallTypeSnapshots!.Count == 0)
                preflightWarnings.Add($"[Preflight] Missing required family category 'Walls': 0 wall types loaded in template; {model.Walls.Count} planned wall(s) will be skipped.");
        }
        if (model.FloorSlabs.Count > 0)
        {
            EnsureFloorTypeCache();
            if (_floorTypeSnapshots!.Count == 0)
                preflightWarnings.Add($"[Preflight] Missing required family category 'Floors': 0 floor types loaded in template; {model.FloorSlabs.Count} planned floor(s) will be skipped.");
        }
        if (model.Roofs.Count > 0)
        {
            EnsureRoofTypeCache();
            if (_roofTypeSnapshots!.Count == 0)
                preflightWarnings.Add($"[Preflight] Missing required family category 'Roofs': 0 roof types loaded in template; {model.Roofs.Count} planned roof(s) will be skipped.");
        }
        if (model.Columns.Count > 0)
        {
            EnsureSymbolCache(RevitElementCategoryKind.Column);
            if (_symbolSnapshotsByCategory[RevitElementCategoryKind.Column].Count == 0)
                preflightWarnings.Add($"[Preflight] Missing required family category 'Columns': 0 column families loaded in template; {model.Columns.Count} planned column(s) will be skipped.");
        }
        var doorCount = model.Openings.Count(o => o.Kind == OpeningKind.Door);
        if (doorCount > 0)
        {
            EnsureSymbolCache(RevitElementCategoryKind.Door);
            var hostedDoors = _symbolsByCategory[RevitElementCategoryKind.Door].Values
                .Count(s => s.Family?.FamilyPlacementType == FamilyPlacementType.OneLevelBasedHosted);
            if (hostedDoors == 0)
                preflightWarnings.Add($"[Preflight] Missing required family category 'Doors': 0 wall-hosted door families loaded in template; {doorCount} planned door(s) will be skipped.");
        }
        var windowCount = model.Openings.Count(o => o.Kind == OpeningKind.Window);
        if (windowCount > 0)
        {
            EnsureSymbolCache(RevitElementCategoryKind.Window);
            var hostedWindows = _symbolsByCategory[RevitElementCategoryKind.Window].Values
                .Count(s => s.Family?.FamilyPlacementType == FamilyPlacementType.OneLevelBasedHosted);
            if (hostedWindows == 0)
                preflightWarnings.Add($"[Preflight] Missing required family category 'Windows': 0 wall-hosted window families loaded in template; {windowCount} planned window(s) will be skipped.");
        }
        return preflightWarnings;
    }

    public void PreActivateSymbolsForPass(ModelBuildPass pass, IEnumerable<object> elements)
    {
        _preResolvedPassSymbols.Clear();
        if (pass is not (ModelBuildPass.Columns or ModelBuildPass.Openings))
        {
            return;
        }

        var activatedAny = false;

        foreach (var item in elements)
        {
            var (elementId, categoryKind, familyName, widthMm, secondaryMm) = item switch
            {
                ColumnElement col => (col.Id, RevitElementCategoryKind.Column, col.FamilyName, col.WidthMm, col.DepthMm),
                OpeningElement op => (
                    op.Id,
                    op.Kind == OpeningKind.Door ? RevitElementCategoryKind.Door : RevitElementCategoryKind.Window,
                    op.FamilyName,
                    op.WidthMm,
                    op.HeightMm),
                _ => default
            };

            if (string.IsNullOrEmpty(elementId))
            {
                continue;
            }

            EnsureSymbolCache(categoryKind);
            var snapshots = _symbolSnapshotsByCategory[categoryKind];
            var resolution = ElementTypeResolver.ResolveFamilySymbol(
                categoryKind,
                familyName,
                widthMm,
                secondaryMm,
                snapshots,
                elementId);

            if (resolution.Kind == TypeResolutionKind.SkippedNoCategory || resolution.MatchedSymbol is null)
            {
                _preResolvedPassSymbols[elementId] = (null, resolution.Warning);
                continue;
            }

            var symbol = _symbolsByCategory[categoryKind][resolution.MatchedSymbol.ElementId];
            if (!symbol.IsActive && _activatedSymbolIds.Add(symbol.Id.Value))
            {
                symbol.Activate();
                activatedAny = true;
            }

            _preResolvedPassSymbols[elementId] = (symbol, resolution.Warning);
        }

        if (activatedAny)
        {
            _doc.Regenerate();
        }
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
            if (!_wallTypesById!.TryGetValue(sourceSnapshot.ElementId, out var sourceType) || !sourceType.IsValidObject)
            {
                ResetWallTypeCache();
                EnsureWallTypeCache();
                if (!_wallTypesById!.TryGetValue(sourceSnapshot.ElementId, out sourceType) || !sourceType.IsValidObject)
                {
                    return null;
                }
            }

            var safeDuplicatedName = ElementNameResolver.SanitizeRevitName(duplicatedName, "WallType");
            var duplicated = (WallType)sourceType.Duplicate(safeDuplicatedName);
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

        if (resolution.MatchedType is { } matched)
        {
            if (!_wallTypesById!.TryGetValue(matched.ElementId, out var found) || !found.IsValidObject)
            {
                ResetWallTypeCache();
                EnsureWallTypeCache();
                _wallTypesById!.TryGetValue(matched.ElementId, out found);
            }

            return found;
        }

        return null;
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

    public RoofType? ResolveRoofType(RoofElement roof)
    {
        EnsureRoofTypeCache();

        var resolution = ElementTypeResolver.ResolveRoofType(
            roof.FamilyName,
            roof.ThicknessMm,
            _roofTypeSnapshots!,
            roof.Id);

        if (resolution.Warning is not null)
        {
            _warnings.Add(resolution.Warning);
        }

        if (resolution.Kind == TypeResolutionKind.SkippedNoCategory || resolution.MatchedType is null)
        {
            return null;
        }

        return _roofTypesById![resolution.MatchedType.ElementId];
    }

    public FamilySymbol? ResolvePreActivatedSymbol(
        RevitElementCategoryKind categoryKind,
        string? requestedFamilyName,
        double widthMm,
        double secondaryMm,
        string elementId)
    {
        if (_preResolvedPassSymbols.TryGetValue(elementId, out var cached))
        {
            if (cached.Warning is not null)
            {
                _warnings.Add(cached.Warning);
            }

            return cached.Symbol;
        }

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

        return _symbolsByCategory[categoryKind][resolution.MatchedSymbol.ElementId];
    }

    private void ResetWallTypeCache()
    {
        _wallTypesById = null;
        _wallTypeSnapshots = null;
        _usedWallTypeNames = null;
    }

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

    private void EnsureRoofTypeCache()
    {
        if (_roofTypesById is not null)
        {
            return;
        }

        var roofTypes = new FilteredElementCollector(_doc)
            .OfClass(typeof(RoofType))
            .Cast<RoofType>()
            .OrderBy(t => t.FamilyName, StringComparer.Ordinal)
            .ThenBy(t => t.Name, StringComparer.Ordinal)
            .ToArray();

        _roofTypesById = roofTypes.ToDictionary(t => t.Id.Value);
        _roofTypeSnapshots = roofTypes
            .Select(t => new FloorTypeSnapshot(t.Id.Value, t.FamilyName, t.Name, GetCompoundThicknessFeet(t)))
            .ToList();
    }

    private static double? GetCompoundThicknessFeet(HostObjAttributes hostType)
    {
        try
        {
            var structure = hostType.GetCompoundStructure();
            if (structure is null) return null;
            var width = structure.GetWidth();
            return width > 0 ? width : null;
        }
        catch
        {
            return null;
        }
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

                var isHosted = categoryKind is not (RevitElementCategoryKind.Door or RevitElementCategoryKind.Window)
                               || symbol.Family?.FamilyPlacementType == FamilyPlacementType.OneLevelBasedHosted;
                var (widthFeet, secondaryFeet) = ExtractSymbolDimensions(categoryKind, symbol);
                snapshots.Add(new FamilySymbolSnapshot(
                    symbol.Id.Value,
                    symbol.FamilyName,
                    symbol.Name,
                    widthFeet,
                    secondaryFeet,
                    isPrimary,
                    isHosted));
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
        if (wallType.Kind != WallKind.Basic)
        {
            _warnings.Add($"Wall {elementId}: type '{wallType.Name}' is {wallType.Kind}; CompoundStructure width edit skipped.");
            return;
        }

        var clampedWidthFeet = double.IsFinite(targetWidthFeet)
            ? Math.Max(targetWidthFeet, ElementTypeResolver.MinWallWidthFeet)
            : ElementTypeResolver.MillimetresToFeet(200.0);

        if (double.IsFinite(targetWidthFeet) && targetWidthFeet < ElementTypeResolver.MinWallWidthFeet)
        {
            _warnings.Add($"Wall {elementId}: thickness clamped to minimum {ElementTypeResolver.MinWallWidthMm:0} mm ({ElementTypeResolver.MinWallWidthFeet:F3} ft).");
        }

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
                    [new CompoundStructureLayer(clampedWidthFeet, MaterialFunctionAssignment.Structure, ElementId.InvalidElementId)]);
                wallType.SetCompoundStructure(emptySingle);
                return;
            }

            var widestIndex = Enumerable.Range(0, layers.Count).OrderByDescending(i => layers[i].Width).First();
            if (!forceSingleLayer && layers.Count > 1)
            {
                var adjustedWidth = layers[widestIndex].Width + clampedWidthFeet - wallType.Width;
                if (adjustedWidth >= ElementTypeResolver.MinWallWidthFeet)
                {
                    structure.SetLayerWidth(widestIndex, adjustedWidth);
                    wallType.SetCompoundStructure(structure);
                    return;
                }
            }

            if (layers.Count == 1)
            {
                structure.SetLayerWidth(0, clampedWidthFeet);
                wallType.SetCompoundStructure(structure);
                return;
            }

            var singleLayer = CompoundStructure.CreateSimpleCompoundStructure(
                [new CompoundStructureLayer(clampedWidthFeet, MaterialFunctionAssignment.Structure, layers[widestIndex].MaterialId)]);
            wallType.SetCompoundStructure(singleLayer);
        }
        catch (Exception ex)
        {
            _warnings.Add($"Wall {elementId}: could not adjust thickness on '{wallType.Name}' ({ex.Message}); using duplicated type width.");
        }
    }

    public TextNoteType? ResolveTextNoteType(double modelHeightMm, int viewScale)
    {
        _textNoteTypes ??= new FilteredElementCollector(_doc)
            .OfClass(typeof(TextNoteType))
            .Cast<TextNoteType>()
            .OrderBy(t => t.Id.Value)
            .ToList();

        if (_textNoteTypes.Count == 0)
        {
            _warnings.Add("[TextNotes] No TextNoteType found in Revit template.");
            return null;
        }

        var safeScale = Math.Max(1, viewScale);
        var rawPaperMm = modelHeightMm > 0 && double.IsFinite(modelHeightMm) ? modelHeightMm / safeScale : 2.5;
        var targetPaperMm = Math.Clamp(rawPaperMm, 1.0, 50.0);
        var targetFeet = UnitUtils.ConvertToInternalUnits(targetPaperMm, UnitTypeId.Millimeters);

        var existing = _textNoteTypes
            .Select(t => (Type: t, SizeFeet: t.get_Parameter(BuiltInParameter.TEXT_SIZE)?.AsDouble() ?? 0))
            .FirstOrDefault(x => x.SizeFeet > 0 && Math.Abs(UnitUtils.ConvertFromInternalUnits(x.SizeFeet, UnitTypeId.Millimeters) - targetPaperMm) <= 0.15);
        if (existing.Type is not null)
        {
            return existing.Type;
        }

        var baseType = _textNoteTypes[0];
        var usedNames = _textNoteTypes.Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var desiredName = ElementNameResolver.ResolveUniqueName($"Reviteer {targetPaperMm:0.##}mm", usedNames, "ReviteerText");
        try
        {
            if (baseType.Duplicate(desiredName) is TextNoteType duplicated)
            {
                RevitParameterHelper.TrySetDouble(duplicated, BuiltInParameter.TEXT_SIZE, targetFeet, $"TextNoteType {desiredName}", _warnings, "Text Size");
                _textNoteTypes.Add(duplicated);
                return duplicated;
            }
        }
        catch (Exception ex)
        {
            _warnings.Add($"[TextNotes] Could not duplicate TextNoteType '{desiredName}': {ex.Message}; using '{baseType.Name}'.");
        }

        return baseType;
    }
}
#endif
