using Transport.App.Network;
using Transport.App.Polling;
using Transport.Core;
using Transport.Core.Feeds;
using Transport.Core.Network;
using static Transport.App.Tests.Polling.Stub;

namespace Transport.App.Tests.Polling;

public sealed class StationRowsTests
{
    /// <summary>As at Clapham Junction: the line comes in at one id of the station and leaves from the other, and every train is listed under both.</summary>
    static readonly NetworkStore Network = new(
        [new("in", "Clapham", null, Mode.Overground, 51.5, 0, "HUB"), new("out", "Clapham", null, Mode.Overground, 51.5, 0, "HUB"), new("mid", "Mid", null, Mode.Overground, 51.5, 0.01, "mid"), new("end", "End", null, Mode.Overground, 51.5, 0.02, "end")],
        new() { ["in-platform"] = "in" }, [Line("mildmay/outbound/0", "end", "mid", "in"), Line("mildmay/inbound/0", "out", "mid", "end")]);

    static Route Line(string id, params string[] stops) => new(id, "mildmay", Mode.Overground, id.Split('/')[1], [new(51.5, 0), new(51.5, 0.02)], stops.Select((s, i) => new RouteStop(s, i, i * 700)).ToList(), ShapeSource.Osm);

    static Prediction Row(string stop, string to, bool starts = false, bool ends = false) => new("arrivaldepartures", Mode.Overground, "mildmay", "mildmay", null, null, stop, null, to, to, null, null,
        Noon.AddMinutes(5), ends ? null : Noon.AddMinutes(5), null, Noon.AddMinutes(5), Noon, true, false, Starts: starts);

    static string Kept(params Prediction[] rows) => string.Join(" ", StationRows.Tidy(rows, Network).Select(r => $"{r.StopId}>{r.DestinationId}"));

    [Fact]
    public void A_train_that_starts_is_kept_only_where_the_line_leaves_from() => Assert.Equal("out>end", Kept(Row("in", "end", starts: true), Row("out", "end", starts: true)));

    [Fact]
    public void A_train_that_ends_is_kept_only_where_the_line_comes_in_and_is_said_to_go_there() => Assert.Equal("in>in", Kept(Row("in", "out", ends: true), Row("out", "out", ends: true)));

    [Fact]
    public void On_the_way_the_destination_is_the_end_that_the_route_has() => Assert.Equal("mid>in mid>in mid>end", Kept(Row("mid", "out"), Row("mid", "in-platform"), Row("mid", "end")));

    [Fact]
    public void A_train_that_turns_short_keeps_its_destination() => Assert.Equal("end>mid mid>mid mid>end", Kept(Row("end", "mid", starts: true), Row("mid", "mid", ends: true), Row("mid", "end", starts: true)));

    [Fact]
    public void A_station_or_destination_nobody_knows_is_left_as_it_is() => Assert.Equal("new>nowhere", Kept(Row("new", "nowhere", starts: true)));

    [Fact]
    public void A_train_listed_twice_in_one_answer_is_kept_once()
    {
        var train = Row("out", "end", starts: true);
        var next = train with { Scheduled = Noon.AddMinutes(20), Expected = Noon.AddMinutes(20), ExpectedDeparture = Noon.AddMinutes(20) };
        Assert.Equal("out>end out>end", Kept(train, train, next, next));
    }
}
