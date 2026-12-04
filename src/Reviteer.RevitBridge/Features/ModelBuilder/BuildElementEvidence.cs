using Reviteer.Contracts;

namespace Reviteer.RevitBridge.Features.ModelBuilder;

internal static class BuildElementEvidence
{
    public static IReadOnlyList<RevitBuildElementEvidence> Capture(
        IReadOnlyList<PlannedModelPass> plan, IDictionary<string, long> ids, IModelBuildDocument document)
    {
        var rows = new List<RevitBuildElementEvidence>();
        foreach (var pass in plan)
        {
            foreach (var element in pass.Elements)
            {
                var (id, level, sources, layer, selected) = Describe(element);
                var created = ids.TryGetValue(id, out var revitId);
                var (family, type) = created ? document.ReadFamilyAndType(revitId) : (null, null);
                rows.Add(new(id, pass.Pass.ToString(), level, sources, layer, selected, created ? revitId : null, family, type));
            }
        }
        return rows;
    }

    private static (string Id, string? Level, IReadOnlyList<string> Sources, string? Layer, string? Selected) Describe(object element) =>
        element switch
        {
            BuildingLevel x => (x.Id, null, [], null, null),
            GridLine x => (x.Id, null, [], null, null),
            WallElement x => (x.Id, x.LevelId, Sources(x.SourceEntityId), x.SourceLayer, x.TypeName),
            ColumnElement x => (x.Id, x.LevelId, [], x.SourceLayer, x.FamilyName),
            FloorSlab x => (x.Id, x.LevelId, [], null, x.FamilyName),
            RoofElement x => (x.Id, x.LevelId, [], null, x.FamilyName),
            ShaftOpeningElement x => (x.Id, x.LevelId, [], null, null),
            StairElement x => (x.Id, x.LevelId, x.SourceEntityIds, x.SourceLayer, x.FamilyName),
            OpeningElement x => (x.Id, x.LevelId, x.SourceEntityIds ?? Sources(x.SourceEntityId), null, x.FamilyName),
            RoomElement x => (x.Id, x.LevelId, Sources(x.SourceTextId), null, null),
            TextNoteElement x => (x.Id, x.LevelId, Sources(x.SourceEntityId), x.SourceLayer, null),
            _ => throw new InvalidOperationException("Missing report mapping for a planned model element.")
        };

    private static IReadOnlyList<string> Sources(string? source) => source is null ? [] : [source];
}
