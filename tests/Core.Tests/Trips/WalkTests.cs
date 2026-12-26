using System.Text.Json;
using Transport.Core.Trips;

namespace Transport.Core.Tests.Trips;

public class WalkTests
{
    [Fact]
    public void The_server_walks_as_fast_as_the_phone() // web/test/verdict.test.ts reads the same cases
    {
        using var file = Fixture.Open("walks.json");
        var cases = JsonDocument.Parse(file).RootElement.EnumerateArray().ToList();
        Assert.NotEmpty(cases);
        Assert.All(cases, c => Assert.Equal(c.GetProperty("minutes").GetInt32(), Walk.Minutes(At(c.GetProperty("from")), At(c.GetProperty("to")), Enum.Parse<Mode>(c.GetProperty("mode").GetString()!))));
        static LatLon At(JsonElement e) => new(e[0].GetDouble(), e[1].GetDouble());
    }
}
