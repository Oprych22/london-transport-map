using Transport.Core.Board;
using Transport.Core.Feeds;
using static Transport.Core.Tests.Made;

namespace Transport.Core.Tests.Board;

public class DepartureFilterTests
{
    static readonly Dictionary<string, LineStatus> Open = new[] { "victoria", "bakerloo", "northern" }.ToDictionary(l => l, l => Status(l, Mode.Tube, 10));

    static Stop Stop(string id, Mode mode = Mode.Tube) => new(id, id, null, mode, 0, 0, "group");

    static LineStatus Status(string line, Mode mode, int severity) => new(line, mode, [severity], "");

    static StopBoard For(IReadOnlyList<Stop> group, IEnumerable<Prediction> rows, IReadOnlyDictionary<string, LineStatus>? statuses = null,
        Func<string, string, string, bool>? isLastStop = null, DateTimeOffset? now = null, string[]? lines = null) =>
        DepartureFilter.For(group, (lines ?? []).ToHashSet(), rows, statuses ?? Open, isLastStop ?? ((_, _, _) => false), now ?? Noon);

    static Prediction Tube(double inSec, string? vehicle = "1", string? to = "far", string line = "victoria", DateTimeOffset? asOf = null, string? text = null) =>
        Row(line, Mode.Tube, vehicle, "b", inSec, to: to, asOf: asOf, text: text);

    [Fact]
    public void Closed_day_offers_no_tube_or_tram()
    {
        var rows = CountdownParser.Parse(Fixture.Open("2026-12-25-closed/countdown-all.txt")).Rows
            .Concat(UnifiedArrivalsParser.Parse(Fixture.Open("2026-12-25-closed/arr-tube.json")).Rows).Where(r => r.Mode is Mode.Tube or Mode.Tram).ToList();
        var statuses = LineStatusParser.Parse(Fixture.Open("2026-12-25-closed/line-status.json"));
        var now = rows.Min(r => r.AsOf);
        var stops = rows.Select(r => (r.StopId, r.Mode)).Distinct().ToList();

        Assert.Contains(stops, s => s.Mode == Mode.Tube);
        Assert.Contains(stops, s => s.Mode == Mode.Tram);
        Assert.All(stops, s =>
        {
            var board = For([Stop(s.StopId, s.Mode)], rows, statuses, now: now);
            Assert.Empty(board.Rows);
            Assert.NotEmpty(board.Notes);
            Assert.All(board.Notes, n => Assert.Equal((NoteKind.LineClosed, s.Mode), (n.Kind, n.Mode)));
        });
        var allOpen = statuses.ToDictionary(s => s.Key, s => s.Value with { Severities = [10] });
        Assert.Contains(stops, s => For([Stop(s.StopId, s.Mode)], rows, allOpen, now: now).Rows.Count > 0); // it is the status that empties them
    }

    [Fact]
    public void One_closed_line_is_named_and_the_others_stay()
    {
        var statuses = new Dictionary<string, LineStatus> { ["bakerloo"] = Status("bakerloo", Mode.Tube, 4), ["victoria"] = Status("victoria", Mode.Tube, 10) };

        var board = For([Stop("b")], [Tube(60, line: "bakerloo"), Tube(90, line: "bakerloo", vehicle: "2"), Tube(120)], statuses);

        Assert.Equal("victoria", Assert.Single(board.Rows).LineId);
        Assert.Equal([new BoardNote(NoteKind.LineClosed, Mode.Tube, "bakerloo")], board.Notes);
    }

    [Fact]
    public void A_closed_line_is_named_even_when_the_feed_is_silent()
    {
        var statuses = new Dictionary<string, LineStatus> { ["bakerloo"] = Status("bakerloo", Mode.Tube, 4), ["victoria"] = Status("victoria", Mode.Tube, 10), ["central"] = Status("central", Mode.Tube, 4) };

        Assert.Equal([new BoardNote(NoteKind.LineClosed, Mode.Tube, "bakerloo")], For([Stop("b")], [], statuses, lines: ["bakerloo", "victoria"]).Notes);
        Assert.Equal([new BoardNote(NoteKind.NothingInLiveData)], For([Stop("b")], [], statuses, lines: ["victoria"]).Notes);
    }

    [Fact]
    public void A_train_whose_line_status_is_unknown_is_not_offered_and_a_bus_is()
    {
        var board = For([Stop("b"), Stop("s", Mode.Bus)], [Tube(60), Row("159", Mode.Bus, "BUS", "s", 60)], new Dictionary<string, LineStatus>());

        Assert.Equal("BUS", Assert.Single(board.Rows).VehicleId);
        Assert.Equal([new BoardNote(NoteKind.StatusUnknown, Mode.Tube, "victoria")], board.Notes);
    }

    [Fact]
    public void Train_ending_here_is_not_offered()
    {
        var board = For([Stop("b"), Stop("other")], [Tube(60, "1", to: "b"), Tube(90, "2", to: "other"), Tube(120, "3")]);

        Assert.Equal("3", Assert.Single(board.Rows).VehicleId);
        Assert.Empty(board.Notes);
    }

    [Fact]
    public void Bus_at_the_last_stop_of_its_route_is_not_offered()
    {
        var rows = new[] { Row("159", Mode.Bus, "ENDS", "s", 60, "inbound"), Row("159", Mode.Bus, "GOES", "s", 90, "outbound") };

        var board = For([Stop("s", Mode.Bus)], rows, isLastStop: (line, direction, stop) => (line, direction, stop) == ("159", "inbound", "s"));

        Assert.Equal(["GOES"], board.Rows.Select(r => r.VehicleId));
    }

    [Theory]
    [InlineData("inbound"), InlineData("outbound")]
    public void Without_destination_and_direction_it_is_offered_only_where_the_line_goes_on_both_ways(string lastGoing)
    {
        var row = Tube(60, to: null) with { Direction = null, DestinationName = "Check Front of Train" };

        Assert.Empty(For([Stop("b")], [row], isLastStop: (_, direction, _) => direction == lastGoing).Rows);
        Assert.Single(For([Stop("b")], [row]).Rows);
    }

    [Fact]
    public void Harrow_offers_no_train_that_may_end_there()
    {
        var rows = UnifiedArrivalsParser.Parse(Fixture.Open("2026-12-25-closed/arr-tube.json")).Rows.Where(r => r.StopId == "940GZZLUHAW").ToList();

        Assert.NotEmpty(rows);
        Assert.Empty(For([Stop("940GZZLUHAW")], rows, isLastStop: (_, direction, _) => direction == "outbound", now: rows.Min(r => r.AsOf)).Rows);
    }

    [Fact]
    public void Bus_turned_short_at_this_stop_is_not_offered()
    {
        var here = Stop("s", Mode.Bus) with { Name = "Streatham Station" };
        var ends = Row("159", Mode.Bus, "ENDS", "s", 60) with { DestinationName = "Streatham" };
        var goes = Row("159", Mode.Bus, "GOES", "s", 90) with { DestinationName = "Streatham Hill" };

        Assert.Equal("GOES", Assert.Single(For([here], [ends, goes]).Rows).VehicleId);
    }

    [Fact]
    public void A_known_destination_elsewhere_beats_the_last_stop_rule() =>
        Assert.Single(For([Stop("b")], [Tube(60)], isLastStop: (_, _, _) => true).Rows);

    [Fact]
    public void Terminus_with_only_ending_trains_says_so()
    {
        var board = For([Stop("b")], [Tube(60, to: "b")], isLastStop: (_, _, _) => true);

        Assert.Empty(board.Rows);
        Assert.Equal([new BoardNote(NoteKind.NoLiveDeparturesFromTerminus, Mode.Tube, "victoria")], board.Notes);
    }

    [Fact]
    public void Terminus_of_one_line_says_so_although_another_leaves()
    {
        var board = For([Stop("b")], [Tube(60, to: "b"), Tube(60, line: "northern")], isLastStop: (line, _, _) => line == "victoria");

        Assert.Equal("northern", Assert.Single(board.Rows).LineId);
        Assert.Equal([new BoardNote(NoteKind.NoLiveDeparturesFromTerminus, Mode.Tube, "victoria")], board.Notes);
    }

    [Fact]
    public void A_train_turned_short_does_not_make_this_a_terminus() =>
        Assert.Equal([new BoardNote(NoteKind.NothingInLiveData)], For([Stop("b")], [Tube(60, to: "b")]).Notes);

    [Fact]
    public void Tube_with_unknown_destination_is_kept()
    {
        var row = Tube(60, to: null) with { DestinationName = "Check Front of Train" };

        Assert.Equal("Check Front of Train", Assert.Single(For([Stop("b")], [row]).Rows).DestinationName);
    }

    [Fact]
    public void Drops_expired_and_cancelled()
    {
        var expired = Tube(60, "1") with { Expires = Noon.AddSeconds(-1) };
        var lastMoment = Tube(60, "2") with { Expires = Noon };
        var cancelled = Tube(60, "3") with { Cancelled = true };

        Assert.Equal("2", Assert.Single(For([Stop("b")], [expired, lastMoment, cancelled]).Rows).VehicleId);
    }

    [Theory]
    [InlineData("Queen's Park North Sidings"), InlineData("Northumberland Park Depot"), InlineData("in depot")]
    public void Drops_sidings_and_depots(string text) => Assert.Empty(For([Stop("b")], [Tube(60, text: text)]).Rows);

    [Fact]
    public void Same_vehicle_twice_keeps_the_newest()
    {
        var older = Tube(60, asOf: Noon.AddSeconds(-30));
        var newer = Tube(200, asOf: Noon);

        Assert.Equal([newer], For([Stop("b")], [newer, older]).Rows);
        Assert.Equal([newer], For([Stop("b")], [older, newer]).Rows);
    }

    [Fact]
    public void An_older_row_does_not_bring_back_a_cancelled_or_ending_train()
    {
        var older = Tube(60, asOf: Noon.AddSeconds(-30));

        Assert.Empty(For([Stop("b")], [older, Tube(60) with { Cancelled = true }]).Rows);
        Assert.Empty(For([Stop("b")], [older, Tube(60, to: "b")]).Rows);
        Assert.Empty(For([Stop("b")], [older, Tube(60, text: "Northumberland Park Depot")]).Rows);
    }

    [Fact]
    public void Without_a_vehicle_id_nothing_is_merged() =>
        Assert.Equal(2, For([Stop("b")], [Tube(60, null), Tube(60, null)]).Rows.Count);

    [Fact]
    public void The_next_trip_of_the_same_bus_is_another_departure()
    {
        var first = Row("159", Mode.Bus, "BUS", "s", 60) with { TripId = "7" };
        var next = Row("159", Mode.Bus, "BUS", "s", 1500) with { TripId = "8" };

        Assert.Equal(2, For([Stop("s", Mode.Bus)], [first, next]).Rows.Count);
    }

    [Fact]
    public void A_train_that_ends_here_and_leaves_again_is_offered_for_its_way_back()
    {
        var back = Tube(400, to: "far") with { Direction = null };

        Assert.Equal([back], For([Stop("b")], [Tube(60, to: "b") with { Direction = null }, back]).Rows);
    }

    [Fact]
    public void Same_age_and_destination_twice_keeps_the_earlier()
    {
        Assert.Equal([Tube(60)], For([Stop("b")], [Tube(90), Tube(60)]).Rows);
        Assert.Equal([Tube(60)], For([Stop("b")], [Tube(60), Tube(90)]).Rows);
    }

    [Fact]
    public void The_same_number_on_another_line_stop_or_direction_is_another_departure()
    {
        var other = Tube(60) with { StopId = "c" };

        Assert.Equal(4, For([Stop("b"), Stop("c")], [Tube(60), Tube(70, line: "northern"), other, Tube(80) with { Direction = "inbound" }]).Rows.Count);
    }

    [Fact]
    public void Sorted_by_time_it_leaves()
    {
        var waits = Tube(60, "1") with { ExpectedDeparture = Noon.AddSeconds(300) };

        Assert.Equal(["2", "1"], For([Stop("b")], [waits, Tube(120, "2")]).Rows.Select(r => r.VehicleId));
    }

    [Fact]
    public void Only_this_group_counts()
    {
        var board = For([Stop("elsewhere")], [Tube(60)]);

        Assert.Empty(board.Rows);
        Assert.Equal([new BoardNote(NoteKind.NothingInLiveData)], board.Notes);
    }
}
