using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.ConversionPipeline;

/// <summary>
/// Projects a validated <see cref="ConversionPreview"/> into a minimal, revision-scoped
/// <see cref="ViewportPreviewResponse"/> containing only recursively reachable block definitions
/// and display-required fields while preserving nested INSERT transforms, element IDs, and layer names.
/// </summary>
public static class ViewportPreviewBuilder
{
    public static ViewportPreviewResponse Build(long revision, ConversionPreview preview, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preview);
        cancellationToken.ThrowIfCancellationRequested();

        var raw = preview.RawCadGraph;
        var model = preview.SemanticModel;

        var cadGraph = new ViewportCadGraph
        {
            Layers = raw.Layers,
            Entities = ProjectEntities(raw.Entities, cancellationToken),
            Blocks = ProjectReachableBlocks(raw, cancellationToken)
        };

        var semanticModel = new ViewportSemanticModel
        {
            Levels = model.Levels,
            Walls = model.Walls.Select(w => new ViewportWallElement(w.Id, w.LevelId, w.Start, w.End, w.ThicknessMm, w.HeightMm)
            {
                SourceLayer = w.SourceLayer
            }).ToArray(),
            Openings = model.Openings.Select(o => new ViewportOpeningElement(o.Id, o.WallId, o.Position, o.WidthMm, o.HeightMm, o.SillHeightMm)).ToArray(),
            FloorSlabs = model.FloorSlabs.Select(s => new ViewportFloorSlab(s.Id, s.Boundary)).ToArray(),
            Rooms = model.Rooms.Select(r => new ViewportRoomElement(r.Id, r.Boundary)).ToArray(),
            Columns = model.Columns.Select(c => new ViewportColumnElement(c.Id, c.LevelId, c.Position, c.WidthMm, c.DepthMm, c.HeightMm, c.RotationDeg)
            {
                SourceLayer = c.SourceLayer
            }).ToArray()
        };

        return new ViewportPreviewResponse(revision, cadGraph, semanticModel);
    }

    private static ViewportCadEntity[] ProjectEntities(IReadOnlyList<CadEntity> entities, CancellationToken cancellationToken)
    {
        var projected = new ViewportCadEntity[entities.Count];
        for (var i = 0; i < entities.Count; i++)
        {
            if ((i & 0x3FF) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var entity = entities[i];
            projected[i] = new ViewportCadEntity(entity.Id, entity.Layer, entity.Type, entity.Points, entity.BlockName)
            {
                IsClosed = entity.IsClosed,
                VertexBulges = entity.VertexBulges,
                RadiusMm = entity.RadiusMm,
                StartAngleDeg = entity.StartAngleDeg,
                EndAngleDeg = entity.EndAngleDeg,
                RotationDeg = entity.RotationDeg,
                Scale = entity.Scale,
                XrefPath = entity.XrefPath
            };
        }

        return projected;
    }

    private static ViewportCadBlock[] ProjectReachableBlocks(RawCadGraph graph, CancellationToken cancellationToken)
    {
        if (graph.Blocks.Count == 0 || graph.Entities.Count == 0)
        {
            return [];
        }

        var blocksByName = new Dictionary<string, CadBlock>(graph.Blocks.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var block in graph.Blocks)
        {
            blocksByName.TryAdd(block.Name, block);
        }

        var reachable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<CadEntity>();
        foreach (var entity in graph.Entities)
        {
            if (entity.Type.Equals("INSERT", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(entity.BlockName))
            {
                pending.Push(entity);
            }
        }

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var insert = pending.Pop();
            var blockName = insert.BlockName!;
            if (!reachable.Add(blockName))
            {
                continue;
            }

            if (!blocksByName.TryGetValue(blockName, out var block))
            {
                continue;
            }

            foreach (var child in block.Entities)
            {
                if (child.Type.Equals("INSERT", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(child.BlockName))
                {
                    pending.Push(child);
                }
            }
        }

        if (reachable.Count == 0)
        {
            return [];
        }

        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<ViewportCadBlock>(reachable.Count);
        foreach (var block in graph.Blocks)
        {
            if (!reachable.Contains(block.Name) || !added.Add(block.Name))
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            result.Add(new ViewportCadBlock(block.Name, ProjectEntities(block.Entities, cancellationToken))
            {
                BasePoint = block.BasePoint
            });
        }

        return [.. result];
    }
}
