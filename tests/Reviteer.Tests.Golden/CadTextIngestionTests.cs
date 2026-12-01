using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CSMath;
using Reviteer.Ingestion.Features.AcadSharpImport;
using Xunit;

namespace Reviteer.Tests.Golden;

public sealed class CadTextIngestionTests
{
    [Fact]
    public async Task PreservesBilingualTextMtextFormattingRotatedAttribAndUnsupportedFontDiagnostics()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.dxf");
        try
        {
            var doc = new CadDocument();
            doc.Header.InsUnits = ACadSharp.Types.Units.UnitsType.Meters;

            var ttfStyle = new TextStyle("ArabicTtf") { Filename = "arial.ttf" };
            var shxStyle = new TextStyle("LegacyShx") { Filename = "xarb.shx" };
            doc.TextStyles.Add(ttfStyle);
            doc.TextStyles.Add(shxStyle);

            var textLayer = new Layer("TEXT");
            var roomLayer = new Layer("A-ROOM");
            doc.Layers.Add(textLayer);
            doc.Layers.Add(roomLayer);

            // 1. Arabic + English TEXT with rotation, center/middle justification, and TTF font
            doc.Entities.Add(new TextEntity
            {
                Layer = textLayer,
                Value = "ﻣﺠﻠﺲ 101 / Majlis",
                InsertPoint = new XYZ(1, 2, 0),
                AlignmentPoint = new XYZ(5, 6, 0),
                HorizontalAlignment = TextHorizontalAlignment.Center,
                VerticalAlignment = TextVerticalAlignmentType.Middle,
                Rotation = Math.PI / 2,
                Height = 0.28,
                Style = ttfStyle
            });

            // 2. MTEXT with unsupported inline formatting + paragraph break + rotated
            doc.Entities.Add(new MText
            {
                Layer = textLayer,
                Value = @"{\fArial|b1|i0;\C1;Line 1\PLine 2 \S1/2;}",
                InsertPoint = new XYZ(3, 4, 0),
                AlignmentPoint = new XYZ(Math.Cos(Math.PI / 4), Math.Sin(Math.PI / 4), 0),
                Height = 0.25,
                AttachmentPoint = AttachmentPointType.MiddleCenter,
                Style = ttfStyle
            });

            // 3. Legacy SHX text preserving original glyphs and reporting unsupported font
            doc.Entities.Add(new TextEntity
            {
                Layer = textLayer,
                Value = "plhL",
                InsertPoint = new XYZ(7, 8, 0),
                Rotation = Math.PI / 2,
                Height = 0.20,
                Style = shxStyle
            });

            // 4. Rotated INSERT with rotated block ATTRIB (with its own handle, layer, placement, rotation, size)
            var block = new BlockRecord("ROOM-TAG");
            block.Entities.Add(new Line(new XYZ(-0.5, 0, 0), new XYZ(0.5, 0, 0)));
            var attDef = new AttributeDefinition
            {
                Tag = "ROOM_NAME",
                Value = "Room",
                InsertPoint = new XYZ(0, 0, 0),
                Height = 0.22
            };
            block.Entities.Add(attDef);
            doc.BlockRecords.Add(block);

            var insert = new Insert(block)
            {
                Layer = roomLayer,
                InsertPoint = new XYZ(10, 12, 0),
                Rotation = Math.PI / 6
            };
            insert.Attributes.Clear();
            insert.Attributes.Add(new AttributeEntity(attDef)
            {
                Layer = roomLayer,
                Value = "غرفة نوم",
                InsertPoint = new XYZ(10.5, 12.2, 0),
                AlignmentPoint = new XYZ(10.5, 12.2, 0),
                HorizontalAlignment = TextHorizontalAlignment.Center,
                VerticalAlignment = TextVerticalAlignmentType.Middle,
                Rotation = 3 * Math.PI / 4,
                Height = 0.24,
                Style = ttfStyle
            });
            doc.Entities.Add(insert);

            using (var writer = new DxfWriter(path, doc, false))
            {
                writer.Write();
            }

            var graph = await new AcadSharpIngestionProvider().ImportAsync(path, cancellationToken: TestContext.Current.CancellationToken);

            var arabicText = Assert.Single(graph.Entities, e => e.Type == "TEXT" && e.FontName == "arial.ttf");
            Assert.False(string.IsNullOrWhiteSpace(arabicText.Id));
            Assert.Equal("TEXT", arabicText.Layer);
            Assert.Equal("ﻣﺠﻠﺲ 101 / Majlis", arabicText.OriginalText);
            Assert.Equal("مجلس 101 / Majlis", arabicText.Text);
            Assert.Equal(5000, arabicText.Points[0].X, 4);
            Assert.Equal(6000, arabicText.Points[0].Y, 4);
            Assert.Equal(90, arabicText.RotationDeg!.Value, 4);
            Assert.Equal(280, arabicText.TextHeightMm!.Value, 4);
            Assert.Equal("Center", arabicText.HorizontalAlignment);
            Assert.Equal("Middle", arabicText.VerticalAlignment);
            Assert.Null(arabicText.TextDiagnosticCode);

            var mtext = Assert.Single(graph.Entities, e => e.Type == "MTEXT");
            Assert.Equal(@"{\fArial|b1|i0;\C1;Line 1\PLine 2 \S1/2;}", mtext.OriginalText);
            Assert.Equal("Line 1\nLine 2 1/2", mtext.Text);
            Assert.Equal(45, mtext.RotationDeg!.Value, 3);
            Assert.Equal(250, mtext.TextHeightMm!.Value, 4);
            Assert.Equal("Center", mtext.HorizontalAlignment);
            Assert.Equal("Middle", mtext.VerticalAlignment);
            Assert.Equal("UNSUPPORTED_FORMATTING", mtext.TextDiagnosticCode);

            var shxText = Assert.Single(graph.Entities, e => e.Type == "TEXT" && e.FontName == "xarb.shx");
            Assert.Equal("plhL", shxText.OriginalText);
            Assert.Equal("حمام", shxText.Text);
            Assert.Equal("UNSUPPORTED_FONT", shxText.TextDiagnosticCode);
            Assert.Contains("xarb.shx", shxText.TextDiagnosticDetail);
            Assert.Contains("decoded to Unicode Arabic", shxText.TextDiagnosticDetail);

            var ins = Assert.Single(graph.Entities, e => e.Type == "INSERT");
            var attr = Assert.Single(ins.Attributes!);
            Assert.False(string.IsNullOrWhiteSpace(attr.Id));
            Assert.Equal("ROOM_NAME", attr.Tag);
            Assert.Equal("غرفة نوم", attr.Value);
            Assert.Equal("A-ROOM", attr.Layer);
            Assert.Equal(10500, attr.Position!.X, 4);
            Assert.Equal(12200, attr.Position!.Y, 4);
            Assert.Equal(135, attr.RotationDeg!.Value, 4);
            Assert.Equal(240, attr.TextHeightMm!.Value, 4);
            Assert.Equal("Center", attr.HorizontalAlignment);
            Assert.Equal("Middle", attr.VerticalAlignment);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void DecodesLegacyXarbShxArabicGlyphsWhilePreservingOriginalTextAndMixedNumbers()
    {
        var kitchen = Reviteer.Ingestion.Features.Normalization.CadTextProcessor.Process(
            "l'f\u00b2", "TEXT", "xarb.shx", null, visualArabic: true, normalizeArabic: true);
        Assert.Equal("l'f\u00b2", kitchen.OriginalText);
        Assert.Equal("مطبخ", kitchen.NormalizedText);
        Assert.Equal("UNSUPPORTED_FONT", kitchen.DiagnosticCode);
        Assert.Contains("decoded to Unicode Arabic", kitchen.DiagnosticDetail);

        var mixedRoom = Reviteer.Ingestion.Features.Normalization.CadTextProcessor.Process(
            @"{\fXarb;yvt_m 3.50}", "MTEXT", "xarb.shx", null, visualArabic: false, normalizeArabic: true);
        Assert.Equal("غرفة 3.50", mixedRoom.NormalizedText);
        Assert.Equal("UNSUPPORTED_FONT_AND_FORMATTING", mixedRoom.DiagnosticCode);

        var living = Reviteer.Ingestion.Features.Normalization.CadTextProcessor.Process(
            " w__hg___m ", "TEXT", "xarb.shx", null, visualArabic: false, normalizeArabic: true);
        Assert.Equal("صالة", living.NormalizedText);

        var groundFloor = Reviteer.Ingestion.Features.Normalization.CadTextProcessor.Process(
            "Hg],v HBvq\u00e5", "TEXT", "xarb.shx", null, visualArabic: false, normalizeArabic: true);
        Assert.Equal("الدور الأرضي", groundFloor.NormalizedText);

        var elevations = Reviteer.Ingestion.Features.Normalization.CadTextProcessor.Process(
            "HBvj\u0153\u2013hJ", "TEXT", "xarb.shx", null, visualArabic: false, normalizeArabic: true);
        Assert.Equal("الأرتفعات", elevations.NormalizedText);

        var numericOnly = Reviteer.Ingestion.Features.Normalization.CadTextProcessor.Process(
            "101.5", "TEXT", "xarb.shx", null, visualArabic: false, normalizeArabic: true);
        Assert.Equal("101.5", numericOnly.NormalizedText);
        Assert.Equal("UNSUPPORTED_FONT", numericOnly.DiagnosticCode);
        Assert.DoesNotContain("decoded to Unicode Arabic", numericOnly.DiagnosticDetail);
    }
}
