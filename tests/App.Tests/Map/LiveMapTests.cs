using System.Text.Json;
using Transport.App.Map;
using Transport.App.Polling;
using Transport.Core;
using Transport.Core.Feeds;
using static Transport.App.Tests.Polling.Stub;

namespace Transport.App.Tests.Map;

public sealed class LiveMapTests
{
    static readonly TimeSpan HalfMinute = TimeSpan.FromSeconds(30);
    readonly LivePicture picture = new(MadeNetwork());
    readonly SourceHealth health = new();
    readonly LiveMap map;

    public LiveMapTests()
    {
        foreach (var name in (string[])["countdown", "tube", "dlr", "status"]) health.Expect(name, HalfMinute);
        map = new(MadeNetwork(), picture, health);
    }

    static IReadOnlyList<Prediction> Train(DateTimeOffset at) => UnifiedArrivalsParser.Parse(Body(Tube(at, ("w", 60), ("x", 180), ("y", 300)))).Rows;
    void Status(int severity) => picture.SetStatuses(LineStatusParser.Parse(Body(Stub(severity))), Noon);
    static string Stub(int severity) => Polling.Stub.Status(severity);
    void Good(DateTimeOffset at, params string[] names) { foreach (var name in names) health.Good(name, new(100, 0, at), at); }

    void Show(DateTimeOffset now)
    {
        picture.Step(now);
        map.Take(now);
    }

    MapSource Of(Mode mode, DateTimeOffset now) => Assert.Single(map.Sources(now).Sources, s => s.Name == mode.ToString());

    [Fact]
    public void A_live_vehicle_is_sent_with_its_path_and_place_on_the_map()
    {
        picture.Replace("tube", Train(Noon));
        Status(10);
        Show(Noon);
        var (vehicle, mode, south, west, north, east) = map.Newest.Get().Value.Vehicles["victoria/101"];
        Assert.Equal(("victoria/outbound/0", "est", Mode.Tube), (vehicle.R, vehicle.How, mode));
        Assert.Equal((Noon.ToUnixTimeMilliseconds(), Noon.ToUnixTimeMilliseconds(), 13), (vehicle.T, vehicle.At, vehicle.M.Length));
        Assert.InRange(vehicle.M[0], 1, 1000); // between v and w
        Assert.True(west > 0 && east > west && east < 0.03);
        Assert.Equal((51.5, 51.5), (south, north));
        Assert.Null(vehicle.To); // it goes where the route goes
        Assert.False(map.Pretend);
    }

    [Theory]
    [InlineData("y", "Y Crt Rd", "y")] // the stop's own name
    [InlineData(null, "Elsewhere Underground Station", "Elsewhere")]
    public void A_destination_other_than_the_end_of_the_route_goes_along(string? id, string name, string shown)
    {
        picture.Replace("tube", [.. Train(Noon).Select(r => r with { DestinationId = id, DestinationName = name })]);
        Status(10);
        Show(Noon);
        Assert.Equal(shown, map.Newest.Get().Value.Vehicles["victoria/101"].Vehicle.To);
        Assert.Equal(shown, map.Find("victoria/101", Noon)!.To);
    }

    [Fact]
    public void Details_give_the_next_stops_how_we_know_and_how_old_it_is_and_no_error_in_metres()
    {
        picture.Replace("tube", Train(Noon));
        Status(10);
        Show(Noon);
        var details = map.Find("victoria/101", Noon.AddSeconds(100))!; // the first stop is 40 s behind it
        Assert.Equal(["x", "y"], details.Next.Select(n => n.Name));
        Assert.Equal(Noon.AddSeconds(180).ToUnixTimeMilliseconds(), details.Next[0].At);
        Assert.Equal(("victoria", "Tube", "est", false, Noon.ToUnixTimeMilliseconds()), (details.Line, details.Mode, details.How, details.Text, details.At));
        Assert.DoesNotContain("errorM", JsonSerializer.Serialize(details, MapServer.Json));
        Assert.DoesNotContain("pretend", JsonSerializer.Serialize(details, MapServer.Json));
        Assert.Null(map.Find("nothing", Noon));
    }

    [Fact]
    public void A_place_taken_from_what_the_Tube_says_is_told_apart()
    {
        picture.Replace("tube", [.. Train(Noon).Select(r => r with { LocationText = "Between v and w" })]);
        Status(10);
        Show(Noon);
        Assert.True(map.Find("victoria/101", Noon)!.Text);
    }

    [Fact]
    public void Each_mode_says_how_its_feed_does()
    {
        Good(Noon, "countdown", "tube", "status");
        picture.Replace("tube", Train(Noon));
        Status(10);
        Show(Noon);
        Assert.Equal(("ok", 1), (Of(Mode.Tube, Noon).State, Of(Mode.Tube, Noon).Count));
        Assert.Equal(["ok", "ok", "ok"], new[] { Mode.Bus, Mode.Tram, Mode.RiverBus }.Select(m => Of(m, Noon).State));
        Assert.Equal(("down", "no data"), (Of(Mode.Dlr, Noon).State, Of(Mode.Dlr, Noon).Words)); // never answered
        Assert.Equal(["down", "down"], new[] { Mode.Overground, Mode.Elizabeth }.Select(m => Of(m, Noon).State));
        health.Expect("overground", TimeSpan.FromMinutes(1), "one station");
        health.Good("overground", new(5, 0, Noon), Noon, "one station");
        Assert.Equal("ok", Of(Mode.Overground, Noon).State);
        health.Good("tube", new(1, 0, Noon, Why: "far fewer rows than usual"), Noon);
        Assert.Equal("degraded", Of(Mode.Tube, Noon).State);
    }

    [Fact]
    public void A_dead_feed_says_since_when_in_London_time()
    {
        var july = new DateTimeOffset(2027, 7, 5, 13, 2, 0, TimeSpan.Zero);
        Good(july, "countdown");
        map.Take(july.AddMinutes(10));
        Assert.Equal(("down", "no data since 14:02"), (Of(Mode.Bus, july.AddMinutes(10)).State, Of(Mode.Bus, july.AddMinutes(10)).Words));
    }

    [Fact]
    public void Trains_that_are_hidden_because_nobody_knows_whether_the_line_runs_are_not_called_ok()
    {
        Good(Noon, "tube");
        picture.Replace("tube", Train(Noon));
        Show(Noon);
        Assert.Equal(("degraded", "line status unknown"), (Of(Mode.Tube, Noon).State, Of(Mode.Tube, Noon).Words));
    }

    [Fact]
    public void A_jump_gives_the_browser_a_new_number_so_that_it_does_not_slide_or_wait()
    {
        Status(10);
        picture.Replace("tube", Train(Noon));
        Show(Noon);
        long Number() => map.Newest.Get().Value.Vehicles["victoria/101"].Vehicle.N;
        var first = Number();
        Show(Noon.AddSeconds(5));
        Assert.Equal(first, Number());
        picture.Replace("tube", UnifiedArrivalsParser.Parse(Body(Tube(Noon.AddSeconds(10), ("y", 20)))).Rows); // over 500 m on
        Show(Noon.AddSeconds(10));
        Assert.True(picture.Paths["victoria/101"].Path.Jumped);
        Assert.NotEqual(first, Number());
        var second = Number();
        Show(Noon.AddSeconds(15));
        Assert.Equal(second, Number());
    }

    [Fact]
    public void When_only_some_lines_have_no_status_the_rest_are_not_called_unknown()
    {
        Good(Noon, "tube");
        picture.Replace("tube", [.. Train(Noon), .. Train(Noon).Select(r => r with { LineId = "central" })]);
        Status(10);
        var stops = MadeNetwork();
        var two = new LiveMap(new([], [], [.. stops.Routes, stops.Routes[1] with { Id = "central/outbound/0", LineId = "central" }]), picture, health);
        picture.Step(Noon);
        two.Take(Noon);
        Assert.Equal(new MapSource("Tube", "degraded", 1, "some lines not shown"), two.Sources(Noon).Sources.Single(s => s.Name == "Tube"));
    }

    [Fact]
    public void Old_news_about_closed_lines_is_called_old()
    {
        Good(Noon, "status", "tube");
        Status(4);
        Show(Noon);
        Assert.Null(map.Sources(Noon).Note);
        Assert.Equal("Line closures were last checked at 12:00.", map.Sources(Noon.AddMinutes(10)).Note);
    }

    [Fact]
    public void Closed_lines_are_named_with_the_words_of_TfL()
    {
        Status(4);
        Show(Noon);
        Assert.Equal(new ClosedLine("victoria", "Said"), Assert.Single(map.Sources(Noon).Closed));
        Status(10);
        Assert.Empty(map.Sources(Noon).Closed);
    }

    [Fact]
    public void A_map_that_stands_still_says_so_though_the_feeds_are_well()
    {
        Good(Noon, "countdown", "tube");
        Show(Noon);
        Good(Noon.AddSeconds(61), "countdown", "tube");
        Assert.Equal(("down", "no new positions since 12:00"), (Of(Mode.Bus, Noon.AddSeconds(61)).State, Of(Mode.Bus, Noon.AddSeconds(61)).Words));
    }

    static IReadOnlyList<Prediction> Bus(DateTimeOffset at) => CountdownParser.Parse(Body(Countdown(at, ("c", 100), ("d", 220)))).Rows;
    /// <summary>So many degrees along the made-up bus route, and north of it.</summary>
    static GpsFix Fix(DateTimeOffset at, double lon = 0.02, double north = 0, string plate = "BUS1") => new(plate, "9", 51.5 + north, lon, at, "outbound");

    [Fact]
    public void A_measured_bus_says_so_with_the_time_it_was_measured()
    {
        picture.Replace("countdown", Bus(Noon));
        picture.SetPositions([Fix(Noon.AddSeconds(-20))]);
        Show(Noon);
        var sent = map.Newest.Get().Value.Vehicles["BUS1"].Vehicle;
        Assert.Equal(("gps", Noon.AddSeconds(-20).ToUnixTimeMilliseconds()), (sent.How, sent.At));
        Assert.Null(sent.Off);
        Assert.Equal(1384, sent.P!.Value, 3.0); // measured there, and drawn farther on
        Assert.True(sent.M[0] > sent.P + 50);
        var details = map.Find("BUS1", Noon)!;
        Assert.Equal(("gps", false, Noon.AddSeconds(-20).ToUnixTimeMilliseconds(), 2), (details.How, details.OffRoute, details.At, details.Next.Count));

        Show(Noon.AddSeconds(100));
        Assert.Null(map.Newest.Get().Value.Vehicles["BUS1"].Vehicle.P); // no newer position: back to its times, and to their age
        Assert.Equal(("est", Noon.ToUnixTimeMilliseconds()), (map.Find("BUS1", Noon.AddSeconds(100))!.How, map.Find("BUS1", Noon.AddSeconds(100))!.At));
    }

    [Fact]
    public void A_bus_off_its_route_is_sent_where_it_was_measured_and_fades_over_to_there_and_back()
    {
        MapVehicle At(double sec, double north)
        {
            var now = Noon.AddSeconds(sec);
            picture.Replace("countdown", Bus(now));
            picture.SetPositions([Fix(now, north: north)]);
            Show(now);
            return map.Newest.Get().Value.Vehicles["BUS1"].Vehicle;
        }
        var on = At(0, 0);
        Assert.Equal(on.N, At(15, 0.002).N); // once is not off
        var off = At(30, 0.002);
        Assert.Equal([0.02, 51.502], off.Off!);
        Assert.NotEqual(on.N, off.N);
        Assert.True(map.Find("BUS1", Noon.AddSeconds(30))!.OffRoute);
        Assert.Equal(off.N, At(45, 0.0021).N);
        var back = At(60, 0);
        Assert.Null(back.Off);
        Assert.NotEqual(off.N, back.N);
    }

    [Fact]
    public void A_bus_that_only_the_positions_have_goes_to_the_end_of_its_route_and_says_no_stops()
    {
        picture.SetPositions([Fix(Noon, plate: "BUS2")]);
        Show(Noon);
        var details = map.Find("BUS2", Noon)!;
        Assert.Equal(("9", "e", "gps", 0), (details.Line, details.To, details.How, details.Next.Count));
        Assert.Empty(picture.Vehicles); // nobody can be told when it comes
        Show(Noon.AddSeconds(120));
        Assert.Empty(map.Newest.Get().Value.Vehicles);
    }
}
