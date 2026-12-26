using System.Text;
using Transport.Core.Network;

namespace Transport.Core.Tests.Network;

public class RouteSequenceParserTests
{
    [Fact]
    public void Reads_a_real_bus_route()
    {
        var sequence = RouteSequenceParser.Parse(Fixture.Open("routes/73-inbound.json"), Mode.Bus)!;

        Assert.Equal(("73", "inbound"), (sequence.LineId, sequence.Direction));
        var route = Assert.Single(sequence.Routes);
        Assert.Equal(34, route.StopIds.Count);
        Assert.Equal("490012837K", route.StopIds[0]);
        Assert.Equal("Stoke Newington Common to Oxford Circus Station / Great Titchfiel", route.Name);
        var stop = sequence.Stops.Single(s => s.Id == "490012837K");
        Assert.Equal(("Stoke Newington Common", "K", 51.56086, -0.07032), (stop.Name, stop.Letter, stop.Lat, stop.Lon));
        Assert.Equal(new LatLon(51.56089, -0.070403), Assert.Single(sequence.Shapes)[0]); // TfL sends longitude first
    }

    [Fact]
    public void Reads_every_branch_of_a_line()
    {
        var sequence = RouteSequenceParser.Parse(Fixture.Open("routes/tram-outbound.json"), Mode.Tram)!;

        Assert.Equal([27, 23, 12], sequence.Routes.Select(r => r.StopIds.Count));
        Assert.Equal(3, sequence.Shapes.Count);
    }

    [Fact]
    public void A_direction_with_no_route_is_null() =>
        Assert.Null(RouteSequenceParser.Parse(new MemoryStream(Encoding.UTF8.GetBytes(
            """{"lineId":"1","direction":"inbound","lineStrings":[],"stopPointSequences":[],"orderedLineRoutes":[]}""")), Mode.Bus));
}
