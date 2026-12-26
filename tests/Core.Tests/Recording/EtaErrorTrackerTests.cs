using Transport.Core.Recording;
using Transport.Core.Tracking;

namespace Transport.Core.Tests.Recording;

public class EtaErrorTrackerTests
{
    readonly EtaErrorTracker tracker = new((mode, line) => mode != Mode.Bus || line == "9", id => id == "b" ? "Oval" : id);
    readonly List<EtaVisit> visits = [];
    Mode mode = Mode.Bus;
    string line = "9";

    /// <summary>One answer of the feed at this second: the vehicle with its calls, in seconds after noon, and another one that is always there.</summary>
    void Say(int sec, (string Stop, double At)[] calls, string? text = null, LinkQuality link = LinkQuality.ById, string? direction = "outbound", int trip = 0)
    {
        var at = Made.Noon.AddSeconds(sec);
        var vehicles = new List<TrackedVehicle> { Of("other", [Made.Row(line, mode, "other", "q", 3000, asOf: at)], at, LinkQuality.ById, 0) };
        if (calls.Length > 0) vehicles.Add(Of("one", [.. calls.Select(c => Made.Row(line, mode, "one", c.Stop, c.At - sec, direction, asOf: at, text: text))], at, link, trip));
        visits.AddRange(tracker.Observe(vehicles, at));
    }

    static TrackedVehicle Of(string key, List<Core.Feeds.Prediction> rows, DateTimeOffset at, LinkQuality link, int trip) =>
        new(key, trip, null, rows, [], new Dictionary<string, DateTimeOffset>(), link, at);

    /// <summary>An answer every 30 s from the first second to the last.</summary>
    void SayUntil(int from, int to, Func<int, (string, double)[]> calls)
    {
        for (var sec = from; sec <= to; sec += 30) Say(sec, calls(sec));
    }

    [Fact]
    public void Compares_what_was_said_10_5_and_2_minutes_out_with_when_the_row_ran_out()
    {
        // Said to come at 720 until 500, then at 660. Last there at 660, gone at 690: it came at about 675.
        SayUntil(0, 660, sec => [("b", sec < 500 ? 720 : 660), ("c", 900)]);
        SayUntil(690, 780, _ => [("c", 900)]);

        var visit = Assert.Single(visits);
        Assert.Equal((Mode.Bus, "9", EtaOutcome.Measured), (visit.Mode, visit.LineId, visit.Outcome));
        Assert.Equal([(10, 600, -45), (5, 300, -45), (2, 120, 15)], visit.Samples.Select(s => (s.MinutesOut, s.LeadSec, s.ErrorSec)));
        Assert.All(visit.Samples, s => Assert.Equal(("b", 30, ArrivalEvidence.PredictionRanOut), (s.StopId, s.UncertaintySec, s.Evidence)));
    }

    [Fact]
    public void Takes_no_sample_for_a_distance_that_was_never_seen()
    {
        SayUntil(0, 180, _ => [("b", 180), ("c", 900)]); // first seen 3 minutes out
        SayUntil(210, 300, _ => [("c", 900)]);
        Assert.Equal([2], Assert.Single(visits).Samples.Select(s => s.MinutesOut));
    }

    [Fact]
    public void A_vehicle_that_vanishes_6_minutes_out_is_counted_and_gives_no_sample()
    {
        SayUntil(0, 240, _ => [("b", 600)]);
        SayUntil(270, 360, _ => []);
        var visit = Assert.Single(visits);
        Assert.Equal(EtaOutcome.Vanished, visit.Outcome);
        Assert.Empty(visit.Samples);
    }

    [Fact]
    public void A_bus_that_passes_well_before_its_time_and_goes_on_is_an_early_arrival()
    {
        SayUntil(0, 570, _ => [("b", 700), ("c", 900)]);
        SayUntil(600, 690, _ => [("c", 790)]);
        var visit = Assert.Single(visits);
        Assert.Equal((EtaOutcome.Measured, -115), (visit.Outcome, visit.Samples[0].ErrorSec)); // 585, said 700
        Assert.Equal(ArrivalEvidence.PassedEarly, visit.Samples[0].Evidence);
    }

    [Theory]
    [InlineData(355, EtaOutcome.Measured)] // 55 s after it was found gone
    [InlineData(365, EtaOutcome.Vanished)]
    public void A_bus_that_is_gone_altogether_came_only_if_it_was_nearly_due(int due, EtaOutcome outcome)
    {
        SayUntil(0, 270, _ => [("b", due), ("c", 900)]);
        SayUntil(300, 390, _ => []);
        Assert.Equal(outcome, visits[0].Outcome);
    }

    [Theory]
    [InlineData(420, EtaOutcome.Measured)] // two minutes
    [InlineData(421, EtaOutcome.Unsure)]
    public void An_arrival_is_known_only_when_the_answers_around_it_are_two_minutes_apart_at_most(int next, EtaOutcome outcome)
    {
        SayUntil(0, 300, _ => [("b", 310), ("c", 900)]);
        Say(next, [("c", 900)]);
        Say(next + 90, [("c", 900)]);
        Assert.Equal(outcome, Assert.Single(visits).Outcome);
    }

    [Fact]
    public void A_leap_over_a_distance_counts_as_what_was_last_said_before_it()
    {
        // 6 minutes, and 30 s later 3 min 20 s: who read "6 min" was misled.
        SayUntil(0, 240, _ => [("b", 600), ("c", 900)]);
        SayUntil(270, 450, _ => [("b", 470), ("c", 770)]);
        SayUntil(480, 570, _ => [("c", 770)]);
        Assert.Equal([(10, 600, -135), (5, 360, -135), (2, 140, -5)], visits[0].Samples.Select(s => (s.MinutesOut, s.LeadSec, s.ErrorSec)));
    }

    [Fact]
    public void Held_at_five_minutes_counts_as_the_first_time_that_was_said()
    {
        SayUntil(0, 120, _ => [("b", 425), ("c", 2000)]);
        for (var sec = 150; sec <= 300; sec += 30) Say(sec, [("b", sec + 299), ("c", 2000)]);
        SayUntil(330, 570, _ => [("b", 590), ("c", 2000)]);
        SayUntil(600, 690, _ => [("c", 2000)]);
        Assert.Equal((305, 160), visits[0].Samples.Where(s => s.MinutesOut == 5).Select(s => (s.LeadSec, s.ErrorSec)).Single());
    }

    [Fact]
    public void What_was_said_before_a_long_silence_is_no_sample()
    {
        SayUntil(0, 30, _ => [("b", 700), ("c", 900)]);
        SayUntil(480, 690, _ => [("b", 700), ("c", 900)]); // by then the verdict was "not sure"
        SayUntil(720, 810, _ => [("c", 900)]);
        Assert.Equal([2], visits[0].Samples.Select(s => s.MinutesOut));
    }

    [Fact]
    public void Rows_of_one_answer_may_differ_in_age_by_some_seconds()
    {
        for (var sec = 0; sec <= 420; sec += 30)
        {
            var at = Made.Noon.AddSeconds(sec);
            var rows = new List<Core.Feeds.Prediction> { Made.Row("9", Mode.Bus, "one", "c", 900 - sec, asOf: at) };
            if (sec <= 300) rows.Insert(0, Made.Row("9", Mode.Bus, "one", "b", 312 - sec, asOf: at.AddSeconds(-12)));
            visits.AddRange(tracker.Observe([Of("one", rows, at, LinkQuality.ById, 0)], at));
        }
        var sample = Assert.Single(visits).Samples[0];
        Assert.Equal((9, 42), (sample.ErrorSec, sample.UncertaintySec)); // between 288 and 330, said 300
    }

    [Theory]
    [InlineData("countdown", 15, 308)] // one time for the whole answer: gone from the next one is gone, so it came between 300 and 315
    [InlineData("unified-bus", 30, 315)] // each row has its own time, some seconds apart: only an answer over 20 s newer tells
    public void A_feed_with_one_time_for_the_whole_answer_has_the_arrival_between_two_answers(string source, int knownTo, int came)
    {
        for (var sec = 0; sec <= 420; sec += 15)
        {
            var at = Made.Noon.AddSeconds(sec);
            var rows = new List<Core.Feeds.Prediction> { Made.Row("9", Mode.Bus, "one", "c", 900 - sec, asOf: at) with { Source = source } };
            if (sec <= 300) rows.Insert(0, Made.Row("9", Mode.Bus, "one", "b", 300 - sec, asOf: at) with { Source = source });
            visits.AddRange(tracker.Observe([Of("one", rows, at, LinkQuality.ById, 0)], at));
        }
        var sample = Assert.Single(visits).Samples[0];
        Assert.Equal((came - 300, knownTo), (sample.ErrorSec, sample.UncertaintySec));
    }

    [Fact]
    public void A_line_without_news_waits_while_another_line_has_some_but_buses_come_all_at_once()
    {
        visits.Clear();
        foreach (var (kind, own, other, ends) in new[] { (Mode.Tube, "victoria", "central", 0), (Mode.Bus, "9", "10", 1) })
        {
            var some = new List<EtaVisit>();
            var fresh = new EtaErrorTracker((_, _) => true);
            for (var sec = 0; sec <= 420; sec += 30)
            {
                var at = Made.Noon.AddSeconds(sec);
                List<TrackedVehicle> vehicles = [Of("other", [Made.Row(other, kind, "other", "q", 3000, asOf: at)], at, LinkQuality.ById, 0)];
                if (sec <= 300) vehicles.Add(Of("one", [Made.Row(own, kind, "one", "b", 300 - sec, asOf: at)], at, LinkQuality.ById, 0));
                some.AddRange(fresh.Observe(vehicles, at));
            }
            Assert.Equal(ends, some.Count);
        }
    }

    [Fact]
    public void The_last_stop_is_not_measured_as_nobody_gets_on_there()
    {
        var route = Made.Route("9/outbound/0", Mode.Bus, "a0 b1 c2");
        for (var sec = 0; sec <= 720; sec += 30)
        {
            var at = Made.Noon.AddSeconds(sec);
            List<TrackedVehicle> vehicles = [Of("other", [Made.Row("9", Mode.Bus, "other", "q", 3000, asOf: at)], at, LinkQuality.ById, 0)];
            var calls = new[] { (Stop: "b", Place: 1, At: 300), (Stop: "c", Place: 2, At: 600) }.Where(c => c.At >= sec).ToList();
            if (calls.Count > 0) vehicles.Add(new("one", 0, route, [.. calls.Select(c => Made.Row("9", Mode.Bus, "one", c.Stop, c.At - sec, asOf: at))], [.. calls.Select(c => c.Place)], new Dictionary<string, DateTimeOffset>(), LinkQuality.ById, at));
            visits.AddRange(tracker.Observe(vehicles, at));
        }
        Assert.Equal(["b"], visits.SelectMany(v => v.Samples).Select(s => s.StopId).Distinct());
        Assert.Single(visits);
    }

    [Fact]
    public void A_row_left_out_of_one_answer_is_no_arrival()
    {
        SayUntil(0, 540, _ => [("b", 600), ("c", 900)]);
        Say(570, [("c", 900)]);
        SayUntil(600, 720, _ => [("b", 720), ("c", 900)]);
        SayUntil(750, 840, _ => [("c", 900)]);
        Assert.Equal(135, Assert.Single(visits).Samples[0].ErrorSec); // 735, said 600
    }

    [Fact]
    public void Seen_at_the_platform_wins_over_the_row_running_out()
    {
        (mode, line) = (Mode.Tube, "victoria");
        SayUntil(0, 270, _ => [("b", 300), ("c", 500)]);
        Say(300, [("b", 300), ("c", 500)], "At Platform");
        Say(330, [("b", 330), ("c", 500)], "At Platform"); // stands there for a while
        SayUntil(360, 450, _ => [("c", 500)]);
        var sample = Assert.Single(visits).Samples[0];
        Assert.Equal((-15, 30, ArrivalEvidence.AtPlatform), (sample.ErrorSec, sample.UncertaintySec, sample.Evidence));
    }

    [Fact]
    public void A_platform_named_in_words_counts_for_that_stop_only()
    {
        (mode, line) = (Mode.Tube, "victoria");
        SayUntil(0, 90, _ => [("b", 300), ("c", 500)]);
        Say(120, [("b", 240), ("c", 440)], "At Stockwell Platform 1");
        Assert.Empty(visits);
        Say(150, [("b", 240), ("c", 440)], "At Oval Platform 2");
        Assert.Equal((ArrivalEvidence.AtPlatform, -165), (visits.Single().Samples[0].Evidence, visits.Single().Samples[0].ErrorSec)); // two minutes early, and that counts
    }

    [Fact]
    public void A_train_back_at_the_platform_after_more_than_two_minutes_off_the_list_is_unsure()
    {
        (mode, line) = (Mode.Tube, "victoria");
        Say(0, [("b", 300), ("c", 500)]);
        Say(30, [("b", 300), ("c", 500)]);
        Say(100, [("c", 500)]);
        Say(180, [("b", 180), ("c", 500)], "At Oval Platform 2");
        Assert.Equal((EtaOutcome.Unsure, 0), (Assert.Single(visits).Outcome, visits[0].Samples.Count));
    }

    [Fact]
    public void At_platform_says_nothing_about_a_stop_that_is_still_minutes_away()
    {
        (mode, line) = (Mode.Tube, "victoria");
        SayUntil(0, 90, _ => [("b", 300)]);
        Say(120, [("b", 300)], "At Platform"); // at the one before, whose row is gone
        Assert.Empty(visits);
    }

    [Fact]
    public void An_arrival_during_a_gap_in_the_answers_is_unsure()
    {
        SayUntil(0, 240, _ => [("b", 300), ("c", 900)]);
        SayUntil(600, 690, _ => [("c", 900)]);
        Assert.Equal((EtaOutcome.Unsure, 0), (Assert.Single(visits).Outcome, visits[0].Samples.Count));
    }

    [Fact]
    public void While_the_feed_says_nothing_new_nothing_arrives()
    {
        SayUntil(0, 300, _ => [("b", 300)]);
        for (var sec = 315; sec < 900; sec += 15) visits.AddRange(tracker.Observe([], Made.Noon.AddSeconds(sec)));
        Assert.Empty(visits);
        visits.AddRange(tracker.Observe([], Made.Noon.AddHours(1)));
        Assert.Equal(EtaOutcome.Unsure, Assert.Single(visits).Outcome); // given up, or it would be remembered for ever
    }

    [Fact]
    public void A_vehicle_with_an_ambiguous_link_is_left_out_as_unsure()
    {
        (mode, line) = (Mode.Dlr, "dlr");
        SayUntil(0, 150, _ => [("b", 300)]);
        Say(180, [("b", 300)], link: LinkQuality.Ambiguous);
        SayUntil(210, 300, _ => [("b", 300)]);
        SayUntil(330, 420, _ => []);
        Assert.Equal((EtaOutcome.Unsure, 0), (Assert.Single(visits).Outcome, visits[0].Samples.Count));
    }

    [Fact]
    public void Another_route_for_the_same_run_does_not_end_the_visit()
    {
        SayUntil(0, 150, _ => [("b", 300)]);
        for (var sec = 180; sec <= 300; sec += 30) Say(sec, [("b", 300)], trip: 1);
        SayUntil(330, 420, _ => []);
        Assert.Equal([5, 2], Assert.Single(visits).Samples.Select(s => s.MinutesOut));
    }

    [Fact]
    public void A_train_that_comes_back_through_the_station_is_a_second_visit()
    {
        (mode, line) = (Mode.Tube, "victoria");
        SayUntil(0, 120, _ => [("b", 120), ("z", 180)]);
        SayUntil(150, 180, _ => [("z", 180)]);
        for (var sec = 210; sec <= 420; sec += 30) Say(sec, [("b", 420)], direction: "inbound");
        for (var sec = 450; sec <= 540; sec += 30) Say(sec, []);
        Assert.Equal([15, 15], visits.Where(v => v.Samples.Any(s => s.StopId == "b")).Select(v => v.Samples.Single(s => s.MinutesOut == 2).ErrorSec));
    }

    [Fact]
    public void A_stop_listed_twice_is_measured_only_once_it_is_clear_which_call_is_meant()
    {
        SayUntil(0, 300, _ => [("b", 300), ("c", 600), ("b", 900)]);
        SayUntil(330, 900, sec => [.. new (string, double)[] { ("c", 600), ("b", 900) }.Where(c => c.Item2 >= sec)]);
        SayUntil(930, 1020, _ => []);
        Assert.Equal([15], visits.Where(v => v.Samples.Any(s => s.StopId == "b")).Select(v => v.Samples[0].ErrorSec));
    }

    [Fact]
    public void A_row_the_tracker_kept_from_an_earlier_answer_is_not_news()
    {
        // As the tracker does for a stop the feed leaves out: the old row goes on in the list.
        SayUntil(0, 300, _ => [("b", 300), ("c", 900)]);
        var kept = Made.Row("9", Mode.Bus, "one", "b", 0, asOf: Made.Noon.AddSeconds(300));
        for (var sec = 330; sec <= 420; sec += 30)
        {
            var at = Made.Noon.AddSeconds(sec);
            visits.AddRange(tracker.Observe([Of("one", [kept, Made.Row("9", Mode.Bus, "one", "c", 900 - sec, asOf: at)], at, LinkQuality.ById, 0)], at));
        }
        Assert.Equal(15, Assert.Single(visits).Samples[0].ErrorSec);
    }

    static readonly Core.Network.Route Road = Made.Route("9/outbound/0", Mode.Bus, "a0 b3 c6");

    /// <summary>As Say, for a bus on Road that last reported at this second, this many metres along.</summary>
    void SayAt(int sec, (string Stop, double At)[] calls, int reported, double metres, bool offRoute = false)
    {
        var at = Made.Noon.AddSeconds(sec);
        var vehicles = new List<TrackedVehicle> { Of("other", [Made.Row("9", Mode.Bus, "other", "q", 3000, asOf: at)], at, LinkQuality.ById, 0) };
        if (calls.Length > 0) vehicles.Add(Of("one", [.. calls.Select(c => Made.Row("9", Mode.Bus, "one", c.Stop, c.At - sec, asOf: at))], at, LinkQuality.ById, 0));
        var gps = new GpsPlace(Made.Noon.AddSeconds(reported), metres, offRoute ? new LatLon(0, 0) : null, true);
        visits.AddRange(tracker.Observe(vehicles, at, [new("one", 0, Road, [], [], new Dictionary<string, DateTimeOffset>(), LinkQuality.ById, at, Gps: gps)]));
    }

    [Fact]
    public void A_bus_measured_before_the_stop_and_then_past_it_came_in_between()
    {
        // 10 m/s: at the stop, 3,000 m along, at second 300. The list has it until 330.
        for (var sec = 0; sec <= 330; sec += 30) SayAt(sec, [("b", 340), ("c", 900)], sec - 10, 10 * (sec - 10));
        for (var sec = 360; sec <= 480; sec += 30) SayAt(sec, [("c", 900)], sec - 10, 10 * (sec - 10));
        var visit = Assert.Single(visits);
        Assert.Equal(EtaOutcome.Measured, visit.Outcome);
        Assert.Equal([(5, -40, 30, ArrivalEvidence.Gps), (2, -40, 30, ArrivalEvidence.Gps)], visit.Samples.Select(s => (s.MinutesOut, s.ErrorSec, s.UncertaintySec, s.Evidence)));
    }

    [Fact]
    public void A_bus_standing_at_the_stop_has_come_when_it_got_there_and_not_when_it_left()
    {
        for (var sec = 0; sec <= 420; sec += 30) SayAt(sec, [("b", Math.Max(310, sec)), ("c", 900)], sec, Math.Min(10 * sec, 2990));
        for (var sec = 450; sec <= 570; sec += 30) SayAt(sec, [("c", 900)], sec, 3000 + 10 * (sec - 420));
        Assert.Equal(-10, Assert.Single(visits).Samples[0].ErrorSec); // 300, said 310
    }

    [Fact]
    public void A_bus_that_left_the_list_while_measured_short_of_the_stop_has_not_come_yet()
    {
        SayAt(0, [("b", 300), ("c", 900)], 0, 0);
        for (var sec = 30; sec <= 300; sec += 30) SayAt(sec, [("b", 300), ("c", 900)], sec, 5 * sec);
        for (var sec = 330; sec <= 570; sec += 30) SayAt(sec, [("c", 900)], sec, 5 * sec);
        Assert.Empty(visits);
        for (var sec = 600; sec <= 720; sec += 30) SayAt(sec, [("c", 900)], sec, 5 * sec);
        var visit = Assert.Single(visits);
        Assert.Equal((EtaOutcome.Measured, 300, ArrivalEvidence.Gps), (visit.Outcome, visit.Samples[0].ErrorSec, visit.Samples[0].Evidence)); // 600, said 300
    }

    [Fact]
    public void A_bus_that_vanishes_from_the_list_but_is_measured_at_the_stop_did_come()
    {
        for (var sec = 0; sec <= 180; sec += 30) SayAt(sec, [("b", 600)], sec, 5 * sec);
        for (var sec = 210; sec <= 660; sec += 30) SayAt(sec, [], sec, 5 * sec);
        var visit = Assert.Single(visits);
        Assert.Equal((EtaOutcome.Measured, 0), (visit.Outcome, visit.Samples[0].ErrorSec));
    }

    [Fact]
    public void A_bus_last_measured_short_of_the_stop_after_it_left_the_list_came_nobody_knows_when()
    {
        for (var sec = 0; sec <= 300; sec += 30) SayAt(sec, [("b", 300), ("c", 900)], sec, 5 * sec);
        for (var sec = 330; sec <= 390; sec += 30) SayAt(sec, [("c", 900)], sec, 5 * sec);
        SayUntil(420, 600, _ => [("c", 900)]); // no positions any more
        Assert.Equal((EtaOutcome.Unsure, 0), (Assert.Single(visits).Outcome, visits[0].Samples.Count));
    }

    [Fact]
    public void What_was_said_after_the_bus_had_come_is_no_sample_and_what_was_said_before_still_is()
    {
        // At the stop at 315, reported at 330; the feed goes on saying three minutes.
        for (var sec = 0; sec <= 270; sec += 30) SayAt(sec, [("b", sec + 180), ("c", 900)], sec, 10 * sec);
        SayAt(315, [("b", 495), ("c", 900)], 300, 2960);
        SayAt(330, [("b", 510), ("c", 900)], 330, 3040);
        SayAt(360, [("b", 540), ("c", 900)], 360, 3400);
        for (var sec = 390; sec <= 510; sec += 30) SayAt(sec, [("c", 900)], sec, 10 * sec);
        var sample = Assert.Single(Assert.Single(visits).Samples);
        Assert.Equal((2, 180, -180), (sample.MinutesOut, sample.LeadSec, sample.ErrorSec)); // 315, when 495 was said
    }

    [Theory]
    [InlineData(false, 120, ArrivalEvidence.Gps)]
    [InlineData(false, 121, ArrivalEvidence.PredictionRanOut)] // too far apart to say
    [InlineData(true, 60, ArrivalEvidence.PredictionRanOut)] // it had left its route: it may not have passed the stop
    public void Positions_far_apart_or_with_a_detour_between_say_nothing(bool detour, int apart, ArrivalEvidence evidence)
    {
        var (before, after) = (320 - apart / 2, 320 - apart / 2 + apart);
        for (var sec = 0; sec <= 300; sec += 30) SayAt(sec, [("b", 310), ("c", 900)], Math.Min(sec, before), 5 * Math.Min(sec, before));
        if (detour) SayAt(310, [("b", 310), ("c", 900)], 310, 0, offRoute: true);
        for (var sec = 330; sec <= 540; sec += 30)
            if (sec < after) SayAt(sec, [("c", 900)], detour ? 310 : before, detour ? 0 : 5 * before, detour);
            else SayAt(sec, [("c", 900)], after, 3500);
        Assert.Equal(evidence, Assert.Single(visits).Samples[0].Evidence);
    }

    [Fact]
    public void A_bus_that_begins_the_route_again_has_not_passed_the_stops_in_between()
    {
        for (var sec = 0; sec <= 60; sec += 30) SayAt(sec, [("b", 600), ("c", 900)], sec, 5000);
        for (var sec = 90; sec <= 540; sec += 30) SayAt(sec, [("b", 600), ("c", 900)], sec, 5 * (sec - 90));
        Assert.Empty(visits);
    }

    [Fact]
    public void A_leap_no_bus_can_make_is_no_arrival_at_the_stops_it_skips()
    {
        // At 90 its position is taken for the way back along the same road. It comes at 600.
        for (var sec = 0; sec <= 660; sec += 30) SayAt(sec, [("b", 600), ("c", 900)], sec, sec == 90 ? 5000 : 5 * sec);
        var visit = Assert.Single(visits);
        Assert.Equal((0, ArrivalEvidence.Gps), (visit.Samples[0].ErrorSec, visit.Samples[0].Evidence));
    }

    [Fact]
    public void A_dropped_bus_is_waited_for_as_long_as_its_next_position_can_still_tell()
    {
        // 300 m short at 285, off the list at 330, and the next position, 115 s later, reaches us at 430.
        for (var sec = 0; sec <= 300; sec += 30) SayAt(sec, [("b", 300), ("c", 900)], Math.Min(sec, 285), sec < 285 ? 9 * sec : 2700);
        for (var sec = 330; sec <= 420; sec += 30) SayAt(sec, [("c", 900)], 285, 2700);
        Assert.Empty(visits);
        SayAt(430, [("c", 900)], 400, 3300);
        Assert.Equal(ArrivalEvidence.Gps, Assert.Single(visits).Samples[0].Evidence);
    }

    [Fact]
    public void A_bus_route_that_is_not_measured_gives_nothing()
    {
        line = "10";
        SayUntil(0, 300, _ => [("b", 300)]);
        SayUntil(330, 420, _ => []);
        Assert.Empty(visits);
    }

    [Theory]
    // Said 5 min 20 s, so 5: with 2 to spare you are told to be there 3 minutes from then.
    [InlineData(320, -139, 2, false)]
    [InlineData(320, -141, 2, true)]
    [InlineData(320, -141, 3, false)]
    [InlineData(300, -121, 2, true)]
    [InlineData(300, 60, 0, false)]
    [InlineData(300, -300, 5, null)] // never says "leave in" with this little time
    [InlineData(299, -300, 4, null)] // that is 4 minutes on the screen
    [InlineData(300, -300, 1, true, Mode.Tube)] // 3 minutes to the platform leave 1
    [InlineData(300, -300, 2, null, Mode.Tube)]
    [InlineData(300, -300, 3, true, Mode.Tram)]
    [InlineData(300, -300, 4, null, Mode.Tram)]
    public void Would_have_missed_it_when_it_came_earlier_than_the_verdict_allowed(int leadSec, int errorSec, int marginMin, bool? missed, Mode mode = Mode.Bus) =>
        Assert.Equal(missed, new EtaSample(mode, "9", "b", 5, leadSec, errorSec, 30, ArrivalEvidence.PredictionRanOut).Missed(marginMin));
}
