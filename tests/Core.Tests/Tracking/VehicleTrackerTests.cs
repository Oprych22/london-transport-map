using Transport.Core.Estimating;
using Transport.Core.Feeds;
using Transport.Core.Network;
using Transport.Core.Tracking;
using static Transport.Core.Tests.Made;

namespace Transport.Core.Tests.Tracking;

public class VehicleTrackerTests
{
    static readonly Dictionary<string, LineStatus> Open = [];
    static VehicleTracker Tracker(params Route[] routes) => new(routes, new RunTimes());

    static readonly Route Out = Route("9/outbound/0", Mode.Bus, "a0 b1 c2 d3 e4");
    static readonly Route Back = Route("9/inbound/0", Mode.Bus, "e4 d3 c2 b1 a0");
    static readonly Route Tube = Route("victoria/outbound/0", Mode.Tube, "a0 b1 c2 d3 e4 f5 g6 h7 i8 j9 k10");

    [Fact]
    public void Closed_day_draws_no_tube_or_tram()
    {
        var rows = CountdownParser.Parse(Fixture.Open("2026-12-25-closed/countdown-all.txt")).Rows
            .Concat(UnifiedArrivalsParser.Parse(Fixture.Open("2026-12-25-closed/arr-tube.json")).Rows).ToList();
        var statuses = LineStatusParser.Parse(Fixture.Open("2026-12-25-closed/line-status.json"));
        var now = rows.Max(r => r.AsOf);

        var vehicles = Tracker().Update(rows, statuses, now);

        Assert.All(vehicles, v => Assert.Equal(Mode.Bus, v.Ahead[0].Mode));
        Assert.Equal(2, vehicles.Count);
        Assert.Contains(Tracker().Update(rows, Open, now), v => v.Ahead[0].Mode == Mode.Tram); // it is the status that hides them
    }

    [Fact]
    public void A_line_that_closes_loses_its_vehicles_at_once()
    {
        var tracker = Tracker(Tube);
        var rows = Rows("victoria", Mode.Tube, "1", "b60 c180");
        Assert.Single(tracker.Update(rows, Open, Noon));
        Assert.Empty(tracker.Update(rows, new Dictionary<string, LineStatus> { ["victoria"] = new("victoria", Mode.Tube, [20], "") }, Noon.AddSeconds(30)));
    }

    [Theory]
    [InlineData("Queen's Park North Sidings"), InlineData("Northumberland Park Depot")]
    public void Sidings_and_depots_are_not_drawn(string text)
    {
        var tracker = Tracker(Tube);
        Assert.Single(tracker.Update(Rows("victoria", Mode.Tube, "1", "b60 c180"), Open, Noon));
        Assert.Empty(tracker.Update(Rows("victoria", Mode.Tube, "1", "b60 c180", text: text), Open, Noon.AddSeconds(30)));
    }

    [Theory]
    [InlineData("1"), InlineData(null)]
    public void Cancelled_is_not_drawn(string? vehicle)
    {
        var tracker = Tracker(Tube);
        var rows = Rows("victoria", Mode.Tube, vehicle, "b60 c180", to: "k");
        Assert.Single(tracker.Update(rows, Open, Noon));
        Assert.Empty(tracker.Update(rows.Select(r => r with { Cancelled = true }).ToList(), Open, Noon.AddSeconds(30)));
    }

    [Fact]
    public void Expired_predictions_are_ignored()
    {
        // As the river bus of the evening before: said now, run out long ago.
        var old = Row("9", Mode.Bus, "OLD", "b", 0) with { Expected = Noon.AddHours(-14), Expires = Noon.AddHours(-14) };
        Assert.Empty(Tracker(Out).Update([old], Open, Noon));
        // Said six minutes ago and run out since.
        Assert.Empty(Tracker(Out).Update([Row("9", Mode.Bus, "OLD", "b", 60, asOf: Noon.AddMinutes(-6))], Open, Noon));
    }

    [Fact]
    public void A_train_at_the_platform_is_kept_though_its_row_runs_out_on_arrival()
    {
        var row = Row("victoria", Mode.Tube, "1", "b", 0, text: "At Platform") with { Expires = Noon.AddMilliseconds(-130) };
        Assert.Equal("b", Assert.Single(Tracker(Tube).Update([row], Open, Noon.AddSeconds(40))).Ahead[0].StopId);
    }

    [Fact]
    public void Tube_number_on_two_lines_is_two_vehicles()
    {
        var other = Route("central/outbound/0", Mode.Tube, "a0 b1 c2");
        var vehicles = Tracker(Tube, other).Update([.. Rows("victoria", Mode.Tube, "1", "b60"), .. Rows("central", Mode.Tube, "1", "b60")], Open, Noon);
        Assert.Equal(2, vehicles.Select(v => v.Key).Distinct().Count());
    }

    [Fact]
    public void Same_line_number_and_direction_5_km_away_in_30_s_is_a_new_vehicle()
    {
        var tracker = Tracker(Tube);
        var first = Assert.Single(tracker.Update(Rows("victoria", Mode.Tube, "1", "b60 c180"), Open, Noon)).Key;
        var later = tracker.Update(Rows("victoria", Mode.Tube, "1", "h60 i180", asOf: Noon.AddSeconds(30)), Open, Noon.AddSeconds(30));
        Assert.Equal(2, later.Count); // the first is only missing, and dims
        Assert.Contains(later, v => v.Key != first && v.Ahead[0].StopId == "h");
    }

    [Fact]
    public void Same_number_moving_on_keeps_its_key()
    {
        var tracker = Tracker(Tube);
        var first = Assert.Single(tracker.Update(Rows("victoria", Mode.Tube, "1", "b20 c140"), Open, Noon));
        var next = Assert.Single(tracker.Update(Rows("victoria", Mode.Tube, "1", "c100 d220", asOf: Noon.AddSeconds(40)), Open, Noon.AddSeconds(40)));
        Assert.Equal((first.Key, first.Trip), (next.Key, next.Trip));
        Assert.Equal(Noon.AddSeconds(20), next.LastSaid["b"]);
        Assert.Equal([2, 3], next.Calls);
    }

    [Fact]
    public void Two_trains_with_one_number_in_one_answer_are_two_vehicles()
    {
        var back = Route("victoria/inbound/0", Mode.Tube, "k10 j9 i8 h7 g6 f5 e4 d3 c2 b1 a0");
        var tracker = Tracker(Tube, back);
        List<Prediction> At(double sec) =>
        [
            .. Rows("victoria", Mode.Tube, "1", "b60 c180", to: "k", asOf: Noon.AddSeconds(sec)),
            .. Rows("victoria", Mode.Tube, "1", "i70 h190", "inbound", to: "a", asOf: Noon.AddSeconds(sec)),
        ];
        var first = tracker.Update(At(0), Open, Noon).ToDictionary(v => v.Key, v => v.Route!.Id);
        var second = tracker.Update(At(30), Open, Noon.AddSeconds(30)).ToDictionary(v => v.Key, v => v.Route!.Id);
        Assert.Equal(2, first.Count);
        Assert.Equal(first, second);
    }

    [Fact]
    public void Bus_key_is_its_number_plate() => Assert.Equal("LV74BYU", Assert.Single(Tracker(Out).Update(Rows("9", Mode.Bus, "LV74BYU", "b60"), Open, Noon)).Key);

    [Fact]
    public void Turning_round_at_a_terminus_starts_a_new_trip()
    {
        var tracker = Tracker(Out, Back);
        var first = Assert.Single(tracker.Update(Rows("9", Mode.Bus, "X", "d10 e100"), Open, Noon));
        var second = Assert.Single(tracker.Update(Rows("9", Mode.Bus, "X", "d60 c180", "inbound", asOf: Noon.AddSeconds(180)), Open, Noon.AddSeconds(180)));
        Assert.Equal(first.Key, second.Key);
        Assert.Equal(first.Trip + 1, second.Trip);
        Assert.Equal("9/inbound/0", second.Route!.Id);
        Assert.Empty(second.LastSaid);
    }

    [Fact]
    public void The_next_trip_in_the_same_answer_waits_until_this_one_ends()
    {
        var rows = Rows("9", Mode.Bus, "X", "d10 e100").Concat(Rows("9", Mode.Bus, "X", "d400 c500 b600", "inbound")).ToList();
        var bus = Assert.Single(Tracker(Out, Back).Update(rows, Open, Noon));
        Assert.Equal("9/outbound/0", bus.Route!.Id);
        Assert.Equal(["d", "e"], bus.Ahead.Select(a => a.StopId));
    }

    [Fact]
    public void Starting_the_same_direction_again_is_a_new_trip()
    {
        var tracker = Tracker(Out);
        var first = Assert.Single(tracker.Update(Rows("9", Mode.Bus, "X", "e10"), Open, Noon));
        var again = Assert.Single(tracker.Update(Rows("9", Mode.Bus, "X", "a60 b180", asOf: Noon.AddSeconds(90)), Open, Noon.AddSeconds(90)));
        Assert.Equal(first.Trip + 1, again.Trip);
    }

    [Fact]
    public void Route_is_the_one_whose_stop_order_fits_the_predictions()
    {
        var bank = Route("n/outbound/0", Mode.Tube, "a0 b1 x2 y3 e4 f5");
        var cross = Route("n/outbound/1", Mode.Tube, "a0 b1 c2 d3 e4 f5");
        var other = Route("n/inbound/0", Mode.Tube, "f5 e4 d3 c2 b1 a0");
        Assert.Equal("n/outbound/1", Assert.Single(Tracker(bank, cross, other).Update(Rows("n", Mode.Tube, "1", "b60 c180 d300 e400"), Open, Noon)).Route!.Id);
        Assert.Equal("n/outbound/0", Assert.Single(Tracker(bank, cross, other).Update(Rows("n", Mode.Tube, "1", "x60 y180"), Open, Noon)).Route!.Id);
        // The order of the stops beats the direction the feed gives, which it often leaves out.
        Assert.Equal("n/inbound/0", Assert.Single(Tracker(bank, cross, other).Update(Rows("n", Mode.Tube, "1", "d60 c180", direction: null), Open, Noon)).Route!.Id);
    }

    [Fact]
    public void The_destination_picks_the_branch_and_then_it_does_not_change()
    {
        var north = Route("n/outbound/0", Mode.Tube, "a0 b1 c2 n3");
        var south = Route("n/outbound/1", Mode.Tube, "a0 b1 c2 s3");
        var tracker = Tracker(north, south);
        Assert.Equal("n/outbound/1", Assert.Single(tracker.Update(Rows("n", Mode.Tube, "1", "b60 c180", to: "s"), Open, Noon)).Route!.Id);
        var next = Assert.Single(tracker.Update(Rows("n", Mode.Tube, "1", "b30 c150", asOf: Noon.AddSeconds(30)), Open, Noon.AddSeconds(30)));
        Assert.Equal(("n/outbound/1", 0), (next.Route!.Id, next.Trip));
    }

    [Fact]
    public void No_route_that_fits_gives_no_route()
    {
        var bus = Assert.Single(Tracker(Out).Update(Rows("9", Mode.Bus, "X", "q60 r120 b180"), Open, Noon));
        Assert.Null(bus.Route);
        Assert.Equal("X", bus.Key);
    }

    [Fact]
    public void One_unknown_stop_in_four_still_fits()
    {
        var bus = Assert.Single(Tracker(Out).Update(Rows("9", Mode.Bus, "X", "b60 q120 c180 d300"), Open, Noon));
        Assert.Equal([1, 2, 3], bus.Calls);
        Assert.Equal(["b", "c", "d"], bus.Ahead.Select(a => a.StopId));
    }

    [Fact]
    public void A_stop_passed_twice_is_told_apart_by_the_stops_after_it()
    {
        var loop = Route("9/outbound/0", Mode.Bus, "a0 b1 c2 a3 d4");
        Assert.Equal([3, 4], Assert.Single(Tracker(loop).Update(Rows("9", Mode.Bus, "X", "a60 d180"), Open, Noon)).Calls);
        Assert.Equal([0, 1], Assert.Single(Tracker(loop).Update(Rows("9", Mode.Bus, "X", "a60 b180"), Open, Noon)).Calls);
    }

    [Fact]
    public void Two_stops_in_the_same_minute_come_in_route_order() =>
        Assert.Equal([1, 2, 3], Assert.Single(Tracker(Out).Update(Rows("9", Mode.Bus, "X", "c60 b60 d180"), Open, Noon)).Calls);

    [Fact]
    public void Platforms_count_as_their_station()
    {
        var tracker = new VehicleTracker([Out], new RunTimes(), stationOf: id => id.TrimEnd('1', '2'));
        Assert.Equal(["b", "c"], Assert.Single(tracker.Update([Row("9", Mode.Bus, "X", "b1", 60), Row("9", Mode.Bus, "X", "b2", 60), Row("9", Mode.Bus, "X", "c2", 180)], Open, Noon)).Ahead.Select(a => a.StopId));
    }

    [Fact]
    public void Missing_vehicles_stay_ten_minutes_unless_their_trip_is_over()
    {
        var tracker = Tracker(Out);
        tracker.Update([.. Rows("9", Mode.Bus, "LONG", "b60 c1200"), .. Rows("9", Mode.Bus, "ENDS", "e60")], Open, Noon);
        Assert.Equal(2, tracker.Update([], Open, Noon.AddSeconds(60)).Count);
        var left = Assert.Single(tracker.Update([], Open, Noon.AddSeconds(100)));
        Assert.Equal(("LONG", Noon), (left.Key, left.AsOf));
        Assert.Single(tracker.Update([], Open, Noon.AddSeconds(599)));
        Assert.Empty(tracker.Update([], Open, Noon.AddSeconds(600)));
    }

    [Fact]
    public void Run_times_are_learned_once_for_each_vehicle_and_pair()
    {
        var times = new RunTimes();
        var tracker = new VehicleTracker([Out], times);
        for (var bus = 0; bus < 5; bus++)
        {
            Assert.Null(times.Between("9", "b", "c", 12));
            var (first, second) = (Noon.AddSeconds(bus * 80), Noon.AddSeconds(bus * 80 + 40));
            tracker.Update(Rows("9", Mode.Bus, $"X{bus}", "b20 c140", asOf: first), Open, first);
            for (var poll = 1; poll <= 3; poll++) tracker.Update(Rows("9", Mode.Bus, $"X{bus}", "c100 d220", asOf: second), Open, second);
        }
        Assert.Equal(TimeSpan.FromSeconds(120), times.Between("9", "b", "c", 12));
    }

    [Fact]
    public void A_stop_that_one_answer_leaves_out_is_not_passed()
    {
        var tracker = Tracker(Out);
        tracker.Update(Rows("9", Mode.Bus, "X", "b100 c220 d340", text: "old"), Open, Noon);
        var bus = Assert.Single(tracker.Update(Rows("9", Mode.Bus, "X", "c190 d310", asOf: Noon.AddSeconds(30), text: "new"), Open, Noon.AddSeconds(30)));
        Assert.Equal([1, 2, 3], bus.Calls);
        Assert.Equal((Noon.AddSeconds(100), "new"), (bus.Ahead[0].Expected, bus.Ahead[0].LocationText));
        Assert.Empty(bus.LastSaid);
        // Once it is due, or nearly, it counts as passed.
        bus = Assert.Single(tracker.Update(Rows("9", Mode.Bus, "X", "c140 d260", asOf: Noon.AddSeconds(80)), Open, Noon.AddSeconds(80)));
        Assert.Equal([2, 3], bus.Calls);
        Assert.Equal(Noon.AddSeconds(100), bus.LastSaid["b"]);
    }

    [Theory]
    [InlineData("c10 e61 d62", "2 3 4"), InlineData("e60 d61", "3 4"), InlineData("b10 d100 c140 e300", "1 2 3 4")]
    public void Neighbouring_stops_with_swapped_times_still_fit(string calls, string places)
    {
        // Out and back have the same stops here, as rail has: the direction decides.
        var bus = Assert.Single(Tracker(Out, Back).Update(Rows("9", Mode.Bus, "X", calls), Open, Noon));
        Assert.Equal(("9/outbound/0", places), (bus.Route?.Id, string.Join(' ', bus.Calls)));
        Assert.All(bus.Ahead.Zip(bus.Ahead.Skip(1)), a => Assert.True(a.First.Expected <= a.Second.Expected));
    }

    [Fact]
    public void Stops_in_the_wrong_order_altogether_do_not_fit() =>
        Assert.Null(Assert.Single(Tracker(Out).Update(Rows("9", Mode.Bus, "X", "d60 c100 b140 a180"), Open, Noon)).Route);

    [Fact]
    public void On_a_route_of_two_stops_a_waiting_train_does_not_start_again()
    {
        var tracker = Tracker(Route("waterloo-city/outbound/0", Mode.Tube, "a0 b2"));
        for (var sec = 0; sec <= 45; sec += 15)
            Assert.Equal(0, Assert.Single(tracker.Update(Rows("waterloo-city", Mode.Tube, "1", $"a{60 - sec} b{300 - sec}", asOf: Noon.AddSeconds(sec)), Open, Noon.AddSeconds(sec))).Trip);
    }

    static IEnumerable<Prediction> Trip(string id, IEnumerable<Prediction> rows) => rows.Select(r => r with { TripId = id });

    [Fact]
    public void The_trip_does_not_turn_back_and_forth_when_the_next_one_is_listed_early()
    {
        var tracker = Tracker(Out, Back);
        List<string> ways = [];
        // The arrival at e wanders around the departure from e.
        foreach (var (sec, arrives) in new[] { (0, 100), (30, 135), (60, 100), (90, 135) })
        {
            var asOf = Noon.AddSeconds(sec);
            var bus = Assert.Single(tracker.Update([.. Trip("1", Rows("9", Mode.Bus, "X", $"e{arrives - sec}", asOf: asOf)), .. Trip("2", Rows("9", Mode.Bus, "X", $"e{120 - sec} d{240 - sec}", "inbound", asOf: asOf))], Open, asOf));
            ways.Add($"{bus.Route!.Direction} {bus.Trip}");
        }
        Assert.Equal(["outbound 0", "outbound 0", "outbound 0", "outbound 0"], ways);
        var last = Noon.AddSeconds(150);
        var turned = Assert.Single(tracker.Update([.. Trip("2", Rows("9", Mode.Bus, "X", "d90", "inbound", asOf: last))], Open, last));
        Assert.Equal(("inbound", 1), (turned.Route!.Direction, turned.Trip));
    }

    [Fact]
    public void Rows_of_the_next_trip_are_handed_on()
    {
        var bus = Assert.Single(Tracker(Out, Back).Update([.. Trip("2", Rows("9", Mode.Bus, "X", "c400 d300", "inbound")), .. Trip("1", Rows("9", Mode.Bus, "X", "d60 e180"))], Open, Noon));
        Assert.Equal(["d", "e"], bus.Ahead.Select(r => r.StopId));
        Assert.Equal(["d", "c"], Assert.Single(bus.NextTrips!).Select(r => r.StopId)); // in order of time
        Assert.Null(Assert.Single(Tracker(Tube).Update(Rows("victoria", Mode.Tube, "1", "b60 c180"), Open, Noon)).NextTrips);
    }

    [Fact]
    public void There_and_back_and_there_again_in_one_answer_is_the_first_trip()
    {
        var bus = Assert.Single(Tracker(Out, Back).Update([.. Trip("1", Rows("9", Mode.Bus, "X", "d10 e100")), .. Trip("2", Rows("9", Mode.Bus, "X", "e200 d300 c400 b500 a600", "inbound")),
            .. Trip("3", Rows("9", Mode.Bus, "X", "a700 b800"))], Open, Noon));
        Assert.Equal(("9/outbound/0", 2), (bus.Route?.Id, bus.Ahead.Count));
    }

    [Fact]
    public void An_answer_older_than_the_last_one_is_not_used()
    {
        var tracker = Tracker(Out, Back);
        var before = Rows("9", Mode.Bus, "X", "e10", asOf: Noon);
        var after = Rows("9", Mode.Bus, "X", "d60 c180", "inbound", asOf: Noon.AddSeconds(30));
        tracker.Update(before, Open, Noon.AddSeconds(5));
        tracker.Update(after, Open, Noon.AddSeconds(35));
        foreach (var rows in new[] { before, after, before })
            Assert.Equal(("inbound", 1), Assert.Single(tracker.Update(rows, Open, Noon.AddSeconds(38))) is var bus ? (bus.Route!.Direction, bus.Trip) : default);
    }

    [Fact]
    public void An_answer_from_the_future_does_not_block_the_ones_after_it()
    {
        var tracker = Tracker(Out);
        tracker.Update(Rows("9", Mode.Bus, "X", "b60", asOf: Noon.AddHours(1)), Open, Noon);
        Assert.Equal(Noon.AddSeconds(30), Assert.Single(tracker.Update(Rows("9", Mode.Bus, "X", "b60", asOf: Noon.AddSeconds(30)), Open, Noon.AddSeconds(30))).AsOf);
    }

    [Fact]
    public void Two_trains_with_one_number_and_one_destination_are_two_vehicles()
    {
        var trains = Tracker(Tube).Update([.. Rows("victoria", Mode.Tube, "1", "b60 c169 d278 e387 f496", to: "k"), .. Rows("victoria", Mode.Tube, "1", "h70 i179 j288 k397", to: "k")], Open, Noon);
        Assert.Equal(["b", "h"], trains.Where(t => t.Route is not null).Select(t => t.Ahead[0].StopId).Order());
    }

    [Fact]
    public void One_train_with_its_destination_on_some_rows_only_is_one_vehicle() =>
        Assert.Equal(4, Assert.Single(Tracker(Tube).Update([.. Rows("victoria", Mode.Tube, "1", "b60 d280", to: "k"), .. Rows("victoria", Mode.Tube, "1", "c170 e390")], Open, Noon)).Ahead.Count);

    [Fact]
    public void A_change_of_branch_is_a_new_trip()
    {
        var tracker = Tracker(Route("n/outbound/0", Mode.Tube, "a0 b1 n2"), Route("n/outbound/1", Mode.Tube, "a0 b1 s2"));
        Assert.Equal(0, Assert.Single(tracker.Update(Rows("n", Mode.Tube, "1", "b60 n180"), Open, Noon)).Trip);
        Assert.Equal(1, Assert.Single(tracker.Update(Rows("n", Mode.Tube, "1", "b30 s150", asOf: Noon.AddSeconds(30)), Open, Noon.AddSeconds(30))).Trip);
    }

    [Fact]
    public void On_a_loop_the_last_row_belongs_near_where_it_was()
    {
        var tracker = Tracker(Route("9/outbound/0", Mode.Bus, "a0 b1 c2 a3"));
        tracker.Update(Rows("9", Mode.Bus, "X", "c10 a130"), Open, Noon);
        Assert.Equal([3], Assert.Single(tracker.Update(Rows("9", Mode.Bus, "X", "a100", asOf: Noon.AddSeconds(30)), Open, Noon.AddSeconds(30))).Calls);
    }

    static readonly Route TubeBack = Route("victoria/inbound/0", Mode.Tube, "k10 j9 i8 h7 g6 f5 e4 d3 c2 b1 a0");

    [Fact]
    public void A_train_in_a_depot_does_not_hide_another_with_its_number()
    {
        var tracker = Tracker(Tube, TubeBack);
        List<Prediction> At(double sec, string? depot) =>
        [
            .. Rows("victoria", Mode.Tube, "1", "b60 c180", to: "k", asOf: Noon.AddSeconds(sec), text: depot),
            .. Rows("victoria", Mode.Tube, "1", "i70 h190", "inbound", to: "a", asOf: Noon.AddSeconds(sec)),
        ];
        var other = tracker.Update(At(0, null), Open, Noon).Single(v => v.Route!.Direction == "inbound").Key;
        Assert.Equal(other, Assert.Single(tracker.Update(At(30, "Northumberland Park Depot"), Open, Noon.AddSeconds(30))).Key);
    }

    [Theory]
    [InlineData("k", "k"), InlineData("k", null), InlineData(null, "k")]
    public void One_row_in_a_depot_hides_the_rest_of_that_train(string? depotTo, string? restTo) =>
        Assert.Empty(Tracker(Tube).Update([.. Rows("victoria", Mode.Tube, "1", "b60", to: depotTo, text: "Northumberland Park Depot"), .. Rows("victoria", Mode.Tube, "1", "c180", to: restTo)], Open, Noon));

    [Fact]
    public void A_train_at_its_last_stop_stays_until_a_newer_answer_leaves_it_out()
    {
        var tracker = Tracker(Tube);
        var rows = Rows("victoria", Mode.Tube, "1", "k0", text: "At Platform");
        tracker.Update(rows, Open, Noon.AddSeconds(5));
        Assert.Single(tracker.Update(rows, Open, Noon.AddSeconds(120)));
        var other = Assert.Single(tracker.Update(Rows("victoria", Mode.Tube, "2", "b60 c180", asOf: Noon.AddSeconds(125)), Open, Noon.AddSeconds(130)));
        Assert.Equal("victoria/2", other.Key);
    }

    [Fact]
    public void A_train_at_its_last_stop_goes_after_three_minutes_without_an_answer()
    {
        var tracker = Tracker(Tube);
        tracker.Update(Rows("victoria", Mode.Tube, "1", "k0"), Open, Noon);
        Assert.Single(tracker.Update([], Open, Noon.AddSeconds(179)));
        Assert.Empty(tracker.Update([], Open, Noon.AddSeconds(180)));
    }

    [Fact]
    public void Two_trains_with_one_number_that_pass_each_other_keep_their_direction()
    {
        var tracker = Tracker(Tube, TubeBack);
        List<Prediction> At(double sec, string there, string back) =>
            [.. Rows("victoria", Mode.Tube, "1", there, to: "k", asOf: Noon.AddSeconds(sec)), .. Rows("victoria", Mode.Tube, "1", back, "inbound", to: "a", asOf: Noon.AddSeconds(sec))];
        var before = tracker.Update(At(0, "c60 d180", "d70 c190"), Open, Noon).ToDictionary(v => v.Key, v => v.Route!.Direction);
        var after = tracker.Update(At(80, "d100 e220", "c90 b210"), Open, Noon.AddSeconds(80)).ToDictionary(v => v.Key, v => v.Route!.Direction);
        Assert.Equal(2, before.Count);
        Assert.Equal(before, after);
    }

    [Theory]
    [InlineData("k300 j420", 1), InlineData("h300 g420", 2)]
    public void Rows_that_start_near_where_the_others_end_are_the_next_trip_of_one_train(string back, int trains) =>
        Assert.Equal(trains, Tracker(Tube, TubeBack).Update([.. Rows("victoria", Mode.Tube, "1", "j10 k120", to: "k"), .. Rows("victoria", Mode.Tube, "1", back, "inbound", to: "a")], Open, Noon).Count);

    static readonly Route WayOut = Route("victoria/outbound/0", Mode.Tube, "a0 b1 c2 d3 e4"), WayBack = Route("victoria/inbound/0", Mode.Tube, "e0 d1 c2 b3 a4");
    static string RouteOf(string? text, string? direction, params Route[] routes) =>
        Assert.Single(Tracker(routes).Update(Rows("victoria", Mode.Tube, "1", "c600", direction: direction, text: text), Open, Noon)).Route!.Id;

    [Theory]
    [InlineData("At D", "victoria/inbound/0")]             // d comes after c on the way out, so it is going back
    [InlineData("Between A and B", "victoria/outbound/0")]
    [InlineData("Between D and C", "victoria/inbound/0")]
    public void Without_a_direction_the_text_says_which_way_a_train_goes(string text, string route)
    {
        Assert.Equal(route, RouteOf(text, null, WayOut, WayBack));
        Assert.Equal(route, RouteOf(text, null, WayBack, WayOut));
    }

    [Fact]
    public void Without_a_direction_or_a_text_it_is_the_first_route_as_before() => Assert.Equal("victoria/outbound/0", RouteOf(null, null, WayOut, WayBack));

    [Fact]
    public void The_direction_the_feed_gives_counts_for_more_than_the_text() => Assert.Equal("victoria/outbound/0", RouteOf("At D", "outbound", WayBack, WayOut));

    static (string Route, int Trip) Poll(VehicleTracker tracker, double sec, string calls, string? text)
    {
        var now = Noon.AddSeconds(sec);
        var train = Assert.Single(tracker.Update(Rows("victoria", Mode.Tube, "1", calls, direction: null, asOf: now, text: text), Open, now));
        return (train.Route!.Id, train.Trip);
    }

    [Fact]
    public void One_text_that_runs_ahead_of_the_times_does_not_turn_a_followed_train_round()
    {
        var tracker = Tracker(WayOut, WayBack);
        Assert.Equal(("victoria/outbound/0", 0), Poll(tracker, 0, "b120", "At A"));
        Assert.Equal(("victoria/outbound/0", 0), Poll(tracker, 30, "b90", "Left A"));
        Assert.Equal(("victoria/outbound/0", 0), Poll(tracker, 60, "b40", "At C")); // the text is ahead: b is still to come
        Assert.Equal(("victoria/outbound/0", 0), Poll(tracker, 90, "c100", "Left B"));
    }

    [Fact]
    public void A_text_against_the_route_twice_running_turns_it_round()
    {
        var tracker = Tracker(WayOut, WayBack);
        Assert.Equal("victoria/outbound/0", Poll(tracker, 0, "c600", null).Route); // nothing to go by yet
        Assert.Equal("victoria/outbound/0", Poll(tracker, 30, "c570", "At D").Route);
        Assert.Equal("victoria/inbound/0", Poll(tracker, 60, "c540", "At D").Route);
    }

    static readonly Route Mildmay = Route("mildmay/outbound/0", Mode.Overground, "a0 b1 c2 d3 e4 f5");

    /// <summary>"b60+240": at b, timetabled in 60 s and said to be 240 s late. Each station answers at its own time, so each row can have its own age.</summary>
    static List<Prediction> Timetabled(string calls, DateTimeOffset? asOf = null) => calls.Split(' ').Select(c =>
    {
        var numbers = c[1..].Split('+');
        var due = Noon.AddSeconds(double.Parse(numbers[0]));
        var expected = due.AddSeconds(numbers.Length > 1 ? double.Parse(numbers[1]) : 0);
        return Row("mildmay", Mode.Overground, null, c[..1], 0, direction: null, to: "f", asOf: asOf) with { Expected = expected, ExpectedDeparture = expected, Scheduled = due, Expires = expected };
    }).ToList();

    [Fact]
    public void A_late_train_is_one_train_though_only_some_stations_know_yet_that_it_is_late()
    {
        var train = Assert.Single(new VehicleTracker([Mildmay], new RunTimes()).Update(Timetabled("b60+240 c180 d300+240 e420 f540+240"), Open, Noon));
        Assert.Equal("bcdef", string.Concat(train.Ahead.Select(a => a.StopId)));
        Assert.Equal(LinkQuality.Linked, train.Link);
    }

    [Fact]
    public void Its_times_never_go_down_along_the_way()
    {
        var train = Assert.Single(new VehicleTracker([Mildmay], new RunTimes()).Update(Timetabled("b60+240 c180 d300+240 e420 f540+240"), Open, Noon));
        Assert.Equal([300, 360, 540, 600, 780], train.Ahead.Select(a => (a.Expected - Noon).TotalSeconds)); // half the timetabled run after the stop before, at least
    }

    [Fact]
    public void A_train_that_is_suddenly_said_to_be_minutes_late_keeps_its_key_and_so_does_the_one_behind()
    {
        var tracker = new VehicleTracker([Mildmay], new RunTimes());
        var first = tracker.Update([.. Timetabled("b60 c180 d300 e420 f540"), .. Timetabled("a240 b360 c480 d600 e720 f840")], Open, Noon);
        var keys = first.ToDictionary(v => v.Ahead[0].Scheduled!.Value, v => v.Key);
        var later = Noon.AddSeconds(30);
        var second = tracker.Update([.. Timetabled("b60+300 c180+300 d300+300 e420+300 f540+300", later), .. Timetabled("a240 b360+60 c480+60 d600+60 e720+60 f840+60", later)], Open, later);
        Assert.Equal(2, second.Count);
        Assert.All(second, v => Assert.Equal((keys[v.Ahead[0].Scheduled!.Value], LinkQuality.Linked), (v.Key, v.Link)));
    }

    [Fact]
    public void A_timetable_with_minutes_to_spare_between_two_stops_does_not_cut_the_train() =>
        Assert.Single(new VehicleTracker([Mildmay], new RunTimes()).Update(Timetabled("b60 c300 d420 e540 f660"), Open, Noon)); // 240 s where the distance says 109

    [Fact]
    public void Trains_that_come_to_one_end_from_both_sides_are_each_one_train()
    {
        // As at Willesden Junction, half way along the Mildmay line. The rows give no direction.
        Prediction To(string stop, double sec) => Timetabled($"{stop}{sec}")[0] with { DestinationId = "c", DestinationName = "c" };
        var trains = new VehicleTracker([Mildmay, Route("mildmay/inbound/0", Mode.Overground, "f0 e1 d2 c3 b4 a5")], new RunTimes())
            .Update([To("a", 60), To("b", 180), To("c", 300), To("f", 400), To("e", 520), To("d", 640), To("c", 760)], Open, Noon);
        Assert.Equal(["abc", "fedc"], trains.Select(t => string.Concat(t.Ahead.Select(a => a.StopId))).Order());
        Assert.Equal(["inbound", "outbound"], trains.Select(t => t.Route!.Direction).Order());
    }

    static List<Prediction> Cancelled(List<Prediction> rows, string stops) => rows.Select(r => r with { Cancelled = stops.Contains(r.StopId) }).ToList();

    [Fact]
    public void A_train_that_leaves_out_one_station_is_the_same_train()
    {
        var tracker = new VehicleTracker([Mildmay], new RunTimes());
        var key = Assert.Single(tracker.Update(Timetabled("b60 c180 d300 e420 f540"), Open, Noon)).Key;
        var train = Assert.Single(tracker.Update(Cancelled(Timetabled("b60 c180 d300 e420 f540", Noon.AddSeconds(30)), "d"), Open, Noon.AddSeconds(30)));
        Assert.Equal((key, "bcef"), (train.Key, string.Concat(train.Ahead.Select(a => a.StopId))));
    }

    [Fact]
    public void A_train_that_every_station_calls_cancelled_goes_at_once()
    {
        var tracker = new VehicleTracker([Mildmay], new RunTimes());
        tracker.Update(Timetabled("b60 c180 d300 e420 f540"), Open, Noon);
        Assert.Empty(tracker.Update(Cancelled(Timetabled("b60 c180 d300 e420 f540", Noon.AddSeconds(30)), "bcdef"), Open, Noon.AddSeconds(30)));
    }

    [Fact]
    public void A_row_that_is_not_of_its_trip_does_not_say_where_it_is()
    {
        // Two trains with one number that are not told apart: the row at c is newer, and it is of the other train.
        List<Prediction> rows = [.. Rows("victoria", Mode.Tube, "1", "e60 f180 g300", asOf: Noon.AddSeconds(-40), text: "Between D and E"),
            Row("victoria", Mode.Tube, "1", "c", 400, text: "At C")];
        var train = Assert.Single(Tracker(Tube).Update(rows, Open, Noon));
        Assert.Equal(("efg", true), (string.Concat(train.Ahead.Select(a => a.StopId)), train.Mixed));
        Assert.Equal("Between D and E", train.Text);
    }
}
