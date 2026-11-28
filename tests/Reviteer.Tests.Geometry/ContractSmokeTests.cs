using System.Text.Json;
using Reviteer.Contracts;
using Xunit;

namespace Reviteer.Tests.Geometry;

public sealed class ContractSmokeTests
{
    [Fact]
    public void SourceGeneratedJson_SerializesIpcResponseDeterministically()
    {
        var pong = new PongResponse("ok", "2026-11-28T00:00:00Z", "0.1.0");
        var json = JsonSerializer.Serialize(pong, ReviteerJsonContext.Default.PongResponse);

        Assert.Equal("{\"status\":\"ok\",\"serverTimestampUtc\":\"2026-11-28T00:00:00Z\",\"version\":\"0.1.0\"}", json);
    }
}
