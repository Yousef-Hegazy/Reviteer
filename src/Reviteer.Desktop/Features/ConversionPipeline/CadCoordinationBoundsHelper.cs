using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.ConversionPipeline;

internal static class CadCoordinationBoundsHelper
{
    private const double FarOriginThresholdMm = 1_000_000.0;

    public static (Point3? Min, Point3? Max) ComputeCombinedBounds(IEnumerable<RawCadGraph> graphs)
    {
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;
        var hasAny = false;

        foreach (var g in graphs)
        {
            foreach (var pt in ResolveGraphPoints(g))
            {
                hasAny = true;
                if (pt.X < minX) minX = pt.X;
                if (pt.Y < minY) minY = pt.Y;
                if (pt.Z < minZ) minZ = pt.Z;
                if (pt.X > maxX) maxX = pt.X;
                if (pt.Y > maxY) maxY = pt.Y;
                if (pt.Z > maxZ) maxZ = pt.Z;
            }
        }

        return hasAny ? (new Point3(minX, minY, minZ), new Point3(maxX, maxY, maxZ)) : (null, null);
    }

    public static bool HasFarWorldCoordinates(RawCadGraph graph) =>
        ResolveGraphPoints(graph).Any(p =>
            Math.Abs(p.X) > FarOriginThresholdMm ||
            Math.Abs(p.Y) > FarOriginThresholdMm ||
            Math.Abs(p.Z) > FarOriginThresholdMm);

    public static bool TryShareCoordinateOverlap(RawCadGraph primary, RawCadGraph secondary)
    {
        var (pMin, pMax) = ComputeCombinedBounds([primary]);
        var (sMin, sMax) = ComputeCombinedBounds([secondary]);
        if (pMin is null || pMax is null || sMin is null || sMax is null) return false;

        const double marginMm = 5_000.0;
        return pMax.X + marginMm >= sMin.X && sMax.X + marginMm >= pMin.X &&
               pMax.Y + marginMm >= sMin.Y && sMax.Y + marginMm >= pMin.Y;
    }

    private static List<Point3> ResolveGraphPoints(RawCadGraph graph)
    {
        var blocks = graph.Blocks.ToDictionary(b => b.Name, StringComparer.OrdinalIgnoreCase);
        var pts = new List<Point3>();
        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in graph.Entities)
        {
            CollectResolvedPoints(e, blocks, active, 1, 0, 0, 1, 0, 0, 1, 0, pts);
        }
        return pts;
    }

    private static void CollectResolvedPoints(
        CadEntity entity,
        Dictionary<string, CadBlock> blocks,
        HashSet<string> active,
        double a, double b, double c, double d, double tx, double ty, double sz, double tz,
        List<Point3> output)
    {
        if (entity.Type.Equals("INSERT", StringComparison.OrdinalIgnoreCase) &&
            entity.BlockName is not null &&
            blocks.TryGetValue(entity.BlockName, out var block) &&
            entity.Points.Count > 0 &&
            active.Add(block.Name))
        {
            try
            {
                var p = entity.Points[0];
                var sx = entity.Scale?.X is > 0 or < 0 ? entity.Scale.X : 1;
                var sy = entity.Scale?.Y is > 0 or < 0 ? entity.Scale.Y : 1;
                var isz = entity.Scale?.Z is > 0 or < 0 ? entity.Scale.Z : 1;
                var rad = (entity.RotationDeg ?? 0) * Math.PI / 180.0;
                var ia = Math.Cos(rad) * sx;
                var ib = -Math.Sin(rad) * sy;
                var ic = Math.Sin(rad) * sx;
                var id = Math.Cos(rad) * sy;
                var ox = block.BasePoint?.X ?? 0;
                var oy = block.BasePoint?.Y ?? 0;
                var oz = block.BasePoint?.Z ?? 0;
                var itx = p.X - ia * ox - ib * oy;
                var ity = p.Y - ic * ox - id * oy;
                var itz = p.Z - isz * oz;
                foreach (var child in block.Entities)
                {
                    CollectResolvedPoints(
                        child, blocks, active,
                        a * ia + b * ic, a * ib + b * id,
                        c * ia + d * ic, c * ib + d * id,
                        a * itx + b * ity + tx, c * itx + d * ity + ty,
                        sz * isz, sz * itz + tz,
                        output);
                }
            }
            finally
            {
                active.Remove(block.Name);
            }
            return;
        }

        foreach (var pt in entity.Points)
        {
            output.Add(new Point3(a * pt.X + b * pt.Y + tx, c * pt.X + d * pt.Y + ty, sz * pt.Z + tz));
        }
    }
}
