using System.Collections.ObjectModel;
using Reviteer.Contracts;

namespace Reviteer.GeometryEngine.Features.MultiStoryStacking;

internal static class FloorElementTransformer
{
    public static AlignedFloorData ApplyTransform(
        ResolvedFloor resolved,
        IReadOnlyList<GridLine> floorGrids,
        AlignmentTransform t,
        FloorAlignmentReport report,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var input = resolved.Input;
        var levelId = resolved.Level.Id;

        var wallIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var wall in input.Walls)
        {
            if (!wallIds.Add(wall.Id))
                throw new ArgumentException($"Duplicate Wall Id '{wall.Id}' on level '{levelId}'.");
        }
        foreach (var opening in input.Openings)
        {
            if (!wallIds.Contains(opening.WallId))
                throw new ArgumentException($"Opening '{opening.Id}' references missing wall '{opening.WallId}' on level '{levelId}'.");
        }

        var cadShafts = ExtractCadPolygons(input.CadGraph, input.ShaftLayers, token);
        var cadRoofs = ExtractCadPolygons(input.CadGraph, input.RoofLayers, token);

        return new AlignedFloorData(
            resolved,
            t,
            report,
            floorGrids.Select(g => TransformGrid(g, t)).ToArray(),
            input.Walls.Select(w => w with { LevelId = levelId, Start = t.Apply(w.Start), End = t.Apply(w.End) }).ToArray(),
            input.Openings.Select(o => o with { Position = t.Apply(o.Position) }).ToArray(),
            input.FloorSlabs.Select(s => s with { LevelId = levelId, Boundary = t.ApplyRing(s.Boundary) }).ToArray(),
            input.Rooms.Select(r => r with { LevelId = levelId, Boundary = t.ApplyRing(r.Boundary) }).ToArray(),
            input.Columns.Select(c => c with
            {
                LevelId = levelId,
                Position = t.Apply(c.Position),
                RotationDeg = Round(((c.RotationDeg + t.RotationDeg) % 180 + 180) % 180)
            }).ToArray(),
            input.Beams.Select(b => b with { LevelId = levelId, Start = t.Apply(b.Start), End = t.Apply(b.End) }).ToArray(),
            input.Stairs.Select(s => s with
            {
                LevelId = levelId,
                Boundary = t.ApplyRing(s.Boundary),
                Runs = s.Runs.Select(r => r with { Start = t.Apply(r.Start), End = t.Apply(r.End) }).ToArray(),
                Landings = s.Landings.Select(l => l with { Boundary = t.ApplyRing(l.Boundary) }).ToArray()
            }).ToArray(),
            input.Ramps.Select(r => r with { LevelId = levelId, Boundary = t.ApplyRing(r.Boundary) }).ToArray(),
            input.Ceilings.Select(c => c with { LevelId = levelId, Boundary = t.ApplyRing(c.Boundary) }).ToArray(),
            input.Roofs.Select(r => r with { LevelId = levelId, Boundary = t.ApplyRing(r.Boundary) }).ToArray(),
            input.ShaftOpenings.Select(s => s with { LevelId = levelId, Boundary = t.ApplyRing(s.Boundary) }).ToArray(),
            input.ShaftFootprints.Concat(cadShafts).Select(t.ApplyRing).ToArray(),
            input.ShaftEdges.Select(t.ApplySegment).ToArray(),
            input.RoofFootprints.Concat(cadRoofs).Select(t.ApplyRing).ToArray(),
            input.RoofEdges.Select(t.ApplySegment).ToArray(),
            input.SlabEdges.Select(t.ApplySegment).ToArray(),
            input.ParapetEdges.Select(t.ApplySegment).ToArray());
    }

    public static List<GridLine> ExtractCadGrids(FloorStackInput input, CancellationToken token)
    {
        if (input.CadGraph is null || input.GridLayers.Count == 0) return [];
        var layers = new HashSet<string>(input.GridLayers, StringComparer.OrdinalIgnoreCase);
        var grids = new List<GridLine>();
        var index = 0;
        foreach (var entity in input.CadGraph.Entities)
        {
            token.ThrowIfCancellationRequested();
            if (!layers.Contains(entity.Layer) || !entity.Type.Equals("LINE", StringComparison.OrdinalIgnoreCase) || entity.Points.Count < 2)
                continue;
            var name = string.IsNullOrWhiteSpace(entity.Text) ? $"G{++index}" : entity.Text.Trim();
            grids.Add(new GridLine(entity.Id, name, new Point2(entity.Points[0].X, entity.Points[0].Y),
                new Point2(entity.Points[1].X, entity.Points[1].Y)));
        }
        return grids;
    }

    public static IReadOnlyList<GridLine> MergeFloorGrids(IReadOnlyList<GridLine> explicitGrids, List<GridLine> cadGrids)
        => explicitGrids.Count == 0 ? cadGrids : cadGrids.Count == 0 ? explicitGrids : explicitGrids.Concat(cadGrids).ToArray();

    public static GridLine TransformGrid(GridLine g, AlignmentTransform t)
        => g with { Start = t.Apply(g.Start), End = t.Apply(g.End) };

    public static ReadOnlyCollection<GridLine> MergeUnifiedGrids(IEnumerable<GridLine> allGrids)
    {
        var grouped = allGrids
            .GroupBy(g => g.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.Key, StringComparer.Ordinal);

        var result = new List<GridLine>();
        var idx = 0;
        foreach (var group in grouped)
        {
            var first = group.First();
            var dx = first.End.X - first.Start.X;
            var dy = first.End.Y - first.Start.Y;
            var len = PolygonGeometryHelper.Hypot(dx, dy);
            if (len <= 1e-6) continue;
            var ux = dx / len;
            var uy = dy / len;

            double minProj = double.PositiveInfinity;
            double maxProj = double.NegativeInfinity;
            foreach (var g in group)
            {
                foreach (var pt in new[] { g.Start, g.End })
                {
                    var proj = (pt.X - first.Start.X) * ux + (pt.Y - first.Start.Y) * uy;
                    if (proj < minProj) minProj = proj;
                    if (proj > maxProj) maxProj = proj;
                }
            }

            var start = new Point2(Round(first.Start.X + minProj * ux), Round(first.Start.Y + minProj * uy));
            var end = new Point2(Round(first.Start.X + maxProj * ux), Round(first.Start.Y + maxProj * uy));
            if (start.X > end.X || (start.X == end.X && start.Y > end.Y))
                (start, end) = (end, start);

            result.Add(new GridLine($"grid-{++idx:D6}", first.Name.Trim(), start, end));
        }

        return Array.AsReadOnly(result.ToArray());
    }

    private static List<IReadOnlyList<Point2>> ExtractCadPolygons(
        RawCadGraph? graph, IReadOnlyList<string> layerNames, CancellationToken token)
    {
        if (graph is null || layerNames.Count == 0) return [];
        var layers = new HashSet<string>(layerNames, StringComparer.OrdinalIgnoreCase);
        var polys = new List<IReadOnlyList<Point2>>();
        foreach (var entity in graph.Entities)
        {
            token.ThrowIfCancellationRequested();
            if (!layers.Contains(entity.Layer)) continue;
            if ((entity.Type.Equals("LWPOLYLINE", StringComparison.OrdinalIgnoreCase) ||
                 entity.Type.Equals("POLYLINE", StringComparison.OrdinalIgnoreCase)) &&
                entity.IsClosed == true && entity.Points.Count >= 3)
            {
                polys.Add(entity.Points.Select(p => new Point2(p.X, p.Y)).ToArray());
            }
        }
        return polys;
    }

    private static double Round(double v) => v == 0 ? 0 : Math.Round(v, 6);
}
