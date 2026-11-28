using System.Text.Json;
using Reviteer.Contracts;
using Xunit;

namespace Reviteer.Tests.Golden;

public sealed class ContractGoldenTests
{
    [Fact]
    public void SourceGeneratedJson_SerializesEnvelopeOmittingNulls()
    {
        var envelope = new IpcResponseEnvelope("req-1", true, "{\"status\":\"ok\"}");
        var json = JsonSerializer.Serialize(envelope, ReviteerJsonContext.Default.IpcResponseEnvelope);

        Assert.Equal("{\"id\":\"req-1\",\"ok\":true,\"payloadJson\":\"{\\u0022status\\u0022:\\u0022ok\\u0022}\"}", json);
        Assert.DoesNotContain("\"error\"", json, StringComparison.Ordinal);
    }
}
