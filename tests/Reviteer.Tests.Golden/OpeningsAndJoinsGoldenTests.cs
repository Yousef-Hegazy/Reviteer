using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.GeometryEngine.Features.OpeningsAndJoins;
using Reviteer.GeometryEngine.Features.WallCenterlines;
using Xunit;

namespace Reviteer.Tests.Golden;

public sealed class OpeningsAndJoinsGoldenTests
{
    [Fact]
    public async Task StableWallAndHostBindings()
    {
        var result = await new OpeningsAndJoinsSolver().SolveAsync([new WallCenterline(new(0, 0), new(100, 0), 200, 0), new WallCenterline(new(50, 0), new(50, 100), 200, 90)], [new OpeningInsert("door-1", OpeningKind.Door, new(25, 2))], 5, TestContext.Current.CancellationToken);
        var actual = JsonSerializer.Serialize(new { result.Walls, result.Openings });
        Assert.Equal("{\"Walls\":[{\"Id\":\"wall-000001\",\"Start\":{\"X\":0,\"Y\":0},\"End\":{\"X\":50,\"Y\":0},\"ThicknessMm\":200},{\"Id\":\"wall-000002\",\"Start\":{\"X\":50,\"Y\":0},\"End\":{\"X\":50,\"Y\":100},\"ThicknessMm\":200},{\"Id\":\"wall-000003\",\"Start\":{\"X\":50,\"Y\":0},\"End\":{\"X\":100,\"Y\":0},\"ThicknessMm\":200}],\"Openings\":[{\"Id\":\"door-1\",\"Kind\":\"Door\",\"WallId\":\"wall-000001\",\"Position\":{\"X\":25,\"Y\":0},\"OffsetMm\":25,\"WallAngleDeg\":0,\"IsAmbiguousHost\":false,\"CandidateWallIds\":null}]}", actual);
    }
}

