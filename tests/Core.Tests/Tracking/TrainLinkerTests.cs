using Transport.Core.Estimating;
using Transport.Core.Feeds;
using Transport.Core.Network;
using Transport.Core.Tracking;
using static Transport.Core.Tests.Made;

namespace Transport.Core.Tests.Tracking;

public class TrainLinkerTests
{
    static readonly Dictionary<string, LineStatus> Open = [];
    // 1 km is 109 s by the guess for rail.
    static readonly Route Line = Route("dlr/outbound/0", Mode.Dlr, "a0 b1 c2 d3 e4 f5");
    static readonly Route Back = Route("dlr/inbound/0", Mode.Dlr, "f5 e4 d3 c2 b1 a0");
    // b and c are 400 m apart, so the usual run between them is under the 90 s a match may be off by.
    static readonly Route Close = Route("dlr/outbound/0", Mode.Dlr, "a0 b1 c1.4 d2.4 f5");
    static VehicleTracker Tracker(params Route[] routes) => new(routes, new RunTimes());

    static List<Prediction> Train(double first, string stops = "abcde", string to = "f", double asOf = 0, double run = 100, string? direction = "outbound") =>
        stops.Select((s, i) => Row("dlr", Mode.Dlr, null, s.ToString(), first + i * run - asOf, direction, to, Noon.AddSeconds(asOf))).ToList();

    static string Times(TrackedVehicle train) => string.Join(' ', train.Ahead.Select(a => $"{a.StopId}{(a.Expected - Noon).TotalSeconds}"));

    [Fact]
    public void Predictions_of_one_train_at_5_stops_are_one_vehicle()
    {
        var train = Assert.Single(Tracker(Line, Back).Update(Train(30), Open, Noon));
        Assert.Equal((LinkQuality.Linked, 5, "dlr/outbound/0"), (train.Link, train.Ahead.Count, train.Route!.Id));
    }

    [Fact]
    public void Trains_2_min_apart_to_the_same_destination_stay_apart_and_in_order()
    {
        List<Prediction> rows = [.. Train(30), .. Train(150), .. Train(270)];
        var trains = Tracker(Line, Back).Update(rows.OrderBy(r => r.StopId).ThenByDescending(r => r.Expected).ToList(), Open, Noon);
        Assert.Equal(["a150 b250 c350 d450 e550", "a270 b370 c470 d570 e670", "a30 b130 c230 d330 e430"], trains.Select(Times).Order(StringComparer.Ordinal));
        Assert.All(trains, t => Assert.Equal(LinkQuality.Linked, t.Link));
    }

    [Fact]
    public void A_train_keeps_its_key_over_ten_polls_with_times_moving_by_up_to_30_s()
    {
        var tracker = Tracker(Line, Back);
        var random = new Random(1);
        string[]? keys = null;
        for (var poll = 0; poll < 10; poll++)
        {
            var asOf = poll * 30.0;
            List<Prediction> rows = [];
            foreach (var first in new[] { 30.0, 180 })
            {
                var late = random.NextDouble() * 30 - 15;
                rows.AddRange(Train(first + late, asOf: asOf).Where(r => r.Expected > Noon.AddSeconds(asOf)));
            }
            var trains = tracker.Update(rows, Open, Noon.AddSeconds(asOf)).OrderBy(t => t.Ahead[^1].Expected).ToList();
            Assert.Equal(2, trains.Count);
            keys ??= [.. trains.Select(t => t.Key)];
            Assert.Equal(keys, trains.Select(t => t.Key));
            Assert.All(trains, t => Assert.Equal((LinkQuality.Linked, 0), (t.Link, t.Trip)));
        }
    }

    [Fact]
    public void Two_trains_that_both_fit_within_45_s_are_ambiguous() =>
        Assert.All(Tracker(Line, Back).Update([.. Train(30), .. Train(60)], Open, Noon), t => Assert.Equal(LinkQuality.Ambiguous, t.Link));

    [Fact]
    public void A_train_between_two_earlier_ones_is_ambiguous()
    {
        var tracker = Tracker(Line);
        tracker.Update([.. Train(100, "e"), .. Train(170, "e")], Open, Noon);
        var trains = tracker.Update(Train(135, "e", asOf: 30), Open, Noon.AddSeconds(30));
        Assert.Equal(LinkQuality.Ambiguous, trains.Single(t => t.AsOf > Noon).Link);
    }

    [Fact]
    public void Two_branches_that_join_give_two_trains()
    {
        var other = Route("dlr/outbound/1", Mode.Dlr, "x0 y1 c2 d3 e4 f5");
        var trains = Tracker(Line, other).Update([.. Train(30), .. Train(100, "xycde")], Open, Noon);
        Assert.Equal(["a30 b130 c230 d330 e430", "x100 y200 c300 d400 e500"], trains.Select(Times).Order(StringComparer.Ordinal));
        Assert.Equal(2, trains.Select(t => t.Route!.Id).Distinct().Count());
    }

    [Fact]
    public void Different_destinations_are_different_trains() =>
        Assert.Equal(2, Tracker(Line).Update([.. Train(30, "ab", "e"), .. Train(230, "cd", "f")], Open, Noon).Count);

    [Fact]
    public void One_stop_without_a_prediction_does_not_break_the_train() =>
        Assert.Equal("a30 b130 d330 e430", Times(Assert.Single(Tracker(Line).Update(Train(30).Where(r => r.StopId != "c").ToList(), Open, Noon))));

    [Fact]
    public void The_row_at_the_destination_has_no_direction_and_still_belongs()
    {
        var rows = Train(30, "abcdef").Select(r => r.StopId == "f" ? r with { Direction = null } : r).ToList();
        Assert.Equal(6, Assert.Single(Tracker(Line, Back).Update(rows, Open, Noon)).Ahead.Count);
    }

    [Fact]
    public void A_train_that_vanishes_from_fresh_data_goes_within_a_minute_or_so()
    {
        var tracker = Tracker(Line);
        tracker.Update([.. Train(30), .. Train(330)], Open, Noon);
        Assert.Equal(2, tracker.Update(Train(330, asOf: 30), Open, Noon.AddSeconds(30)).Count);
        Assert.Single(tracker.Update(Train(330, asOf: 90), Open, Noon.AddSeconds(90)));
        // Without fresh data nothing is known, so nothing is taken away.
        Assert.Single(tracker.Update([], Open, Noon.AddSeconds(200)));
    }

    [Fact]
    public void Three_real_trains_without_number_direction_or_destination()
    {
        var routes = RouteBuilder.Build(RouteSequenceParser.Parse(Fixture.Open("routes/bakerloo-outbound.json"), Mode.Tube)!, null)
            .Concat(RouteBuilder.Build(RouteSequenceParser.Parse(Fixture.Open("routes/bakerloo-inbound.json"), Mode.Tube)!, null)).ToArray();
        var rows = UnifiedArrivalsParser.Parse(Fixture.Open("2026-12-25-closed/arr-tube.json")).Rows;

        var trains = Tracker(routes).Update(rows, Open, rows.Max(r => r.AsOf)).Where(v => v.Ahead[0].LineId == "bakerloo" && v.Link != LinkQuality.ById).ToList();

        Assert.Equal(3, trains.Count);
        Assert.All(trains, t => Assert.Equal("bakerloo/outbound/0", t.Route!.Id));
        // The text names the same place in each row of a train, but for the row of the platform where it stands.
        Assert.All(trains, t => Assert.Single(t.Ahead.Select(a => a.LocationText).Where(x => x != "At Platform").Distinct()));
        Assert.Equal([5, 6, 8], trains.Select(t => t.Ahead.Count).Order());
    }

    [Fact]
    public void Two_trains_that_both_slip_by_over_half_their_distance_keep_their_keys_and_are_marked()
    {
        var tracker = Tracker(Line);
        var before = tracker.Update([.. Train(100, "cde"), .. Train(220, "cde")], Open, Noon).ToDictionary(t => t.Ahead[0].Expected, t => t.Key);
        var after = tracker.Update([.. Train(165, "cde", asOf: 30), .. Train(285, "cde", asOf: 30)], Open, Noon.AddSeconds(30));
        Assert.Equal(before.OrderBy(b => b.Key).Select(b => b.Value), after.OrderBy(t => t.Ahead[0].Expected).Select(t => t.Key));
        Assert.All(after, t => Assert.Equal(LinkQuality.Ambiguous, t.Link));
    }

    [Fact]
    public void Trains_on_one_track_do_not_overtake()
    {
        // a10 to b119 is exactly the usual run. That leaves a40 and b100, which would mean the second train passed the first.
        var trains = Tracker(Line).Update([.. Train(10, "a"), .. Train(40, "a"), .. Train(100, "b"), .. Train(119, "b")], Open, Noon);
        Assert.Equal(["a10 b119", "a40", "b100"], trains.Select(Times).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Neighbouring_stops_with_the_same_time_or_a_moment_earlier_are_one_train()
    {
        // The DLR gives whole minutes: c is 0.08 s before b.
        var train = Assert.Single(Tracker(Close).Update(Rows("dlr", Mode.Dlr, null, "a60 b120 c119.92 d240", to: "f"), Open, Noon));
        Assert.Equal((LinkQuality.Linked, 4), (train.Link, train.Ahead.Count));
    }

    [Fact]
    public void Two_trains_two_minutes_apart_with_equal_times_at_two_stops_stay_two()
    {
        List<Prediction> rows = [.. Rows("dlr", Mode.Dlr, null, "a60 b170 c170 d280", to: "f"), .. Rows("dlr", Mode.Dlr, null, "a180 b290 c290 d400", to: "f")];
        var trains = Tracker(Close).Update(rows, Open, Noon);
        Assert.Equal(["a180 b290 c290 d400", "a60 b170 c170 d280"], trains.Select(Times).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_stop_due_10_s_before_the_one_behind_it_is_not_joined_to_it() =>
        Assert.Equal(2, Tracker(Close).Update(Rows("dlr", Mode.Dlr, null, "b120 c110", to: "f"), Open, Noon).Count);

    // Stops 200 m apart, as Canary Wharf and Heron Quays are: 22 s by the guess, and the feed says 2 minutes, the wait at the stop included.
    static readonly Route Short = Route("dlr/outbound/0", Mode.Dlr, "a0 b0.2 c0.4 d0.6 f5");

    [Fact]
    public void Whole_minutes_are_a_minute_out_either_way_so_two_minutes_between_stops_200_m_apart_is_one_train()
    {
        var train = Assert.Single(Tracker(Short).Update(Rows("dlr", Mode.Dlr, null, "a60 b180 c300 d420", to: "f"), Open, Noon));
        Assert.Equal((LinkQuality.Linked, 4), (train.Link, train.Ahead.Count));
    }

    [Fact]
    public void Times_to_the_second_are_not_given_the_extra_minute() =>
        Assert.Equal(2, Tracker(Short).Update(Rows("dlr", Mode.Dlr, null, "a47 b167", to: "f"), Open, Noon).Count);

    static List<Prediction> At(string platform, string calls) => Rows("dlr", Mode.Dlr, null, calls, to: "f").Select(r => r with { Platform = platform }).ToList();

    [Fact]
    public void A_train_listed_at_both_platforms_of_its_first_stop_a_minute_apart_is_one_train()
    {
        // Tower Gateway: the train waits between two platforms and each gives its own whole minute.
        List<Prediction> rows = [.. At("1", "a60 a660"), .. At("2", "a120 a720"), .. At("1", "b180 c300")];
        var trains = Tracker(Line).Update(rows, Open, Noon).OrderBy(t => t.Ahead[0].Expected).ToList();
        Assert.Equal(["a60 b180 c300", "a660"], trains.Select(Times));
        Assert.All(trains, t => Assert.Equal(LinkQuality.Linked, t.Link));
    }

    [Fact]
    public void Two_rows_a_minute_apart_at_one_platform_are_two_trains() =>
        Assert.Equal(2, Tracker(Line).Update(At("1", "a60 a120"), Open, Noon).Count);

    [Fact]
    public void Where_two_branches_meet_two_platforms_a_minute_apart_are_two_trains()
    {
        // Canning Town: trains for Woolwich Arsenal come from Bank and from Stratford International, each to its own platform.
        var other = Route("dlr/outbound/1", Mode.Dlr, "x0 y1 c2 d3 e4 f5");
        List<Prediction> rows = [.. At("1", "b120 c240"), .. At("3", "y180 c300")];
        Assert.Equal(["b120 c240", "y180 c300"], Tracker(Line, other).Update(rows, Open, Noon).Select(Times).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_waiting_train_that_says_10_min_in_two_answers_95_s_apart_keeps_its_key()
    {
        var tracker = Tracker(Line);
        var first = Assert.Single(tracker.Update(Rows("dlr", Mode.Dlr, null, "a600", to: "f"), Open, Noon));
        var later = Noon.AddSeconds(95);
        var second = Assert.Single(tracker.Update(Rows("dlr", Mode.Dlr, null, "a600", to: "f", asOf: later), Open, later));
        Assert.Equal((first.Key, LinkQuality.Linked), (second.Key, second.Link));
    }

    [Fact]
    public void A_time_to_the_second_that_moves_95_s_is_another_train()
    {
        var tracker = Tracker(Line);
        var first = Assert.Single(tracker.Update(Rows("dlr", Mode.Dlr, null, "a607", to: "f"), Open, Noon));
        var later = Noon.AddSeconds(30);
        Assert.NotEqual(first.Key, tracker.Update(Rows("dlr", Mode.Dlr, null, "a672", to: "f", asOf: later), Open, later).Single(t => t.AsOf == later).Key);
    }

    [Fact]
    public void A_train_seen_in_two_pieces_and_then_in_one_again_is_not_ambiguous()
    {
        // Its rows at b and c are left out for one answer, and a to d is too far to join: the two pieces never claim the same stop.
        var tracker = Tracker(Line);
        var whole = Assert.Single(tracker.Update(Train(100), Open, Noon));
        var pieces = tracker.Update(Train(100, asOf: 30).Where(r => r.StopId is not ("b" or "c")).ToList(), Open, Noon.AddSeconds(30));
        Assert.Equal(2, pieces.Count);
        Assert.All(pieces, p => Assert.Equal(LinkQuality.Linked, p.Link));
        var again = Assert.Single(tracker.Update(Train(100, asOf: 60), Open, Noon.AddSeconds(60)), t => t.AsOf == Noon.AddSeconds(60));
        Assert.Equal((LinkQuality.Linked, whole.Key), (again.Link, again.Key));
    }

    [Fact]
    public void A_train_listed_far_ahead_before_the_stops_between_keeps_the_key_of_the_piece_it_is_in()
    {
        // Bank to Woolwich Arsenal: Poplar lists the train before Limehouse and Westferry do. The train is where its first stops are.
        var tracker = Tracker(Line);
        var pieces = tracker.Update([.. Train(100, "ab"), .. Train(500, "e")], Open, Noon);
        Assert.Equal(2, pieces.Count);
        var whole = Assert.Single(tracker.Update([.. Train(120, "abcd", asOf: 30), .. Train(500, "e", asOf: 30)], Open, Noon.AddSeconds(30)), t => t.AsOf == Noon.AddSeconds(30));
        Assert.Equal((5, pieces.Single(p => p.Ahead[0].StopId == "a").Key, LinkQuality.Linked), (whole.Ahead.Count, whole.Key, whole.Link));
    }

    [Fact]
    public void A_train_cut_in_two_keeps_its_key_on_the_piece_with_its_first_stops()
    {
        var tracker = Tracker(Line);
        var whole = Assert.Single(tracker.Update(Train(100), Open, Noon));
        var pieces = tracker.Update([.. Train(120, "a", asOf: 30), .. Train(400, "de", asOf: 30)], Open, Noon.AddSeconds(30));
        Assert.Equal(whole.Key, pieces.Single(p => p.Ahead[0].StopId == "a").Key);
    }

    [Fact]
    public void Another_line_with_times_to_the_second_does_not_take_the_extra_minute_from_the_DLR_nor_get_it()
    {
        var tram = Route("tram/outbound/0", Mode.Tram, "p0 q0.2 r0.4");
        List<Prediction> rows = [.. Rows("dlr", Mode.Dlr, null, "a60 b180 c300 d420", to: "f"), .. Rows("tram", Mode.Tram, null, "p47 q197", to: "r")];
        var trains = Tracker(Short, tram).Update(rows, Open, Noon);
        Assert.Equal((1, 2), (trains.Count(t => t.Ahead[0].LineId == "dlr"), trains.Count(t => t.Ahead[0].LineId == "tram")));
    }

    [Fact]
    public void A_train_first_listed_where_another_was_due_two_and_a_half_minutes_earlier_is_a_new_train()
    {
        // "1 min" at c, then gone; 30 s later another is listed there in "3 min". Whole minutes move a time by as much as the answers are apart, not more.
        var tracker = Tracker(Line);
        var first = Assert.Single(tracker.Update(Rows("dlr", Mode.Dlr, null, "c60", to: "f"), Open, Noon));
        var later = Noon.AddSeconds(30);
        Assert.NotEqual(first.Key, tracker.Update(Rows("dlr", Mode.Dlr, null, "c180", to: "f", asOf: later), Open, later).Single(t => t.AsOf == later).Key);
    }

    [Fact]
    public void A_train_keeps_its_own_key_when_the_one_behind_it_has_its_first_stop_and_is_two_minutes_off()
    {
        var tracker = Tracker(Line);
        // The first train is at c and d; the one behind is at b, c and d, 130 s later.
        var both = tracker.Update([.. Train(100, "cd"), .. Train(130, "bcd")], Open, Noon);
        var front = both.Single(t => t.Ahead[0].StopId == "c").Key;
        // Next answer: the one behind is left out.
        var now = tracker.Update(Train(100, "cd", asOf: 30), Open, Noon.AddSeconds(30));
        Assert.Equal(front, now.Single(t => t.AsOf == Noon.AddSeconds(30)).Key);
    }

    [Fact]
    public void Two_platforms_a_minute_apart_at_a_stop_on_no_route_are_two_trains() =>
        Assert.Equal(2, Tracker(Line).Update([.. At("1", "zz60"), .. At("2", "zz120")], Open, Noon).Count);
}
