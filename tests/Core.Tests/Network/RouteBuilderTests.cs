using System.Text;
using Transport.Core.Network;

namespace Transport.Core.Tests.Network;

public class RouteBuilderTests
{
    static SequenceStop Stop(string id, double lat, double lon) => new(id, id, null, lat, lon, null, null);
    static RouteSequence Sequence(string line, Mode mode, IReadOnlyList<LatLon>[] shapes, params SequenceStop[] stops) =>
        new(line, mode, "outbound", stops, [new("A to B", stops.Select(s => s.Id).ToList())], shapes);

    static OsmTracks Tracks(string points) => OsmTracks.Parse(new MemoryStream(Encoding.UTF8.GetBytes($$"""
        {"elements":[{"type":"relation","id":1,"tags":{"route":"subway","ref":"Victoria"},"members":[{"type":"way","ref":10,"role":""}]},
        {"type":"way","id":10,"nodes":[],"geometry":[{{points}}]}]}
        """)));

    [Fact]
    public void A_real_bus_route_follows_the_road()
    {
        var route = Assert.Single(RouteBuilder.Build(RouteSequenceParser.Parse(Fixture.Open("routes/73-inbound.json"), Mode.Bus)!, null));

        Assert.Equal(("73/inbound/0", ShapeSource.Tfl, 34), (route.Id, route.Source, route.Stops.Count));
        Assert.True(route.Shape.Count > 100);
        Assert.All(route.Stops.Zip(route.Stops.Skip(1)), s => Assert.True(s.First.DistanceM < s.Second.DistanceM));
        Assert.InRange(route.Stops[^1].DistanceM, 7_000, 15_000);
    }

    [Fact]
    public void Rail_follows_the_tracks_not_the_straight_line_from_TfL()
    {
        var sequence = Sequence("victoria", Mode.Tube, [[new(51.5, 0), new(51.5, 0.02)]], Stop("a", 51.5, 0), Stop("b", 51.5, 0.02));
        var route = Assert.Single(RouteBuilder.Build(sequence, Tracks("""{"lat":51.5,"lon":0},{"lat":51.505,"lon":0.01},{"lat":51.5,"lon":0.02}""")));

        Assert.Equal(ShapeSource.Osm, route.Source);
        Assert.InRange(route.At(route.LengthM / 2).Lat, 51.5049, 51.5051);
    }

    [Theory]
    [InlineData(303, ShapeSource.Osm)] // Heathrow Terminal 5, as TfL and OpenStreetMap place it
    [InlineData(450, ShapeSource.Straight)]
    public void A_station_may_be_some_way_from_its_platforms(double metres, ShapeSource expected)
    {
        var sequence = Sequence("victoria", Mode.Tube, [], Stop("a", 51.5, 0), Stop("b", 51.5 + metres / 111_195, 0.02));
        Assert.Equal(expected, Assert.Single(RouteBuilder.Build(sequence, Tracks("""{"lat":51.5,"lon":0},{"lat":51.5,"lon":0.02}"""))).Source);
    }

    [Fact]
    public void Without_tracks_it_goes_straight_and_says_so()
    {
        var route = Assert.Single(RouteBuilder.Build(Sequence("victoria", Mode.Tube, [], Stop("a", 51.5, 0), Stop("b", 51.5, 0.02), Stop("c", 51.51, 0.02)), null));

        Assert.Equal(ShapeSource.Straight, route.Source);
        Assert.Equal(3, route.Shape.Count);
        Assert.Equal(route.LengthM, route.Stops[2].DistanceM, 1);
    }

    [Fact]
    public void A_way_round_far_longer_than_straight_is_not_believed()
    {
        // The only tracks between the two go 10 km north and back.
        var route = Assert.Single(RouteBuilder.Build(Sequence("victoria", Mode.Tube, [], Stop("a", 51.5, 0), Stop("b", 51.5, 0.02)),
            Tracks("""{"lat":51.5,"lon":0},{"lat":51.59,"lon":0.01},{"lat":51.5,"lon":0.02}""")));
        Assert.Equal(ShapeSource.Straight, route.Source);
    }

    [Fact]
    public void The_shape_that_fits_is_chosen_whatever_its_place_in_the_list()
    {
        var wrong = new List<LatLon> { new(51.6, 0), new(51.6, 0.02) };
        var right = new List<LatLon> { new(51.5, 0), new(51.5, 0.02) };
        var route = Assert.Single(RouteBuilder.Build(Sequence("73", Mode.Bus, [wrong, right], Stop("a", 51.5, 0), Stop("b", 51.5, 0.02)), null));
        Assert.Equal((ShapeSource.Tfl, 51.5), (route.Source, route.Shape[0].Lat));
    }

    [Fact]
    public void A_bus_stop_off_the_drawn_road_is_joined_by_a_short_straight_piece()
    {
        // The road runs east; stop c is 300 m north of it.
        var road = Enumerable.Range(0, 41).Select(i => new LatLon(51.5 + (i % 2) * 0.0001, i * 0.001)).ToList();
        var route = Assert.Single(RouteBuilder.Build(Sequence("88", Mode.Bus, [road],
            Stop("a", 51.5, 0), Stop("b", 51.5, 0.01), Stop("c", 51.5027, 0.015), Stop("d", 51.5, 0.02), Stop("e", 51.5, 0.03), Stop("f", 51.5, 0.04)), null));

        Assert.Equal(ShapeSource.Tfl, route.Source);
        Assert.True(route.Shape.Count > 25);
        Assert.InRange(Geo.Metres(route.At(route.Stops[2].DistanceM), new(51.5027, 0.015)), 0, 1);
        Assert.InRange(Geo.Metres(route.At(route.Stops[3].DistanceM), new(51.5, 0.02)), 0, 15);
        Assert.InRange(route.LengthM - route.Stops[5].DistanceM, -1, 15);
        Assert.All(route.Stops.Zip(route.Stops.Skip(1)), s => Assert.True(s.First.DistanceM < s.Second.DistanceM));
    }

    [Fact]
    public void A_first_or_last_stop_off_the_road_is_joined_too()
    {
        var road = new List<LatLon> { new(51.5, 0.005), new(51.5, 0.04) };
        var route = Assert.Single(RouteBuilder.Build(Sequence("88", Mode.Bus, [road],
            Stop("a", 51.503, 0), Stop("b", 51.5, 0.01), Stop("c", 51.5, 0.02), Stop("d", 51.5, 0.03), Stop("e", 51.504, 0.04)), null));

        Assert.Equal(ShapeSource.Tfl, route.Source);
        Assert.Equal((new LatLon(51.503, 0), new LatLon(51.504, 0.04)), (route.Shape[0], route.Shape[^1]));
        Assert.Equal((0, route.LengthM), (route.Stops[0].DistanceM, route.Stops[4].DistanceM));
    }

    [Fact]
    public void A_road_that_misses_most_of_the_stops_is_not_used()
    {
        var road = new List<LatLon> { new(51.5, 0), new(51.5, 0.02) };
        var route = Assert.Single(RouteBuilder.Build(Sequence("88", Mode.Bus, [road],
            Stop("a", 51.5, 0), Stop("b", 51.5, 0.02), Stop("c", 51.51, 0.03), Stop("d", 51.52, 0.03), Stop("e", 51.53, 0.03)), null));
        Assert.Equal(ShapeSource.Straight, route.Source);
    }

    [Fact]
    public void A_route_with_one_stop_is_left_out() =>
        Assert.Empty(RouteBuilder.Build(Sequence("73", Mode.Bus, [], Stop("a", 51.5, 0)), null));
}
