using System.Text.Json;
using Reviteer.Contracts;
using Xunit;

namespace Reviteer.Tests.Revit;

public sealed class RevitBridgeSmokeTests
{
    [Fact]
    public void PingPayload_CanBeConstructed()
    {
        var payload = new PingPayload("2026-11-28T00:00:00Z");
        Assert.Equal("2026-11-28T00:00:00Z", payload.ClientTimestamp);
    }

    [Fact]
    public void OpenRevitDocumentResponse_Serializes3DInspectionFields()
    {
        var response = new OpenRevitDocumentResponse(
            Opened: true,
            ActiveViewName: "Reviteer 3D",
            Is3DView: true,
            VisibleWallCount: 270,
            VisibleElementCount: 270,
            VisibleBoundsMm: new DocumentViewBoundsMm(-1000, -2000, 35000, 42000));

        var json = JsonSerializer.Serialize(response, ReviteerJsonContext.Default.OpenRevitDocumentResponse);
        var roundTrip = JsonSerializer.Deserialize(json, ReviteerJsonContext.Default.OpenRevitDocumentResponse);

        Assert.NotNull(roundTrip);
        Assert.True(roundTrip.Opened);
        Assert.True(roundTrip.Is3DView);
        Assert.Equal("Reviteer 3D", roundTrip.ActiveViewName);
        Assert.Equal(270, roundTrip.VisibleWallCount);
        Assert.Equal(270, roundTrip.VisibleElementCount);
        Assert.Equal(new DocumentViewBoundsMm(-1000, -2000, 35000, 42000), roundTrip.VisibleBoundsMm);
    }

    [Fact]
    public void OpenRevitDocumentResponse_SerializesFloorPlansAndPerLevelTextNotes()
    {
        var response = new OpenRevitDocumentResponse(
            Opened: true,
            ActiveViewName: "Reviteer 3D",
            Is3DView: true,
            VisibleWallCount: 12,
            VisibleElementCount: 15,
            TextNoteCount: 3,
            FloorPlans:
            [
                new ReopenedFloorPlanInfo(
                    ViewName: "Ground Floor - Floor Plan",
                    LevelName: "Ground Floor",
                    ElevationMm: 450,
                    VisibleWallCount: 4,
                    VisibleElementCount: 5,
                    TextNoteCount: 1,
                    VisibleBoundsMm: new DocumentViewBoundsMm(0, 0, 6000, 4000),
                    TextNotes: [new ReopenedTextNoteInfo("GF NOTE", "Ground Floor - Floor Plan", "Ground Floor", 1500, 2000, 0)]),
                new ReopenedFloorPlanInfo(
                    ViewName: "Annex - Floor Plan",
                    LevelName: "Annex",
                    ElevationMm: 7450,
                    VisibleWallCount: 4,
                    VisibleElementCount: 5,
                    TextNoteCount: 1,
                    VisibleBoundsMm: new DocumentViewBoundsMm(0, 0, 6000, 4000),
                    TextNotes: [new ReopenedTextNoteInfo("ANNEX NOTE", "Annex - Floor Plan", "Annex", 1500, 2000, 0)])
            ]);

        var json = JsonSerializer.Serialize(response, ReviteerJsonContext.Default.OpenRevitDocumentResponse);
        var roundTrip = JsonSerializer.Deserialize(json, ReviteerJsonContext.Default.OpenRevitDocumentResponse);

        Assert.NotNull(roundTrip?.FloorPlans);
        Assert.Equal(2, roundTrip.FloorPlans.Count);
        var annex = Assert.Single(roundTrip.FloorPlans, p => p.LevelName == "Annex");
        Assert.True(annex.VisibleWallCount > 0);
        var note = Assert.Single(annex.TextNotes!);
        Assert.Equal("ANNEX NOTE", note.Text);
        Assert.Equal("Annex - Floor Plan", note.OwnerViewName);
    }
}
