using Transport.Core.Estimating;
using Transport.Core.Network;

namespace Transport.Core.Tests.Estimating;

public class RoadSpeedsTests
{
    static readonly DateTimeOffset Noon = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
    /// <summary>About 2.2 km due north, or back.</summary>
    static Route Way(string id, bool back = false)
    {
        LatLon[] shape = back ? [new(51.52, -0.1), new(51.5, -0.1)] : [new(51.5, -0.1), new(51.52, -0.1)];
        return new(id, id, Mode.Bus, "outbound", shape, [new("a", 0, 0), new("b", 1, 2224)], ShapeSource.Tfl);
    }
    static RoadSpeeds After(int buses, double mps, double metres = 500)
    {
        var roads = new RoadSpeeds();
        for (var i = 0; i < buses; i++) roads.Learn(Way("1"), Noon, 500, Noon.AddSeconds(metres / mps), 500 + metres);
        return roads;
    }

    [Fact]
    public void Nothing_known_is_14_km_an_hour() => Assert.Equal(14 / 3.6, new RoadSpeeds().Around(Way("1"), 700), 3);

    [Fact]
    public void It_learns_from_the_buses_and_other_routes_on_the_road_have_it_too()
    {
        Assert.InRange(After(20, 10).Around(Way("1"), 700), 9, 10);
        Assert.InRange(After(20, 10).Around(Way("2"), 700), 9, 10);
        Assert.InRange(After(40, 1.5, metres: 100).Around(Way("1"), 550), 1.5, 2);
    }

    [Fact]
    public void The_other_direction_and_the_rest_of_the_road_are_not_touched()
    {
        Assert.Equal(14 / 3.6, After(20, 10).Around(Way("1", back: true), 1500), 3);
        Assert.Equal(14 / 3.6, After(20, 10).Around(Way("1"), 1800), 3);
    }

    [Fact]
    public void The_latest_buses_count_most()
    {
        var roads = After(500, 10);
        for (var i = 0; i < 100; i++) roads.Learn(Way("1"), Noon, 500, Noon.AddSeconds(100), 700);
        Assert.InRange(roads.Around(Way("1"), 500), 1.9, 3.5);
    }

    [Fact]
    public void A_standing_bus_slows_the_road_and_reports_far_apart_or_backwards_say_nothing()
    {
        var roads = new RoadSpeeds();
        for (var i = 0; i < 10; i++) roads.Learn(Way("1"), Noon, 700, Noon.AddSeconds(60), 700);
        Assert.InRange(roads.Around(Way("1"), 700), 1, 1.5);
        roads = new();
        roads.Learn(Way("1"), Noon, 700, Noon.AddSeconds(101), 1700);
        roads.Learn(Way("1"), Noon, 700, Noon.AddSeconds(30), 600);
        Assert.Equal(14 / 3.6, roads.Around(Way("1"), 700), 3);
    }

    [Fact]
    public void It_goes_on_piece_by_piece_and_stops_at_the_end()
    {
        var (roads, way) = (After(50, 10), Way("1"));
        Assert.InRange(roads.After(way, 600, TimeSpan.FromSeconds(20)), 780, 800);
        Assert.Equal(way.LengthM, roads.After(way, 600, TimeSpan.FromHours(1)), 3);
        Assert.Equal(600, roads.After(way, 600, TimeSpan.Zero), 3);
    }

    [Fact]
    public void Faster_than_any_bus_goes_is_a_position_put_in_the_wrong_place_and_teaches_nothing()
    {
        Assert.Equal(14 / 3.6, After(1, 21, metres: 1500).Around(Way("1"), 700), 3);
        Assert.True(After(1, 19, metres: 1500).Around(Way("1"), 700) > 4);
    }
}
