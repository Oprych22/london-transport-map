using Transport.Core.Estimating;
using Transport.Core.Feeds;
using Transport.Core.Network;
using Transport.Core.Tracking;
using static Transport.Core.Tests.Made;

namespace Transport.Core.Tests.Estimating;

public class EstimatorTests
{
    static readonly Dictionary<string, LineStatus> Open = [];
    static readonly Route Line = Route("victoria/outbound/0", Mode.Tube, "a0 b1 c2 d3 e4");

    static RunTimes AtoB120()
    {
        var times = new RunTimes();
        for (var i = 0; i < 5; i++) times.Learn("victoria", "a", "b", 12, TimeSpan.FromSeconds(120));
        return times;
    }

    static TrackedVehicle Train(string calls, string? text = null, Route? route = null) =>
        Assert.Single(new VehicleTracker([route ?? Line], new RunTimes()).Update(Rows("victoria", Mode.Tube, "1", calls, text: text), Open, Noon));

    static Placement Place(TrackedVehicle train, double sec = 0, RunTimes? times = null) => new Estimator(times ?? AtoB120()).Place(train, Noon.AddSeconds(sec))!;

    [Fact]
    public void Half_the_run_time_left_is_about_half_way()
    {
        var place = Place(Train("b60"));
        Assert.InRange(place.DistanceM, 400, 600);
        Assert.Equal((Method.Predicted, Noon, (double?)null), (place.Method, place.AsOf, place.LikelyErrorM));
    }

    [Fact]
    public void More_time_left_than_the_run_takes_is_standing_at_the_stop_behind() => Assert.Equal(0, Place(Train("b300")).DistanceM);

    [Fact]
    public void Its_own_predictions_give_the_run_time_first()
    {
        // b to c in 200 s by its own times: 50 s after b it is a quarter of the time on its way, and has not gone a quarter of the distance.
        Assert.InRange(Place(Train("b10 c210"), 60).DistanceM, 1100, 1250);
    }

    [Fact]
    public void The_time_it_was_due_at_the_stop_behind_comes_before_the_learned_time()
    {
        var tracker = new VehicleTracker([Line], new RunTimes());
        tracker.Update(Rows("victoria", Mode.Tube, "1", "a20 b260"), Open, Noon);
        var train = Assert.Single(tracker.Update(Rows("victoria", Mode.Tube, "1", "b100", asOf: Noon.AddSeconds(160)), Open, Noon.AddSeconds(160)));
        Assert.Equal(500, Place(train, 140).DistanceM, 5.0); // due at 20 and 260, not 120 s before 260
    }

    [Fact]
    public void Without_any_known_run_time_the_distance_gives_one() => Assert.Equal(500, Place(Train("c54.5"), times: new()).DistanceM - 1000, 5.0);

    [Fact]
    public void A_time_that_has_passed_leaves_it_at_the_last_stop_it_is_expected_at() => Assert.Equal(1000, Place(Train("b60"), 200).DistanceM, 0.001);

    [Fact]
    public void Before_its_first_stop_it_is_at_that_stop() => Assert.Equal(0, Place(Train("a60 b180")).DistanceM);

    [Fact]
    public void Standing_at_both_stops_and_never_going_back()
    {
        var train = Train("b60 c180 d400");
        var estimator = new Estimator(AtoB120());
        double At(double sec) => estimator.Place(train, Noon.AddSeconds(sec))!.DistanceM;
        for (var sec = 0; sec < 500; sec++) Assert.True(At(sec + 1) >= At(sec), $"at {sec} s");
        foreach (var stop in new[] { 60, 180 }) Assert.InRange(At(stop + 1) - At(stop - 1), 0, 2); // cruising it does over 20 m in 2 s
        Assert.True(At(121) - At(119) > 20);
    }

    [Theory]
    [InlineData("b0 c120"), InlineData("b0 c20"), InlineData("b20 c900")]
    public void At_platform_is_exactly_at_the_stop(string calls)
    {
        var place = Place(Train(calls, "At Platform"));
        Assert.Equal((1000, Method.LocationText), (Math.Round(place.DistanceM, 3), place.Method));
    }

    [Fact]
    public void At_platform_with_no_row_for_that_platform_says_nothing() => Assert.Equal(Method.Predicted, Place(Train("c200 d320", "At Platform")).Method);

    [Fact]
    public void At_a_named_stop_is_there() => Assert.Equal(2000, Place(Train("d5 e120", "At C Platform 1")).DistanceM, 0.001);

    [Theory]
    [InlineData("c1 d120"), InlineData("c60 d120"), InlineData("c900 d1000"), InlineData("b30 c150 d300"), InlineData("d100 e200")]
    public void Between_two_stops_is_never_outside_them_whatever_the_times_say(string calls)
    {
        var place = Place(Train(calls, "Between B and C"));
        Assert.InRange(place.DistanceM, 1000, 2000);
        Assert.Equal(Method.LocationText, place.Method);
    }

    [Fact]
    public void Approaching_is_in_the_second_half_and_left_is_past_the_stop()
    {
        Assert.InRange(Place(Train("c300 d400", "Approaching C")).DistanceM, 1500, 2000);
        Assert.InRange(Place(Train("b0 c120", "Left C")).DistanceM, 2000, 3000);
    }

    [Theory]
    [InlineData("Between X and Y"), InlineData("At Bank"), InlineData("Between C and B"), InlineData("North of B")]
    public void Text_that_does_not_name_stops_of_the_route_in_order_is_not_used(string text) =>
        Assert.Equal((Place(Train("b60 c180")).DistanceM, Method.Predicted), (Place(Train("b60 c180", text)).DistanceM, Place(Train("b60 c180", text)).Method));

    [Theory]
    [InlineData("b0 c120 d240", "At Platform"), InlineData("c10 d130", "Between B and C"), InlineData("c900 d1000", "Between B and C"), InlineData("d10 e130", "Between B and C"), InlineData("b30 c40 d50", "At B")]
    public void After_the_text_it_moves_on_without_a_leap_and_reaches_the_stops(string calls, string text)
    {
        var train = Train(calls, text);
        var estimator = new Estimator(AtoB120());
        double At(double sec) => estimator.Place(train, Noon.AddSeconds(sec))!.DistanceM;
        for (var sec = 0; sec < 1200; sec++) Assert.InRange(At(sec + 1) - At(sec), 0, 60); // twice the fastest train
        Assert.Equal(train.Route!.Stops[train.Calls[^1]].DistanceM, At(1200), 0.001);
    }

    [Fact]
    public void Text_older_than_the_times_does_not_hold_it() =>
        Assert.InRange(Place(Train("b0 c120", "At Platform"), 60).DistanceM, 1400, 1600);

    [Fact]
    public void A_vehicle_without_a_route_has_no_place()
    {
        var lost = Assert.Single(new VehicleTracker([Line], new RunTimes()).Update(Rows("victoria", Mode.Tube, "1", "q60"), Open, Noon));
        Assert.Null(new Estimator(new RunTimes()).Place(lost, Noon));
    }

    [Fact]
    public void Two_stops_at_the_same_time_do_not_make_it_leap()
    {
        var estimator = new Estimator(AtoB120());
        var train = Train("b30 c30 d30");
        for (var sec = 0; sec < 300; sec++)
            Assert.InRange(estimator.Place(train, Noon.AddSeconds(sec + 1))!.DistanceM - estimator.Place(train, Noon.AddSeconds(sec))!.DistanceM, 0, 60);
    }

    [Theory]
    [InlineData("At Platform", 1000), InlineData("At B", 1000), InlineData("Between B and C", 2000)]
    public void Text_said_in_four_answers_running_holds_it_there(string text, double farthest)
    {
        var tracker = new VehicleTracker([Line], new RunTimes());
        var estimator = new Estimator(new RunTimes());
        double Later(double sec, string said) => estimator.Place(
            Assert.Single(tracker.Update(Rows("victoria", Mode.Tube, "1", "b0 c120 d240", asOf: Noon.AddSeconds(sec), text: said), Open, Noon.AddSeconds(sec))), Noon.AddSeconds(sec + 300))!.DistanceM;
        // Most trains seen twice or three times at a stop have left by the next answer.
        foreach (var sec in new[] { 0, 30, 60, 60, 60 }) Assert.Equal(3000, Later(sec, text), 0.001); // the same answer once more does not count
        Assert.Equal(farthest, Later(90, text), 0.001);
        Assert.Equal(farthest, Later(90, text), 0.001);
        Assert.Equal(3000, Later(120, "North of B"), 0.001);
        Assert.Equal(3000, Later(150, text), 0.001); // counted from the start again
    }

    static TrackedVehicle Mixed(params Prediction[] rows) => Assert.Single(new VehicleTracker([Line], new RunTimes()).Update(rows, Open, Noon));

    /// <summary>TfL renews each station's answer on its own, so the rows of one train differ in age.</summary>
    [Fact]
    public void The_newest_row_says_where_it_is()
    {
        var place = Place(Mixed(Row("victoria", Mode.Tube, "1", "b", 0, asOf: Noon.AddSeconds(-30), text: "At Platform"), Row("victoria", Mode.Tube, "1", "c", 60, text: "Approaching C"),
            Row("victoria", Mode.Tube, "1", "d", 180, asOf: Noon.AddSeconds(-30), text: "At B")));
        Assert.Equal(Method.LocationText, place.Method);
        Assert.InRange(place.DistanceM, 1500, 2000);
    }

    [Fact]
    public void At_platform_in_the_newest_row_is_at_the_stop_of_that_row() =>
        Assert.Equal(2000, Place(Mixed(Row("victoria", Mode.Tube, "1", "b", 20, asOf: Noon.AddSeconds(-30), text: "Between A and B"), Row("victoria", Mode.Tube, "1", "c", 5, text: "At Platform"))).DistanceM, 0.001);

    [Fact]
    public void A_text_that_names_a_stop_beyond_the_next_call_is_not_used()
    {
        var place = Place(Train("b300 c420", "At D"));
        Assert.Equal(Method.Predicted, place.Method);
        Assert.InRange(place.DistanceM, 0, 1000);
    }

    [Fact]
    public void Left_the_stop_that_is_still_listed_first_is_used() => Assert.Equal(Method.LocationText, Place(Train("b300 c420", "Left B")).Method);

    static TrackedVehicle Overground(string calls, bool starts = false)
    {
        var rows = Rows("mildmay", Mode.Overground, null, calls, direction: null, to: "e");
        if (starts) rows[0] = rows[0] with { Starts = true };
        return Assert.Single(new VehicleTracker([Route("mildmay/outbound/0", Mode.Overground, "a0 b1 c2 d3 e4")], new RunTimes()).Update(rows, Open, Noon));
    }

    [Fact]
    public void A_train_that_starts_half_way_along_the_route_stands_there_and_does_not_run_in()
    {
        var train = Overground("c60 d180 e300", starts: true);
        Assert.Equal(2000, Place(train).DistanceM, 5.0);
        Assert.Equal(2000, Place(train, 59).DistanceM, 5.0);
        Assert.InRange(Place(Overground("c60 d180 e300")).DistanceM, 1000, 1990); // one that does not is on its way to it
    }

    [Theory]
    [InlineData("a179 b300", true, false)] // at the platform before it leaves
    [InlineData("a181 b300", true, true)]
    [InlineData("c280 d400", false, false)] // 110 s for the run: it leaves b in under 3 minutes
    [InlineData("c300 d400", false, true)]
    [InlineData("c-5 d100", false, false)]
    public void A_train_far_ahead_in_the_timetable_is_not_out_yet(string calls, bool starts, bool waits)
    {
        var train = Overground(calls, starts);
        Assert.Equal(waits, Estimator.NotOutYet(train, new Estimator(new RunTimes()).PlanOf(train)!, Noon));
    }

    [Fact]
    public void Only_trains_that_come_with_a_timetable_can_be_not_out_yet()
    {
        var train = Train("c1000 d1200");
        Assert.False(Estimator.NotOutYet(train, new Estimator(new RunTimes()).PlanOf(train)!, Noon));
    }

    static List<Prediction> Held(double asOf, params (string Stop, double Comes, double Leaves)[] calls) => calls.Select(c => Row("mildmay", Mode.Overground, null, c.Stop, 0, direction: null, to: "e", asOf: Noon.AddSeconds(asOf)) with
        { Expected = Noon.AddSeconds(c.Comes), Scheduled = Noon.AddSeconds(60 + 120 * (c.Stop[0] - 'b')), ExpectedDeparture = Noon.AddSeconds(c.Leaves), Expires = Noon.AddSeconds(c.Leaves) }).ToList();

    [Fact]
    public void A_train_stands_at_the_platform_until_it_leaves()
    {
        var tracker = new VehicleTracker([Route("mildmay/outbound/0", Mode.Overground, "a0 b1 c2 d3 e4")], new RunTimes());
        var train = Assert.Single(tracker.Update(Held(0, ("b", 60, 360), ("c", 480, 480), ("d", 600, 600)), Open, Noon));
        Assert.Equal((1000, 1000), (Math.Round(Place(train, 60).DistanceM), Math.Round(Place(train, 355).DistanceM)));
        Assert.InRange(Place(train, 420).DistanceM, 1400, 1600);

        // And when b is no longer listed, its run began when it left and not when it came.
        train = Assert.Single(tracker.Update(Held(365, ("c", 480, 480), ("d", 600, 600)), Open, Noon.AddSeconds(365)));
        Assert.InRange(Place(train, 365).DistanceM, 1000, 1050);
    }

    static readonly Route Road = Route("9/outbound/0", Mode.Bus, "a0 b1 c2 d3 e4");
    static TrackedVehicle Bus(string calls, double metres, double fixSec, LatLon? off = null) =>
        Assert.Single(new VehicleTracker([Road], new RunTimes()).Update(Rows("9", Mode.Bus, "BUS1", calls), Open, Noon)) with { Gps = new(Noon.AddSeconds(fixSec), metres, off, true) };

    [Fact]
    public void A_measured_bus_is_where_it_was_measured_and_goes_on_from_there()
    {
        var bus = Bus("b60 c180", 300, -20); // by its times it would be about half way
        Assert.Equal(300, Place(bus, -20).DistanceM, 0.1);
        Assert.Equal(300 + 700 / 4.0, Place(bus).DistanceM, 0.1); // it was moving already: a quarter of the time, a quarter of the way
        Assert.Equal(1000, Place(bus, 60).DistanceM, 0.1);
        Assert.Equal((Method.Gps, Noon.AddSeconds(-20), (LatLon?)null), (Place(bus).Method, Place(bus).AsOf, Place(bus).OffRoute));
    }

    [Fact]
    public void A_bus_measured_past_the_stop_it_is_still_expected_at_goes_on_to_the_one_after() => Assert.InRange(Place(Bus("b60 c180", 1200, 0), 60).DistanceM, 1250, 1900);

    [Fact]
    public void Off_its_route_it_is_where_it_was_measured()
    {
        var place = Place(Bus("b60 c180", 0, -20, new(0.01, 0.002)));
        Assert.Equal((Method.Gps, Noon.AddSeconds(-20), new LatLon(0.01, 0.002)), (place.Method, place.AsOf, place.OffRoute!.Value));
    }

    /// <summary>A bus did 10 m/s all along the road.</summary>
    static RoadSpeeds Fast()
    {
        var roads = new RoadSpeeds();
        for (var bus = 0; bus < 20; bus++) for (var m = 0.0; m + 500 <= Road.LengthM; m += 500) roads.Learn(Road, Noon, m, Noon.AddSeconds(50), m + 500);
        return roads;
    }

    [Fact]
    public void Between_reports_a_bus_is_half_way_between_its_times_and_the_speed_of_the_road()
    {
        var bus = Bus("b200", 100, 0);
        double With(RoadSpeeds? roads, double sec) => new Estimator(new RunTimes(), roads: roads).Place(bus, Noon.AddSeconds(sec))!.DistanceM;
        // and 3 s ahead
        Assert.InRange(With(Fast(), 27), (With(null, 30) + 100 + 30 * 9) / 2, (With(null, 30) + 100 + 30 * 10) / 2);
    }

    [Fact]
    public void A_bus_without_times_goes_at_the_speed_of_the_road()
    {
        var bus = Bus("b200", 100, 0) with { Ahead = [], Calls = [] };
        Assert.InRange(new Estimator(new RunTimes(), roads: Fast()).Place(bus, Noon.AddSeconds(30))!.DistanceM, 100 + 30 * 9, 100 + 30 * 10);
    }

    [Theory]
    [InlineData(20)] // a position is never exactly at the stop
    [InlineData(120)] // on a stand beside it
    public void A_bus_waiting_at_its_first_stop_stands_until_it_is_due_to_leave(double metres)
    {
        var bus = Waiting("a90 b210", metres);
        var plan = new Estimator(new RunTimes(), roads: Fast()).PlanOf(bus)!;
        Assert.Equal(metres, plan.At(Noon.AddSeconds(80)), 0.1);
        Assert.InRange(plan.At(Noon.AddSeconds(150)), metres + 150, 900);
        Assert.True(plan.At(Noon.AddSeconds(230)) >= 1000);
        Assert.Equal(metres, new Estimator(new RunTimes()).PlanOf(bus)!.At(Noon.AddSeconds(80)), 0.1); // also with no road speeds
    }

    [Fact]
    public void A_bus_that_should_have_left_or_moves_or_has_only_its_later_stops_listed_goes_on()
    {
        double In30(TrackedVehicle bus) => new Estimator(new RunTimes(), roads: Fast()).Place(bus, Noon.AddSeconds(30))!.DistanceM;
        Assert.True(In30(Waiting("a-10 b110", 20)) > 100);
        var moving = Waiting("a90 b210", 100);
        Assert.True(In30(moving with { Gps = moving.Gps! with { Moving = true } }) > 150);
        Assert.True(In30(Waiting("b110 c230", 20)) > 100);
        Assert.True(In30(Waiting("a90 b210", 200)) > 250); // no longer at the stop
    }

    static TrackedVehicle Waiting(string calls, double metres) => Bus(calls, metres, 0) is var bus ? bus with { Gps = bus.Gps! with { Moving = false } } : bus;
}
