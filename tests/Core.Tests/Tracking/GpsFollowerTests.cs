using Transport.Core.Estimating;
using Transport.Core.Feeds;
using Transport.Core.Network;
using Transport.Core.Tracking;
using static Transport.Core.Tests.Made;

namespace Transport.Core.Tests.Tracking;

public class GpsFollowerTests
{
    const double MetresPerDegree = 111_195;
    static readonly Route Out = Route("9/outbound/0", Mode.Bus, "a0 b1 c2 d3 e4"), Back = Route("9/inbound/0", Mode.Bus, "e0 d1 c2 b3 a4");

    readonly VehicleTracker tracker;
    readonly GpsFollower follower;
    readonly RoadSpeeds roads = new();
    readonly Estimator estimator = new(new RunTimes());

    public GpsFollowerTests() : this(Out, Back) { }
    GpsFollowerTests(params Route[] routes) => (tracker, follower) = (new(routes, new RunTimes()), new(routes, estimator, roads));

    /// <summary>A position so many metres along the line and beside it, said so many seconds after noon.</summary>
    static GpsFix Fix(double metres, double sec = 0, double aside = 0, string? plate = "BUS1", string line = "9", string? direction = "outbound") =>
        new(plate, line, aside / MetresPerDegree, metres / MetresPerDegree, Noon.AddSeconds(sec), direction);

    IReadOnlyList<TrackedVehicle> Follow(string? calls, double sec, params GpsFix[] fixes)
    {
        var now = Noon.AddSeconds(sec);
        IReadOnlyList<Prediction> rows = calls is null ? [] : Rows("9", Mode.Bus, "BUS1", calls, asOf: now);
        return follower.Follow(tracker.Update(rows, new Dictionary<string, LineStatus>(), now), fixes, now);
    }

    static double Metres(TrackedVehicle bus) => bus.Gps!.DistanceM;

    [Fact]
    public void A_bus_in_both_feeds_is_one_vehicle_at_its_measured_place()
    {
        var bus = Assert.Single(Follow("c100 d220", 20, Fix(1300, aside: 15)));
        Assert.Equal(("BUS1", Noon, (LatLon?)null), (bus.Key, bus.Gps!.At, bus.Gps.OffRoute));
        Assert.Equal(1300, Metres(bus), 1.0);
        Assert.Equal(2, bus.Ahead.Count); // its predictions stay
    }

    [Theory]
    [InlineData(99, true)]
    [InlineData(100, false)] // the next step may be 15 s away, and a browser dims what is two minutes old
    public void A_position_nearly_two_minutes_old_is_not_used(double sec, bool used) => Assert.Equal(used, Assert.Single(Follow("c100 d220", sec, Fix(1300))).Gps is not null);

    [Fact]
    public void A_position_from_well_in_the_future_is_not_used() => Assert.Null(Assert.Single(Follow("c100", 0, Fix(1300, sec: 120))).Gps);

    [Theory]
    [InlineData("10", "outbound")] // it has been put on another route
    [InlineData("9", "inbound")] // it is still on the trip before, or has begun the one after
    public void A_position_of_another_trip_does_not_place_this_one(string line, string direction)
    {
        var bus = Assert.Single(Follow("b100 c220", 10, Fix(300, line: line, direction: direction)));
        Assert.Null(bus.Gps);
        Assert.Equal("9/outbound/0", bus.Route!.Id);
    }

    [Fact]
    public void Off_the_route_twice_running_is_drawn_where_it_was_measured_and_once_is_not()
    {
        Assert.Equal(1100, Metres(Assert.Single(Follow("c100 d220", 10, Fix(1100)))), 1.0);
        var once = Assert.Single(Follow("c80 d200", 40, Fix(1300, 30, aside: 150)));
        Assert.Equal((Noon, (LatLon?)null), (once.Gps!.At, once.Gps.OffRoute)); // the last good one
        Assert.Null(Assert.Single(Follow("c75 d195", 45, Fix(1300, 30, aside: 150))).Gps!.OffRoute); // the same one again is still once
        var second = Fix(1400, 60, aside: 160);
        var twice = Assert.Single(Follow("c50 d170", 70, second));
        Assert.Equal((second.RecordedAt, new LatLon(second.Lat, second.Lon)), (twice.Gps!.At, twice.Gps.OffRoute!.Value));
        Assert.Null(Assert.Single(Follow("d140", 100, Fix(2100, 90))).Gps!.OffRoute); // back at once
    }

    [Fact]
    public void Off_the_route_once_with_no_good_position_before_leaves_it_estimated() => Assert.Null(Assert.Single(Follow("c100 d220", 10, Fix(1300, aside: 150))).Gps);

    /// <summary>Along a road from 0 to 2 km, round a square and along the same road again.</summary>
    static Route Loop()
    {
        LatLon At(double x, double y) => new(y / MetresPerDegree, x / MetresPerDegree);
        LatLon[] shape = [At(0, 0), At(2000, 0), At(2000, 1000), At(0, 1000), At(0, 0), At(2000, 0), At(3000, 0)];
        double[] stops = [0, 1000, 2500, 4000, 7000, 9000]; // b and e are the same place
        return new("9/outbound/0", "9", Mode.Bus, "outbound", shape, stops.Select((m, i) => new RouteStop("abcdef"[i].ToString(), i, m)).ToList(), ShapeSource.Tfl);
    }

    [Theory]
    [InlineData("b60 c200 d400", 800)]
    [InlineData("e60 f300", 6800)]
    public void On_a_road_it_passes_twice_the_times_say_which(string calls, double expected) =>
        Assert.Equal(expected, Metres(Assert.Single(new GpsFollowerTests(Loop()).Follow(calls, 0, Fix(800)))), 1.0);

    [Fact]
    public void On_a_road_it_passes_twice_it_does_not_go_back_to_the_first_time()
    {
        var test = new GpsFollowerTests(Loop());
        Assert.Equal(6300, Metres(Assert.Single(test.Follow("e100 f300", 0, Fix(300)))), 1.0);
        Assert.Equal(6900, Metres(Assert.Single(test.Follow("d2000 f2300", 60, Fix(900, 60)))), 1.0); // the times now fit the first time as well as the second
    }

    [Fact]
    public void A_bus_that_only_the_positions_have_is_found_on_a_route_of_its_line_and_direction()
    {
        var bus = Assert.Single(Follow(null, 10, Fix(1300, direction: "inbound")));
        Assert.Equal(("BUS1", "9/inbound/0", 0), (bus.Key, bus.Route!.Id, bus.Ahead.Count));
        Assert.Equal((1300, Noon), (Math.Round(Metres(bus)), bus.AsOf));
    }

    [Fact]
    public void A_bus_that_only_the_positions_have_is_not_drawn_where_nobody_knows_what_it_does()
    {
        Assert.Empty(Follow(null, 10, Fix(1300, aside: 150)));
        Assert.Empty(Follow(null, 20, Fix(1300, 10, aside: 150))); // on its way to the garage
        Assert.Empty(Follow(null, 30, Fix(1300, 20, line: "77")));
        Assert.Empty(Follow(null, 40, Fix(1300, 30, plate: null)));
        Assert.Empty(Follow(null, 50, Fix(1300, 40, direction: null)));
        Assert.Empty(Follow(null, 200, Fix(1300, 45)));
    }

    [Fact]
    public void A_bus_that_leaves_the_predictions_goes_on_as_the_same_trip_and_a_new_direction_is_a_new_one()
    {
        var before = Assert.Single(Follow("d10", 0, Fix(2900)));
        var after = Assert.Single(Follow(null, 60, Fix(3300, 50)));
        Assert.Equal((before.Key, before.Trip, before.Route), (after.Key, after.Trip, after.Route));
        Assert.True(Assert.Single(Follow(null, 120, Fix(100, 110, direction: "inbound"))).Trip > after.Trip);
    }

    [Fact]
    public void One_that_only_the_positions_have_goes_on_only_while_it_moves()
    {
        double At(TrackedVehicle bus, double sec) => estimator.PlanOf(bus)!.At(Noon.AddSeconds(sec));
        Assert.Equal(1300, At(Assert.Single(Follow(null, 10, Fix(1300))), 40), 1.0); // nobody knows yet
        Assert.True(At(Assert.Single(Follow(null, 55, Fix(1500, 45))), 85) > 1550);
        Assert.Equal(1510, At(Assert.Single(Follow(null, 100, Fix(1510, 90))), 130), 1.0);
    }

    [Theory]
    [InlineData(1500, 2100, true)]
    [InlineData(1500, 1500, true)] // in traffic or at a light
    [InlineData(20, 20, false)] // waiting to begin
    [InlineData(3990, 3990, false)] // it has arrived
    public void The_road_is_learned_from_the_buses_but_not_from_waiting_between_trips(double from, double to, bool learned)
    {
        var usual = roads.Around(Out, from);
        Follow(null, 0, Fix(from));
        Follow(null, 60, Fix(to, sec: 60));
        Assert.Equal(learned, Math.Abs(roads.Around(Out, from) - usual) > 0.1);
    }

    [Fact]
    public void A_bus_that_stands_for_minutes_half_way_teaches_the_road_no_more_than_a_long_stop()
    {
        // A change of driver, or held to even out the service: the others on this road pass it.
        for (var i = 0; i < 20; i++) roads.Learn(Out, Noon, 1000, Noon.AddSeconds(100), 2000);
        for (var sec = 0; sec <= 90; sec += 10) Follow(null, sec, Fix(1500, sec));
        var afterALongStop = roads.Around(Out, 1500);
        for (var sec = 100; sec <= 300; sec += 10) Follow(null, sec, Fix(1500 + sec % 20, sec)); // a position wanders a few metres
        Assert.Equal(afterALongStop, roads.Around(Out, 1500), 3);
        Assert.True(afterALongStop > 1.5);

        Follow(null, 310, Fix(1560, 310)); // and when it goes on, that is learned again
        Assert.NotEqual(afterALongStop, roads.Around(Out, 1500), 3);
    }
}
