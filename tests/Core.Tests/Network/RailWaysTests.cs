using Transport.Core.Network;

namespace Transport.Core.Tests.Network;

/// <summary>
/// One unit is 1 km: x to the east, y to the north. A main line from w (0,0) to e (20,0), and a loop beside it by way of l (10,-3), as at Catford.
/// </summary>
public class RailWaysTests
{
    const double UnitLat = 1000 / 111_195.0;
    static readonly double UnitLon = UnitLat / Math.Cos(51.5 * Math.PI / 180);
    static LatLon At(double x, double y) => new(51.5 + y * UnitLat, x * UnitLon);
    static List<LatLon> Line(params (double X, double Y)[] points) => points.Select(p => At(p.X, p.Y)).ToList();

    static readonly TrackGraph Tracks = new([Line((-10, 0), (0, 0), (5, 0), (15, 0), (20, 0), (30, 0)), Line((5, 0), (8, -3), (12, -3), (15, 0)), Line((0, 9), (20, 9))]);
    static readonly Dictionary<string, RailPlace> Places = new[]
    {
        Station("W", 0, 0), Station("M", 10, 0), Station("E", 20, 0), Station("L", 10, -3), Station("OFF", 10, 0.35), Station("OUTW", -10, 0), Station("OUTE", 30, 0),
        Junction("J", 15, 0.05), Junction("FAR", 10, 0.15), Junction("WRONG", 10, 9),
        Station("BAD", 10, 9),
    }.ToDictionary(p => p.Tiploc);

    static RailPlace Station(string id, double x, double y) => new(id, id, At(x, y), true, "NAPTAN");
    static RailPlace Junction(string id, double x, double y) => new(id, id, At(x, y), false, "BPLAN");
    static RailWay Find(string key) => new RailWays(Tracks, Places, p => p.Lon >= At(-5, 0).Lon && p.Lon <= At(25, 0).Lon).Find(RailWays.Read(key));

    static Route Found(string key)
    {
        var way = Find(key);
        Assert.Null(way.Why);
        return way.Route!;
    }
    static void Km(double expected, double metres) => Assert.InRange(metres / 1000, expected - 0.05, expected + 0.05);

    [Fact]
    public void The_places_passed_decide_the_line()
    {
        Km(20, Found("W* E*").LengthM);
        Km(20, Found("W* M E*").LengthM);
        Km(22.49, Found("W* L E*").LengthM);
    }

    [Fact]
    public void A_route_has_every_place_and_says_what_it_is()
    {
        var route = Found("W* M J E*");

        Assert.Equal(["W", "M", "J", "E"], route.Stops.Select(s => s.StopId));
        Assert.Equal([0, 1, 2, 3], route.Stops.Select(s => s.Sequence));
        Assert.Equal([0, 10, 15, 20], route.Stops.Select(s => Math.Round(s.DistanceM / 1000, 1)));
        Assert.Equal(("national-rail", Mode.NationalRail, "", ShapeSource.Osm), (route.LineId, route.Mode, route.Direction, route.Source));
    }

    [Theory]
    [InlineData("W* NOBODY E*", "NOBODY")]
    [InlineData("W* FAR E*", "FAR")] // 150 m from any track
    [InlineData("W* WRONG E*", "WRONG")] // on a track that goes nowhere near
    [InlineData("W* WRONG M NOBODY E*", "NOBODY WRONG")]
    public void A_place_that_cannot_be_right_is_ignored_and_named(string key, string ignored)
    {
        var way = Find(key);

        Km(20, way.Route!.LengthM);
        Assert.Equal(ignored.Split(' '), way.Ignored.Order());
        Assert.DoesNotContain(way.Route.Stops, s => way.Ignored.Contains(s.StopId));
    }

    [Fact]
    public void A_station_may_be_farther_from_the_track() => Assert.Contains(Found("W* OFF* E*").Stops, s => s.StopId == "OFF");

    [Fact]
    public void A_station_it_stops_at_is_never_dropped()
    {
        var way = Find("W* BAD* E*");

        Assert.Null(way.Route);
        Assert.Equal("no way from W to BAD", way.Why);
    }

    [Fact]
    public void An_ignored_stop_is_told_from_a_place_passed() => Assert.Equal(["NOBODY*", "NONE"], Find("W* NOBODY* NONE E*").Ignored);

    [Fact]
    public void Where_two_stops_have_no_way_between_them_no_place_is_blamed()
    {
        var way = Find("W* M J E* BAD*");

        Assert.Equal((null, "no way from E to BAD"), (way.Route, way.Why));
        Assert.Empty(way.Ignored);
    }

    [Fact]
    public void A_miss_names_only_the_places_that_could_not_be_used()
    {
        // Both ways past WRONG are tried, and neither helps the train that passes w and comes back without a stop.
        var way = Find("E* NOBODY WRONG W M E*");

        Assert.Null(way.Route);
        Assert.Equal(["NOBODY"], way.Ignored);
    }

    [Fact]
    public void Only_the_part_inside_the_area_is_used()
    {
        var route = Found("OUTW* W M* E OUTE*");

        Assert.Equal(["W", "M", "E"], route.Stops.Select(s => s.StopId));
        Km(20, route.LengthM);
    }

    [Theory]
    [InlineData("OUTW* W* OUTW*")]
    [InlineData("OUTW* OUTE*")]
    [InlineData("NOBODY* NONE*")]
    [InlineData("")]
    public void Fewer_than_two_places_inside_give_a_reason(string key) => Assert.Equal((null, "fewer than two places inside the area"), (Find(key).Route, Find(key).Why));

    [Fact]
    public void A_train_turns_round_where_it_stops_and_not_where_it_passes()
    {
        Km(20, Found("W* M* W*").LengthM);
        Assert.Null(Find("W* M* E* M W*").Why);
        Assert.NotNull(Find("E* W E*").Why);
    }

    [Fact]
    public void One_station_twice_is_two_places_in_order()
    {
        var route = Found("W* M* W*");

        Assert.Equal(["W", "M", "W"], route.Stops.Select(s => s.StopId));
        Assert.Equal([0, 10, 20], route.Stops.Select(s => Math.Round(s.DistanceM / 1000, 1)));
    }

    [Fact]
    public void The_id_depends_on_the_places_and_on_where_it_stops()
    {
        Assert.Matches("^rail/[0-9a-f]{16}$", Found("W* M E*").Id);
        Assert.Equal(Found("W* M E*").Id, Found("W* M E*").Id);
        Assert.Equal(3, new[] { "W* M E*", "W* M* E*", "W* E*" }.Select(k => Found(k).Id).Distinct().Count());
    }

    [Fact]
    public void A_key_reads_back_as_it_was()
    {
        Assert.Equal([new("W", true), new("M", false)], RailWays.Read("W* M"));
        Assert.Equal("W* M", RailWays.KeyOf([new("W", true), new("M", false)]));
    }
}
