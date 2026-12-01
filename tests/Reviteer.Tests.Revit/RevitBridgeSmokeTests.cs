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
}
