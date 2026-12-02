namespace Reviteer.Enrichment.Features.DeterministicMapping;

/// <summary>Conservative suggestions only; a suggestion never changes a firm's mapping.</summary>
public static class LayerSuggestions
{
    public static IReadOnlyList<string> SupportedRevitCategories { get; } =
        ["Walls", "Doors", "Windows", "Columns", "Floors", "Roofs", "Shafts", "Stairs", "Rooms"];

    public static bool IsSupportedCategory(string? category) =>
        category is "Walls" or "Doors" or "Windows" or "Columns" or "Floors" or "Roofs" or "Shafts" or "Stairs" or "Rooms";

    public static string Classify(string layer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(layer);
        var name = layer.ToUpperInvariant();
        static bool Has(string text, params string[] words) => words.Any(text.Contains);
        if (name is "0" or "DEFPOINTS" || Has(name, "CHAIR", "DESK", "FURN", "CPU", "EQUIP", "EMPL", "CABIN", "CASE", "PLMB", "TEXT", "ANNO", "DIM", "TRIM")) return "Ignore";
        if (Has(name, "WALL", "CORE", "FURR", "PART", "SHEL")) return "Walls";
        if (name.Contains("DOOR") && !name.Contains("3D")) return "Doors";
        if (Has(name, "WIND", "GLAZ", "SILL", "MULL")) return "Windows";
        if (Has(name, "COLM", "COL", "STRU")) return "Columns";
        if (Has(name, "ROOF", "TERRACE", "سطح")) return "Roofs";
        if (Has(name, "SHAFT", "VOID", "STAIRWELL", "منور")) return "Shafts";
        if (Has(name, "STAIR", "STRS", "درج", "سلم")) return "Stairs";
        if (Has(name, "SLAB", "FLOOR", "DECK")) return "Floors";
        if (Has(name, "ROOM", "AREA")) return "Rooms";
        return "Review";
    }
}
