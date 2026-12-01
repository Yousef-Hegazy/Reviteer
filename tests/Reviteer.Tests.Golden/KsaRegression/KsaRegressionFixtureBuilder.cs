using ACadSharp;
using ACadSharp.Blocks;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using ACadSharp.Types.Units;
using CSMath;

namespace Reviteer.Tests.Golden.KsaRegression;

public static class KsaRegressionFixtureBuilder
{
    public static void MaterializeAll(string rootDir)
    {
        Directory.CreateDirectory(rootDir);
        BuildBilingualArchitecture(Path.Combine(rootDir, "01-bilingual-architecture.dxf"));
        BuildMultiStoreyPlans(Path.Combine(rootDir, "02-multi-storey-plans.dxf"));
        BuildXrefSuite(Path.Combine(rootDir, "03-xrefs"));
        BuildSurveyOffsets(Path.Combine(rootDir, "04-survey-offsets.dxf"));
        BuildMixedDetails(Path.Combine(rootDir, "05-mixed-details.dxf"));
        BuildMissingFamilies(Path.Combine(rootDir, "06-missing-families.dxf"));
    }

    private static void BuildBilingualArchitecture(string path)
    {
        WriteDxf(path, UnitsType.Millimeters, doc =>
        {
            AddWallPair(doc, "A-WALL", 0, 0, 12000, 0, 200);
            AddWallPair(doc, "A-WALL", 0, 9800, 12000, 9800, 200);
            AddWallPair(doc, "A-WALL", 0, 0, 0, 10000, 200);
            AddWallPair(doc, "A-WALL", 11800, 0, 11800, 10000, 200);
            AddWallPair(doc, "A-WALL", 6000, 200, 6000, 9800, 150);

            AddRectBlock(doc, "COL_300", 300, 300);
            AddInsert(doc, "A-COLS", "COL_300", 150, 150);
            AddInsert(doc, "A-COLS", "COL_300", 11850, 150);
            AddInsert(doc, "A-COLS", "COL_300", 150, 9850);
            AddInsert(doc, "A-COLS", "COL_300", 11850, 9850);

            AddRectBlock(doc, "DOOR_900", 900, 200);
            AddInsert(doc, "A-DOOR", "DOOR_900", 3000, 100);
            AddInsert(doc, "A-DOOR", "DOOR_900", 6075, 4500, Math.PI / 2.0);

            AddRectBlock(doc, "WIN_1200", 1200, 200);
            AddInsert(doc, "A-WIND", "WIN_1200", 2500, 9900);
            AddInsert(doc, "A-WIND", "WIN_1200", 8500, 9900);

            AddText(doc, "A-TEXT-AR", "مجلس رجال", 3000, 5000);
            AddText(doc, "A-TEXT-EN", "LIVING HALL", 9000, 5000);
            AddMText(doc, "G-ANNO-NOTE", "NOTE: SBC 602 THERMAL INSULATION", 3000, 2000);
            AddMText(doc, "G-ANNO-NOTE", "ملاحظة: عزل حراري حسب كود البناء السعودي", 9000, 2000);
        });
    }

    private static void BuildMultiStoreyPlans(string path)
    {
        WriteDxf(path, UnitsType.Millimeters, doc =>
        {
            // Region 1: Ground Floor (X: 0..10000)
            AddBoxWalls(doc, "A-WALL", 0, 0, 10000, 8000, 200);
            AddWallPair(doc, "A-WALL", 5000, 200, 5000, 7800, 150);
            AddText(doc, "A-TEXT-LVL", "LEVEL 00 GROUND +0.00", 5000, 4000);

            // Region 2: First Floor (X: 25000..35000)
            AddBoxWalls(doc, "A-WALL", 25000, 0, 10000, 8000, 200);
            AddWallPair(doc, "A-WALL", 29000, 200, 29000, 7800, 150);
            AddWallPair(doc, "A-WALL", 25200, 4000, 34800, 4000, 150);
            AddText(doc, "A-TEXT-LVL", "LEVEL 01 FIRST +3.60", 30000, 4000);

            // Region 3: Roof (X: 50000..60000)
            AddBoxWalls(doc, "A-WALL", 50000, 0, 10000, 8000, 200);
            AddText(doc, "A-TEXT-LVL", "LEVEL 02 ROOF +7.20", 55000, 4000);
        });
    }

    private static void BuildXrefSuite(string xrefRoot)
    {
        var refsDir = Path.Combine(xrefRoot, "refs");
        Directory.CreateDirectory(refsDir);

        WriteDxf(Path.Combine(refsDir, "grid.dxf"), UnitsType.Millimeters, doc =>
        {
            doc.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(8000, 0, 0)) { Layer = EnsureLayer(doc, "S-GRID") });
            AddText(doc, "S-GRID", "GRID A-1", 4000, 200);
        });

        WriteDxf(Path.Combine(refsDir, "core.dxf"), UnitsType.Meters, doc =>
        {
            AddRectBlock(doc, "COL_TYP", 0.6, 0.6);
            AddInsert(doc, "S-COL", "COL_TYP", 2.0, 2.0);
            AddWallPair(doc, "A-WALL", 0, 0, 4.0, 0, 0.2);

            var gridBlock = new BlockRecord("xref_grid");
            gridBlock.BlockEntity.XRefPath = "grid.dxf";
            doc.BlockRecords.Add(gridBlock);
            doc.Entities.Add(new Insert(gridBlock) { Layer = EnsureLayer(doc, "0") });
        });

        WriteDxf(Path.Combine(refsDir, "cycle-a.dxf"), UnitsType.Millimeters, doc =>
        {
            var b = new BlockRecord("xref_cycle_b");
            b.BlockEntity.XRefPath = "cycle-b.dxf";
            doc.BlockRecords.Add(b);
            doc.Entities.Add(new Insert(b) { Layer = EnsureLayer(doc, "0") });
        });

        WriteDxf(Path.Combine(refsDir, "cycle-b.dxf"), UnitsType.Millimeters, doc =>
        {
            var a = new BlockRecord("xref_cycle_a");
            a.BlockEntity.XRefPath = "cycle-a.dxf";
            doc.BlockRecords.Add(a);
            doc.Entities.Add(new Insert(a) { Layer = EnsureLayer(doc, "0") });
        });

        WriteDxf(Path.Combine(xrefRoot, "host.dxf"), UnitsType.Millimeters, doc =>
        {
            AddBoxWalls(doc, "A-WALL", 0, 0, 10000, 8000, 200);
            AddRectBlock(doc, "COL_TYP", 300, 300);
            AddInsert(doc, "S-COL", "COL_TYP", 1000, 1000);

            AddXrefInsert(doc, "xref_core", Path.Combine("refs", "core.dxf"), 2000, 2000);
            AddXrefInsert(doc, "xref_missing", Path.Combine("refs", "missing-site.dxf"), 0, 0);
            AddXrefInsert(doc, "xref_cycle", Path.Combine("refs", "cycle-a.dxf"), 0, 0);
        });
    }

    private static void BuildSurveyOffsets(string path)
    {
        WriteDxf(path, UnitsType.Meters, doc =>
        {
            const double ox = 467500.0;
            const double oy = 2732100.0;
            const double oz = 620.0;
            const double angle = 15.0 * Math.PI / 180.0;
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);

            XYZ Rot(double lx, double ly) => new(ox + lx * cos - ly * sin, oy + lx * sin + ly * cos, oz);

            void RotWall(double x1, double y1, double x2, double y2, double nx, double ny)
            {
                doc.Entities.Add(new Line(Rot(x1, y1), Rot(x2, y2)) { Layer = EnsureLayer(doc, "A-WALL") });
                doc.Entities.Add(new Line(Rot(x1 + nx, y1 + ny), Rot(x2 + nx, y2 + ny)) { Layer = EnsureLayer(doc, "A-WALL") });
            }

            RotWall(0, 0, 10, 0, 0, 0.2);
            RotWall(0, 7.8, 10, 7.8, 0, 0.2);
            RotWall(0, 0, 0, 8, 0.2, 0);
            RotWall(9.8, 0, 9.8, 8, 0.2, 0);

            AddText(doc, "V-CTRL-PTS", "CP-1", ox, oy, oz);
            var cp2 = Rot(10, 8);
            AddText(doc, "V-CTRL-PTS", "CP-2", cp2.X, cp2.Y, cp2.Z);
        });
    }

    private static void BuildMixedDetails(string path)
    {
        WriteDxf(path, UnitsType.Millimeters, doc =>
        {
            AddBoxWalls(doc, "A-WALL", 0, 0, 10000, 8000, 200);
            AddRectBlock(doc, "COL_300", 300, 300);
            AddInsert(doc, "A-COLS", "COL_300", 150, 150);
            AddInsert(doc, "A-COLS", "COL_300", 9850, 150);

            AddRectBlock(doc, "DOOR_900", 900, 200);
            AddInsert(doc, "A-DOOR", "DOOR_900", 4000, 100);

            // Non-building detail, hatch, dimension, and legend layers
            doc.Entities.Add(new Line(new XYZ(1000, 1000, 0), new XYZ(3000, 3000, 0)) { Layer = EnsureLayer(doc, "A-DETL-SEC") });
            doc.Entities.Add(new Line(new XYZ(1000, 3000, 0), new XYZ(3000, 1000, 0)) { Layer = EnsureLayer(doc, "A-HATCH") });
            doc.Entities.Add(new Line(new XYZ(0, -800, 0), new XYZ(10000, -800, 0)) { Layer = EnsureLayer(doc, "A-DIMS") });
            AddText(doc, "A-DIMS", "10,000", 5000, -600);
            AddText(doc, "G-LEGEND", "LEGEND / مفتاح الرموز", 12000, 500);
            doc.Entities.Add(new Arc(new XYZ(5000, 4000, 0), 800, 0, Math.PI / 2.0) { Layer = EnsureLayer(doc, "A-DETL-ARC") });
        });
    }

    private static void BuildMissingFamilies(string path)
    {
        WriteDxf(path, UnitsType.Millimeters, doc =>
        {
            AddBoxWalls(doc, "A-WALL", 0, 0, 10000, 8000, 200);

            AddRectBlock(doc, "DOOR_CUSTOM_ARCHWAY_999", 900, 200);
            AddInsert(doc, "A-DOOR", "DOOR_CUSTOM_ARCHWAY_999", 3000, 100);

            AddRectBlock(doc, "WIN_CURTAIN_LOUVER_MISSING", 1200, 200);
            AddInsert(doc, "A-WIND", "WIN_CURTAIN_LOUVER_MISSING", 5000, 7900);

            AddRectBlock(doc, "DOOR_ORPHAN_800", 800, 200);
            AddInsert(doc, "A-DOOR", "DOOR_ORPHAN_800", 5000, 4000);
        });
    }

    private static void WriteDxf(string path, UnitsType units, Action<CadDocument> build)
    {
        var doc = new CadDocument();
        doc.Header.InsUnits = units;
        build(doc);
        using var writer = new DxfWriter(path, doc, false);
        writer.Write();
    }

    private static Layer EnsureLayer(CadDocument doc, string name)
    {
        if (doc.Layers.TryGetValue(name, out var existing))
            return existing;
        var layer = new Layer(name);
        doc.Layers.Add(layer);
        return layer;
    }

    private static void AddBoxWalls(CadDocument doc, string layer, double x, double y, double w, double h, double t)
    {
        AddWallPair(doc, layer, x, y, x + w, y, t);
        AddWallPair(doc, layer, x, y + h - t, x + w, y + h - t, t);
        AddWallPair(doc, layer, x, y, x, y + h, t);
        AddWallPair(doc, layer, x + w - t, y, x + w - t, y + h, t);
    }

    private static void AddWallPair(CadDocument doc, string layer, double x1, double y1, double x2, double y2, double thickness)
    {
        var l = EnsureLayer(doc, layer);
        var isHorizontal = Math.Abs(y2 - y1) < Math.Abs(x2 - x1);
        var dx = isHorizontal ? 0 : thickness;
        var dy = isHorizontal ? thickness : 0;
        doc.Entities.Add(new Line(new XYZ(x1, y1, 0), new XYZ(x2, y2, 0)) { Layer = l });
        doc.Entities.Add(new Line(new XYZ(x1 + dx, y1 + dy, 0), new XYZ(x2 + dx, y2 + dy, 0)) { Layer = l });
    }

    private static void AddRectBlock(CadDocument doc, string name, double w, double h)
    {
        var block = new BlockRecord(name);
        var layer = EnsureLayer(doc, "0");
        block.Entities.Add(new Line(new XYZ(-w / 2, -h / 2, 0), new XYZ(w / 2, -h / 2, 0)) { Layer = layer });
        block.Entities.Add(new Line(new XYZ(w / 2, -h / 2, 0), new XYZ(w / 2, h / 2, 0)) { Layer = layer });
        block.Entities.Add(new Line(new XYZ(w / 2, h / 2, 0), new XYZ(-w / 2, h / 2, 0)) { Layer = layer });
        block.Entities.Add(new Line(new XYZ(-w / 2, h / 2, 0), new XYZ(-w / 2, -h / 2, 0)) { Layer = layer });
        doc.BlockRecords.Add(block);
    }

    private static void AddInsert(CadDocument doc, string layer, string blockName, double x, double y, double rotation = 0)
    {
        doc.Entities.Add(new Insert(doc.BlockRecords[blockName])
        {
            InsertPoint = new XYZ(x, y, 0),
            Rotation = rotation,
            Layer = EnsureLayer(doc, layer)
        });
    }

    private static void AddXrefInsert(CadDocument doc, string name, string xrefPath, double x, double y)
    {
        var block = new BlockRecord(name);
        block.BlockEntity.XRefPath = xrefPath;
        doc.BlockRecords.Add(block);
        doc.Entities.Add(new Insert(block) { InsertPoint = new XYZ(x, y, 0), Layer = EnsureLayer(doc, "0") });
    }

    private static void AddText(CadDocument doc, string layer, string value, double x, double y, double z = 0)
    {
        doc.Entities.Add(new TextEntity
        {
            Value = value,
            InsertPoint = new XYZ(x, y, z),
            Height = 200,
            Layer = EnsureLayer(doc, layer)
        });
    }

    private static void AddMText(CadDocument doc, string layer, string value, double x, double y)
    {
        doc.Entities.Add(new MText
        {
            Value = value,
            InsertPoint = new XYZ(x, y, 0),
            Height = 200,
            Layer = EnsureLayer(doc, layer)
        });
    }
}
