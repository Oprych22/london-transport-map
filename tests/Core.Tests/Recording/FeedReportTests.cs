using System.Text;
using Transport.Core.Feeds;
using Transport.Core.Recording;

namespace Transport.Core.Tests.Recording;

public class FeedReportTests
{
    /// <summary>12:00 on a Tuesday, off peak. London is on UTC in January.</summary>
    static readonly DateTimeOffset Noon = Made.Noon, Peak = Noon.AddHours(-4), Night = Noon.AddHours(-10);

    static FeedReport Report() => new(new Dictionary<Mode, IReadOnlySet<string>>
    {
        [Mode.Dlr] = new HashSet<string> { "a", "b", "c", "d" }, [Mode.Tram] = new HashSet<string> { "t", "u" },
    }, id => id.TrimEnd('1', '2'), name => name is "Oval" or "Brixton");

    static Fetch Got(string source, DateTimeOffset at, long ms = 100, long kb = 1, int status = 200) => new(at, source, status, kb * 1000, kb * 10_000, ms, "f");
    static Fetch Failed(string source, DateTimeOffset at, int status = 0, long ms = 60_000) => new(at, source, status, null, null, ms, null);
    static Prediction Tube(string? vehicle, string stop, string? text = null, string? platform = "1", string? to = "z", int age = 0, double inSec = 60) =>
        Made.Row("victoria", Mode.Tube, vehicle, stop, inSec, to: to, asOf: Noon.AddSeconds(-age), text: text) with { Platform = platform };
    static ParseResult Rows(params Prediction[] rows) => new(rows, 0);
    static Prediction Bus(string plate) => Made.Row("9", Mode.Bus, plate, "s", 60);
    static GpsFix Fix(string? plate, int age) => new(plate, "9", 51.5, 0, Noon.AddSeconds(-age));
    static Check Of(FeedReport report, string name) => report.Checks().Single(c => c.Name == name);
    static Stream Text(string text) => new MemoryStream(Encoding.UTF8.GetBytes(text));

    [Fact]
    public void Spread_gives_the_value_that_a_share_of_all_values_does_not_pass()
    {
        var spread = new Spread();
        Assert.Null(spread.At(0.5));
        for (var i = 100; i >= 1; i--) spread.Add(i);
        Assert.Equal((50, 95, 99, 100), (spread.At(0.5), spread.At(0.95), spread.At(0.99), spread.At(1)));
        spread.Add(7, 900);
        Assert.Equal((7, 1000), (spread.At(0.5), spread.Count));
    }

    [Fact]
    public void Fetches_are_counted_by_source_with_the_failed_ones_and_the_longest_time_without_an_answer()
    {
        var report = Report();
        report.Fetched(Got("dlr", Noon, ms: 10, kb: 5));
        report.Fetched(Failed("dlr", Noon.AddSeconds(30), 503, ms: 20));
        report.Fetched(Got("dlr", Noon.AddSeconds(90), ms: 30, kb: 7));

        var source = report.Sources["dlr"];
        Assert.Equal((3, 1, 90.0), (source.Fetches, source.Failed, source.LongestGap.TotalSeconds));
        Assert.Equal((20, 7), (source.Ms.At(0.5), source.Kb.At(1))); // a failed fetch took time too, but has no size
    }

    [Theory]
    [InlineData(9_000, 9_900, true)]
    [InlineData(10_000, 100, false)]
    [InlineData(100, 10_000, false)]
    public void Countdown_at_peak_must_be_under_10_s_and_10_MB(long ms, long kb, bool passes)
    {
        var report = Report();
        report.Fetched(Got("countdown", Peak, ms, kb));
        report.Fetched(Got("countdown", Noon, 50_000, 50_000)); // off peak does not count
        Assert.Equal(passes, Of(report, "Bus response at peak").Passed);
    }

    [Fact]
    public void A_check_without_data_neither_passes_nor_fails()
    {
        var report = Report();
        report.Fetched(Got("countdown", Noon));
        Assert.All(report.Checks(), c => Assert.Null(c.Passed));
        Assert.Contains("no data", report.ToMarkdown());
    }

    [Fact]
    public void Peak_is_by_London_time_and_not_at_the_weekend()
    {
        var report = Report();
        report.Fetched(Got("countdown", new(2027, 7, 6, 6, 30, 0, TimeSpan.Zero), ms: 1)); // 07:30 in summer
        report.Fetched(Got("countdown", new(2027, 1, 5, 6, 30, 0, TimeSpan.Zero), ms: 20_000)); // 06:30 in winter
        report.Fetched(Got("countdown", new(2027, 1, 9, 8, 0, 0, TimeSpan.Zero), ms: 20_000)); // Saturday
        Assert.True(Of(report, "Bus response at peak").Passed);
    }

    [Fact]
    public void Age_is_from_when_the_feed_said_it_to_the_fetch_and_a_high_one_gives_the_new_limit()
    {
        var report = Report();
        report.Arrivals("tube", Noon, Rows([.. Enumerable.Range(0, 95).Select(_ => Tube("1", "a", age: 20)), .. Enumerable.Range(0, 5).Select(_ => Tube("1", "a", age: 130))]));
        report.Arrivals("tram", Noon, Rows(Made.Row("tram", Mode.Tram, "1", "t", 60, asOf: Noon.AddSeconds(-900)))); // the map takes trams from countdown

        Assert.Equal((20, 20, 130), (report.Ages["tube"].At(0.5), report.Ages["tube"].At(0.95), report.Ages["tube"].At(0.99)));
        var check = Of(report, "Prediction age");
        Assert.False(check.Passed);
        Assert.Contains("150 s", check.Otherwise);
    }

    [Fact]
    public void Tube_text_must_be_there_and_name_stations_we_know()
    {
        var report = Report();
        report.Arrivals("tube", Noon, Rows(Tube("1", "a", "At Platform"), Tube("2", "a", "Between Oval and Brixton"), Tube("3", "a", "Left Oval"),
            Tube("4", "a", "At Nowhere"), Tube("5", "a", "North of Oval"), Tube("6", "a")));

        Assert.Equal((6, 5, 3), (report.Texts.Rows, report.Texts.WithText, report.Texts.Understood));
        Assert.False(Of(report, "Tube location text").Passed);
        Assert.Equal(["At Nowhere", "North of Oval"], report.Texts.NotUnderstood.Keys.Order());
    }

    [Fact]
    public void Rows_without_a_vehicle_are_counted_by_source_and_mode()
    {
        var report = Report();
        report.Arrivals("tube", Noon, Rows(Tube(null, "a"), Tube("1", "a"), Tube("2", "a"), Tube("3", "a")));
        Assert.Equal((4, 1), report.WithoutVehicle[("tube", Mode.Tube)]);
    }

    [Fact]
    public void Stations_with_a_train_are_counted_by_day_only()
    {
        var report = Report();
        Prediction Dlr(string stop) => Made.Row("dlr", Mode.Dlr, null, stop, 60);
        report.Arrivals("dlr", Noon, Rows(Dlr("a"), Dlr("a1"), Dlr("b"), Dlr("c"), Dlr("elsewhere")));
        Assert.Equal(75, report.Stations[("dlr", Mode.Dlr)].At(0.5));
        Assert.False(Of(report, "DLR arrivals").Passed);
        for (var i = 0; i < 9; i++)
            report.Arrivals("dlr", Noon, Rows(Dlr("a"), Dlr("b"), Dlr("c"), Dlr("d2")));
        report.Arrivals("dlr", Night, Rows());
        Assert.Equal(10, report.Stations[("dlr", Mode.Dlr)].Count);
        Assert.True(Of(report, "DLR arrivals").Passed);
    }

    [Fact]
    public void No_trams_at_all_by_day_is_a_fail_and_not_missing_data()
    {
        var report = Report();
        report.Arrivals("countdown", Noon, Rows(Bus("A")));
        Assert.False(Of(report, "Tram arrivals").Passed);
        report.Arrivals("tram", Noon, Rows(Made.Row("tram", Mode.Tram, "1", "t", 60), Made.Row("tram", Mode.Tram, "1", "u", 60)));
        Assert.False(Of(report, "Tram arrivals").Passed); // the map takes trams from countdown
        Assert.Equal(100, report.Stations[("tram", Mode.Tram)].At(0.5));
    }

    [Fact]
    public void Countdown_and_unified_buses_are_compared_by_plate()
    {
        var report = Report();
        report.Buses(Rows(Bus("A"), Bus("A"), Bus("B"), Bus("C"), Made.Row("tram", Mode.Tram, "T", "t", 60)), Rows(Bus("b"), Bus("C"), Bus("D")));
        report.Buses(Rows(Bus("A")), Rows(Bus("A")));
        Assert.Equal(new Overlap(Pairs: 2, Both: 3, OnlyFirst: 1, OnlySecond: 1), report.BusFeeds);
    }

    [Fact]
    public void Gps_passes_when_four_plates_in_five_are_found_with_a_fresh_position()
    {
        var report = Report();
        report.Gps(Noon, Rows(Bus("AA 1"), Bus("B"), Bus("C"), Bus("D"), Bus("E")), [Fix("AA1", 10), Fix("B", 500), Fix("B", 20), Fix("C", 30), Fix("D", 40), Fix("PARKED", 9_999), Fix(null, 9_999)]);
        Assert.Equal((5, 4, 40), (report.GpsPlates, report.GpsMatched, report.GpsAges.At(1))); // the newest of two positions; parked buses do not count
        Assert.True(Of(report, "Bus GPS in BODS").Passed);

        report.Gps(Noon, Rows(Bus("A"), Bus("B")), [Fix("A", 121), Fix("B", 121)]);
        Assert.False(Of(report, "Bus GPS in BODS").Passed);
    }

    [Fact]
    public void Few_plates_found_fail_however_fresh()
    {
        var report = Report();
        report.Gps(Noon, Rows(Bus("A"), Bus("B")), [Fix("A", 1)]);
        Assert.False(Of(report, "Bus GPS in BODS").Passed);
    }

    [Fact]
    public void A_tube_number_is_shared_when_it_has_two_rows_at_one_platform_or_two_destinations()
    {
        var report = Report();
        report.Arrivals("tube", Noon, Rows(
            Tube("000", "a"), Tube("000", "a", inSec: 300), // two trains
            Tube("101", "a", to: "x"), Tube("101", "b", to: "y"), // two trains
            Tube("102", "a"), Tube("102", "b"), Tube("102", "b", platform: "2"), Tube("102", "c", to: null), // one
            Tube(null, "a"), Tube(null, "a")));
        report.Arrivals("tube", Noon, Rows(Tube("000", "a"), Tube("000", "b")));

        Assert.Equal((2, 1), report.Numbers["000"]);
        Assert.Equal((1, 1), report.Numbers["101"]);
        Assert.Equal((1, 0), report.Numbers["102"]);
    }

    [Fact]
    public void Tube_rows_by_mode_are_compared_with_those_by_line()
    {
        var report = Report();
        report.TubeTwice(Rows(Tube("1", "a"), Tube("1", "b")), Rows(Tube("1", "a"), Tube("1", "b"), Tube("2", "a")));
        Assert.Equal((1, 2, 3), (report.TubePairs, report.TubeByMode, report.TubeByLine));
        Assert.Contains("use the line URL", report.ToMarkdown());
    }

    static string Train(string status, string? estimated, string? scheduled, string field = "Arrival") =>
        "{" + string.Join(",", new[] { $"\"departureStatus\":\"{status}\"", estimated is null ? null : $"\"estimatedTimeOf{field}\":\"2027-01-05T{estimated}:00Z\"",
            scheduled is null ? null : $"\"scheduledTimeOf{field}\":\"2027-01-05T{scheduled}:00Z\"" }.OfType<string>()) + "}";

    [Fact]
    public void Live_times_are_counted_for_trains_due_within_15_minutes()
    {
        var report = Report();
        report.Departures("arrdep-x", Noon, Text($"[{string.Join(",",
            Train("OnTime", "12:05", "12:04"), Train("OnTime", "12:15", "12:14", "Departure"), Train("Delayed", null, "12:10"),
            Train("OnTime", null, "12:16"), Train("OnTime", null, "11:58"), // too late, and gone
            Train("Cancelled", null, "12:05"), Train("OnTime", null, null))}]"));

        Assert.Equal((3, 2), report.LiveTimes["arrdep-x"]);
        Assert.Equal((5, 1, 1), (report.Statuses["OnTime"], report.Statuses["Delayed"], report.Statuses["Cancelled"]));
        Assert.False(Of(report, "ArrivalDepartures").Passed);
    }

    [Fact]
    public void One_station_without_live_times_fails_the_check_for_all()
    {
        var report = Report();
        report.Departures("arrdep-x", Noon, Text($"[{Train("OnTime", "12:05", "12:04")},{Train("OnTime", "12:06", "12:04")},{Train("OnTime", "12:07", "12:04")},{Train("OnTime", "12:08", "12:04")},{Train("OnTime", "12:09", "12:04")}]"));
        Assert.True(Of(report, "ArrivalDepartures").Passed);
        report.Departures("arrdep-y", Noon, Text($"[{Train("OnTime", null, "12:04")}]"));
        Assert.False(Of(report, "ArrivalDepartures").Passed);
    }

    [Fact]
    public void Timing_source_of_the_real_bus_feed_is_hours_older_than_the_rows()
    {
        var report = Report();
        using var body = Fixture.Open("2026-12-25-closed/arr-bus.json");
        report.TimingSourceAges.Add(FeedReport.TimingSource(new(2026, 12, 25, 12, 30, 0, TimeSpan.Zero), body));
        Assert.True(report.TimingSourceAges.Count > 0);
        Assert.True(report.TimingSourceAges.At(0.5) > 3600);
    }

    [Fact]
    public void The_report_says_what_was_measured_and_what_follows_from_a_fail()
    {
        var report = Report();
        report.Fetched(Got("dlr", Noon));
        report.Arrivals("dlr", Noon, Rows(Made.Row("dlr", Mode.Dlr, null, "a", 60)));
        var text = report.ToMarkdown();
        Assert.Contains("| 2. DLR arrivals | FAIL | 25% of 4 stations (median); 90% or more in 0 of 1 answers |", text);
        Assert.Contains("stage 3", text);
        Assert.Contains("| dlr | 1 | 0 |", text);
    }

    static Stream Live(int trains) => Text($"[{string.Join(",", Enumerable.Repeat(Train("OnTime", "12:05", "12:04"), trains))}]");

    [Fact]
    public void A_station_that_never_answers_or_answers_nothing_keeps_the_departures_check_open()
    {
        var report = Report();
        foreach (var name in new[] { "arrdep-x", "arrdep-y" }) report.Fetched(Got(name, Noon));
        report.Departures("arrdep-x", Noon, Live(5));
        report.Departures("arrdep-y", Noon, Text("[]"));
        Assert.Null(Of(report, "ArrivalDepartures").Passed);
        report.Departures("arrdep-y", Noon, Live(5));
        Assert.True(Of(report, "ArrivalDepartures").Passed);
        report.Fetched(Failed("arrdep-z", Noon, 404));
        Assert.Null(Of(report, "ArrivalDepartures").Passed);
        Assert.Contains("| 5. ArrivalDepartures | unclear | arrdep-x 100.0%; arrdep-y 100.0%; arrdep-z - |", report.ToMarkdown());
    }

    [Fact]
    public void A_delayed_train_past_its_time_without_a_live_one_is_due_and_not_gone()
    {
        var report = Report();
        report.Departures("arrdep-x", Noon, Text($"[{Train("Delayed", null, "11:58")},{Train("Delayed", null, "11:20")},{Train("OnTime", null, "11:58")},{Train("OnTime", "12:05", "12:04")}]"));
        Assert.Equal((2, 1), report.LiveTimes["arrdep-x"]);
        Assert.Equal(2, report.LeftOutAsPast);
    }

    [Fact]
    public void A_train_that_has_arrived_counts_by_its_departure()
    {
        var report = Report();
        report.Departures("arrdep-x", Noon, Text("""[{"departureStatus":"OnTime","estimatedTimeOfArrival":"2027-01-05T11:54:00Z","estimatedTimeOfDeparture":"2027-01-05T12:04:00Z"}]"""));
        Assert.Equal((1, 1), report.LiveTimes["arrdep-x"]);
    }

    [Fact]
    public void Prediction_age_needs_the_tube_and_the_dlr()
    {
        var report = Report();
        report.Arrivals("countdown", Noon, Rows(Bus("A")));
        Assert.Null(Of(report, "Prediction age").Passed);
        report.Arrivals("tube", Noon, Rows(Tube("1", "a", age: 20)));
        Assert.Null(Of(report, "Prediction age").Passed);
        report.Arrivals("dlr", Noon, Rows(Made.Row("dlr", Mode.Dlr, null, "a", 60)));
        Assert.True(Of(report, "Prediction age").Passed);
    }

    [Fact]
    public void Quick_failures_at_peak_are_not_quick_answers()
    {
        var report = Report();
        for (var i = 0; i < 9; i++) report.Fetched(Got("countdown", Peak));
        report.Fetched(Failed("countdown", Peak, 503, ms: 5));
        var check = Of(report, "Bus response at peak");
        Assert.False(check.Passed);
        Assert.Contains("1 of 10 failed", check.Measured);
    }

    [Fact]
    public void A_source_that_mostly_fails_cannot_pass_a_check()
    {
        var report = Report();
        report.Fetched(Got("countdown", Noon));
        report.Fetched(Got("bods", Noon));
        report.Gps(Noon, Rows(Bus("A")), [Fix("A", 1)]);
        Assert.True(Of(report, "Bus GPS in BODS").Passed);
        report.Fetched(Failed("bods", Noon));
        report.Fetched(Failed("bods", Noon));
        Assert.Null(Of(report, "Bus GPS in BODS").Passed);
    }

    [Fact]
    public void Stations_missing_for_part_of_the_day_keep_the_check_open_and_are_named()
    {
        var report = Report();
        ParseResult Trams(params string[] stops) => Rows([.. stops.Select(s => Made.Row("tram", Mode.Tram, "1", s, 60))]);
        report.Arrivals("countdown", Noon, Trams("t", "u"));
        report.Arrivals("countdown", Noon, Trams("t", "u"));
        report.Arrivals("countdown", Noon, Trams("t"));
        var check = Of(report, "Tram arrivals");
        Assert.Null(check.Passed);
        Assert.Contains("2 of 3 answers", check.Measured);
        report.Arrivals("countdown", Noon, Trams("t"));
        Assert.Contains("- countdown, Tram: u (2 of 4)", report.ToMarkdown());
    }

    [Fact]
    public void Lines_without_a_good_service_are_named()
    {
        var report = Report();
        report.LineStatuses(new Dictionary<string, LineStatus> { ["dlr"] = new("dlr", Mode.Dlr, [5], "Part Closure"), ["tram"] = new("tram", Mode.Tram, [10], "Good Service") });
        Assert.Contains("- dlr: Part Closure, in 1 of 1 answers", report.ToMarkdown());
        Assert.DoesNotContain("- tram:", report.ToMarkdown());
    }

    [Fact]
    public void The_time_covered_is_given_and_a_feed_that_died_has_a_gap_until_the_end()
    {
        var report = Report();
        report.Fetched(Got("bods", Noon));
        report.Fetched(Got("tube", Noon.AddHours(1)));
        var text = report.ToMarkdown();
        Assert.Contains("From 2027-01-05 12:00 to 2027-01-05 13:00 UTC", text);
        Assert.Contains("| bods | 1 | 0 | 3600 s |", text);
    }

    [Fact]
    public void Trains_in_a_siding_or_depot_do_not_count_against_the_location_text()
    {
        var report = Report();
        report.Arrivals("tube", Noon, Rows(Tube("1", "a", "At Platform"), Tube("2", "a", "Queen's Park North Sidings")));
        Assert.Equal((1, 1, 1), (report.Texts.Rows, report.Texts.Understood, report.Texts.OffTheLine));
    }

    [Fact]
    public void One_short_answer_of_the_tube_by_mode_shows()
    {
        var report = Report();
        var row = Tube("1", "a");
        report.TubeTwice(Rows(row, row, row, row), Rows(row, row, row, row));
        report.TubeTwice(Rows(row), Rows(row, row, row, row));
        Assert.Contains("lowest 25.0%", report.ToMarkdown());
    }

    [Theory]
    [InlineData("arrdep-mildmay-910GHGHI", "arrdep-mildmay")]
    [InlineData("arrdep-windrush-9100NWCRELL1", "arrdep-windrush")]
    [InlineData("arrdep-whitechapel-elizabeth", "arrdep-whitechapel-elizabeth")] // the three stations of the first recordings
    [InlineData("arrdep-highbury-mildmay-windrush", "arrdep-highbury-mildmay-windrush")]
    [InlineData("tube-by-line", "tube-by-line")]
    public void The_stations_of_one_line_are_judged_together(string source, string judged) => Assert.Equal(judged, FeedReport.ByLine(source));
}
