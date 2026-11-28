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
}
