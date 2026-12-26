using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Transport.App.Api;
using Transport.App.Map;
using Transport.App.Network;
using Transport.App.Polling;
using Transport.Core;
using Transport.Core.Feeds;
using Transport.Core.Network;
using static Transport.App.Tests.Polling.Stub;

namespace Transport.App.Tests;

public sealed class TripEndpointsTests : IAsyncLifetime
{
    static CancellationToken Stop => TestContext.Current.CancellationToken;

    readonly FakeTimeProvider clock = new(Noon);
    readonly SourceHealth health = new();
    readonly StopEndpointsTests.Logs logs = new();
    readonly Dictionary<string, LineStatus> statuses = [];
    LivePicture picture = null!;
    WebApplication app = null!;
    HttpClient http = null!;

    /// <summary>
    /// "home" is a bus stop and a Tube station. Kilometres to the east is Market: a Tube station and a bus stop in one group, with bus stops 300 m and 660 m
    /// before it, which are walks of 5 and 11 minutes. Bus 9, the victoria and the cable car go from home to Market; bus 5 passes near it, and bus 7 not near enough.
    /// </summary>
    static NetworkStore Network()
    {
        const double degreesPerMetre = 1 / 69_220.0;
        Stop At(string id, string name, Mode mode, double metres, string group, string? letter = null) => new(id, name, letter, mode, 51.5, metres * degreesPerMetre, group);
        Route Line(string id, Mode mode, params string[] stops) => new(id, id.Split('/')[0], mode, id.Split('/')[1], [new(51.5, 0), new(51.5, 1)], [.. stops.Select((s, i) => new RouteStop(s, i, i * 1000))], ShapeSource.Osm);
        return new(
            [
                At("homeBus", "Home Road", Mode.Bus, 0, "home", "H"), At("homeT", "Home Underground Station", Mode.Tube, 50, "homeT"),
                At("marketT", "Market Underground Station", Mode.Tube, 5000, "HUBMKT"), At("marketB", "Market Station", Mode.Bus, 5000, "HUBMKT", "M"),
                At("near", "Near Market", Mode.Bus, 4700, "near"), At("off", "Off Market", Mode.Bus, 4340, "off"), At("end", "The End", Mode.Bus, 9000, "end"),
            ],
            new() { ["homeT-platform"] = "homeT", ["marketT-platform"] = "marketT" },
            [
                Line("9/outbound/0", Mode.Bus, "homeBus", "off", "near", "marketB", "end"), Line("5/outbound/0", Mode.Bus, "homeBus", "near"), Line("7/outbound/0", Mode.Bus, "homeBus", "off"),
                Line("victoria/outbound/0", Mode.Tube, "homeT", "marketT"), Line("cable-car/outbound/0", Mode.CableCar, "homeT", "marketT"), Line("8/outbound/0", Mode.Bus, "marketB", "homeBus"),
            ]);
    }

    public async ValueTask InitializeAsync()
    {
        var network = Network();
        picture = new(network);
        health.Expect("tube", TimeSpan.FromSeconds(30));
        health.Expect("countdown", TimeSpan.FromSeconds(30));
        app = MapServer.Builder(AppContext.BaseDirectory, "http://127.0.0.1:0").Build();
        app.Services.GetRequiredService<ILoggerFactory>().AddProvider(logs);
        app.MapTrips(network, picture, health, clock);
        await app.StartAsync(Stop);
        http = new() { BaseAddress = new Uri(app.Urls.First()) };
        Status("victoria", 10);
    }

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        await app.DisposeAsync();
    }

    void Status(string line, int severity) => picture.SetStatuses(new Dictionary<string, LineStatus> { [line] = new(line, Mode.Tube, [severity], "") }, Noon);

    static Prediction Row(string line, Mode mode, string vehicle, string stop, double inSec, string toName = "", string? to = null, double asOf = 0) =>
        new("made", mode, line, line, vehicle, null, stop, "outbound", to, toName, null, null, Noon.AddSeconds(inSec), null, null, Noon.AddSeconds(inSec + 30), Noon.AddSeconds(asOf), true, false);

    void Say(params Prediction[] rows)
    {
        picture.Replace("made", rows);
        picture.Step(Noon);
    }

    async Task<JsonElement> Get(string url) => JsonDocument.Parse(await http.GetStringAsync(url, Stop)).RootElement;
    Task<JsonElement> Trips(string to = "HUBMKT") => Get($"/api/trips?from=home,homeT&to={to}");
    static List<JsonElement> List(JsonElement of, string name) => of.GetProperty(name).EnumerateArray().ToList();
    static string? Text(JsonElement of, string name) => of.GetProperty(name).GetString();
    static long Ms(double sec) => Noon.AddSeconds(sec).ToUnixTimeMilliseconds();

    [Theory]
    [InlineData("/api/trips", 400), InlineData("/api/trips?from=home", 400), InlineData("/api/trips?to=HUBMKT", 400), InlineData("/api/trips?from=,&to=HUBMKT", 400)]
    [InlineData("/api/trips?from=home&to=gone", 404), InlineData("/api/trips?from=home&to=HUBMKT", 200)]
    public async Task Both_ends_are_needed(string url, int code) => Assert.Equal((HttpStatusCode)code, (await http.GetAsync(url, Stop)).StatusCode);

    [Theory]
    [InlineData(60, 200), InlineData(61, 400)]
    public async Task At_most_60_groups(int groups, int code) =>
        Assert.Equal((HttpStatusCode)code, (await http.GetAsync($"/api/trips?from={string.Join(',', Enumerable.Range(0, groups).Select(i => $"g{i}"))}&to=HUBMKT", Stop)).StatusCode);

    [Fact]
    public async Task One_lost_stop_does_not_hide_the_others()
    {
        Say(Row("9", Mode.Bus, "X", "homeBus", 300), Row("9", Mode.Bus, "X", "marketB", 900));
        Assert.Single(List(await Get("/api/trips?from=gone,home&to=HUBMKT"), "trips"));
    }

    [Fact]
    public async Task Never_kept_by_a_cache() => Assert.True((await http.GetAsync("/api/trips?from=home&to=HUBMKT", Stop)).Headers.CacheControl!.NoStore);

    [Fact]
    public async Task Request_logs_hold_no_query_string()
    {
        app.MapGet("/fails", string () => throw new InvalidOperationException("Made to fail"));
        foreach (var url in (string[])["/api/trips?from=homeT&to=HUBMKT", "/api/trips?from=homeT", "/api/trips?from=homeT&to=gone", "/fails"]) await http.GetAsync(url, Stop);
        Assert.Contains(logs.Lines, l => l.Contains("Made to fail"));
        Assert.DoesNotContain(logs.Lines, l => l.Contains("homeT") || l.Contains("HUBMKT") || l.Contains("gone"));
    }

    [Fact]
    public async Task A_trip_has_all_the_phone_needs()
    {
        Say(Row("9", Mode.Bus, "X", "homeBus", 300, "The End"), Row("9", Mode.Bus, "X", "marketB", 900, "The End", asOf: -40));
        var answer = await Trips();
        Assert.Equal((Ms(0), 2), (answer.GetProperty("serverNow").GetInt64(), answer.GetProperty("marginMin").GetInt32()));
        var to = answer.GetProperty("to");
        Assert.Equal(("HUBMKT", "Market"), (Text(to, "group"), Text(to, "name")));
        Assert.Equal(["marketB", "marketT"], List(to, "stops").Select(s => Text(s, "id")).Order());
        Assert.Equal(["homeBus", "marketB"], List(answer, "stops").Select(s => Text(s, "id")).Order());
        var trip = Assert.Single(List(answer, "trips"));
        Assert.Equal(("X", "9", "Bus", "The End", "homeBus", "marketB"), (Text(trip, "vehicle"), Text(trip, "line"), Text(trip, "mode"), Text(trip, "destination"), Text(trip, "stopId"), Text(trip, "alightId")));
        Assert.Equal((Ms(300), Ms(900), Ms(-40)), (trip.GetProperty("leavesAt").GetInt64(), trip.GetProperty("arrivesAt").GetInt64(), trip.GetProperty("asOf").GetInt64()));
        Assert.Equal((0, false, true, 120), (trip.GetProperty("walkMin").GetInt32(), trip.GetProperty("about").GetBoolean(), trip.GetProperty("isLive").GetBoolean(), trip.GetProperty("maxAgeSec").GetInt32()));
        Assert.StartsWith("9/outbound/", Text(trip.GetProperty("call"), "route")); // where it calls on the way the map draws it
    }

    [Fact]
    public async Task Getting_off_near_it_counts_up_to_ten_minutes_walk()
    {
        Say(Row("5", Mode.Bus, "A", "homeBus", 300), Row("5", Mode.Bus, "A", "near", 900), Row("7", Mode.Bus, "B", "homeBus", 300), Row("7", Mode.Bus, "B", "off", 900));
        var answer = await Trips();
        var trip = Assert.Single(List(answer, "trips"));
        Assert.Equal(("5", "near", 5), (Text(trip, "line"), Text(trip, "alightId"), trip.GetProperty("walkMin").GetInt32()));
        Assert.DoesNotContain(List(answer, "lines"), l => Text(l, "line") == "7");
    }

    [Fact]
    public async Task Nobody_gets_on_at_the_destination()
    {
        Say(Row("9", Mode.Bus, "X", "marketB", 300, "The End"), Row("9", Mode.Bus, "X", "end", 900, "The End"), Row("8", Mode.Bus, "Y", "marketB", 300), Row("8", Mode.Bus, "Y", "homeBus", 900));
        Assert.Empty(List(await Get("/api/trips?from=HUBMKT&to=HUBMKT"), "trips"));
        Assert.Empty(List(await Get("/api/trips?from=HUBMKT&to=HUBMKT"), "lines"));
        Assert.Single(List(await Get("/api/trips?from=HUBMKT&to=end"), "trips"));
    }

    [Theory]
    [InlineData(10, "Followed", 1), InlineData(20, "Closed", 0), InlineData(null, "StatusUnknown", 0)]
    public async Task Each_line_that_goes_there_says_how_it_is(int? severity, string state, int trips)
    {
        if (severity is { } given) Status("victoria", given);
        Say(Row("victoria", Mode.Tube, "1", "homeT-platform", 300, to: "marketT-platform"), Row("victoria", Mode.Tube, "1", "marketT-platform", 900, to: "marketT-platform"));
        if (severity is null) picture.SetStatuses(new Dictionary<string, LineStatus>(), Noon.AddHours(2)); // no longer known, and not stepped since
        var answer = await Trips();
        var lines = List(answer, "lines").ToDictionary(l => Text(l, "line")!, l => (Text(l, "mode"), Text(l, "state")));
        Assert.Equal(["cable-car", "victoria", "5", "9"], List(answer, "lines").Select(l => Text(l, "line")));
        Assert.Equal((("Tube", state), ("CableCar", "NotFollowed"), ("Bus", "Followed")), (lines["victoria"], lines["cable-car"], lines["9"]));
        Assert.Equal(trips, List(answer, "trips").Count);
    }

    [Fact]
    public async Task A_line_that_closed_a_moment_ago_gives_no_trips()
    {
        Say(Row("victoria", Mode.Tube, "1", "homeT-platform", 300, to: "marketT-platform"), Row("victoria", Mode.Tube, "1", "marketT-platform", 900, to: "marketT-platform"));
        Status("victoria", 20);
        Assert.Empty(List(await Trips(), "trips"));
    }

    [Theory]
    [InlineData(false), InlineData(true)]
    public async Task What_the_feed_has_withdrawn_is_gone_at_once(bool onlyTheStop)
    {
        Say(Row("9", Mode.Bus, "X", "homeBus", 600, "The End"), Row("9", Mode.Bus, "X", "marketB", 900, "The End"));
        Assert.Single(List(await Trips(), "trips"));
        picture.Replace("made", onlyTheStop ? [Row("9", Mode.Bus, "X", "marketB", 900, "The End", asOf: 30)] : []);
        picture.Step(Noon.AddSeconds(30));
        Assert.Empty(List(await Trips(), "trips"));
    }

    [Fact]
    public async Task A_trip_keeps_the_feeds_name_for_it()
    {
        Say(Row("9", Mode.Bus, "X", "homeBus", 300) with { TripId = "77" }, Row("9", Mode.Bus, "X", "marketB", 900) with { TripId = "77" });
        Assert.Equal("77", Text(Assert.Single(List(await Trips(), "trips")), "trip"));
    }

    [Fact]
    public async Task At_most_40_of_a_line_at_a_stop_and_the_first_ones()
    {
        Say([.. Enumerable.Range(0, 45).SelectMany(i => new[] { Row("9", Mode.Bus, $"X{i}", "homeBus", 3000 - i * 60), Row("9", Mode.Bus, $"X{i}", "marketB", 4000 - i * 60) })]);
        var leaves = List(await Trips(), "trips").Select(t => t.GetProperty("leavesAt").GetInt64()).ToList();
        Assert.Equal((40, Ms(360)), (leaves.Count, leaves[0]));
        Assert.Equal(leaves.Order(), leaves);
    }

    [Fact]
    public async Task The_live_server_has_it()
    {
        await using var live = LiveServer.Build(Network(), "SECRET", "countdown", new Polling.Stub(_ => Ok("[]")), clock, AppContext.BaseDirectory, AppContext.BaseDirectory, "http://127.0.0.1:0");
        await live.StartAsync(Stop);
        using var client = new HttpClient { BaseAddress = new Uri(live.Urls.First()) };
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/trips?from=home&to=HUBMKT", Stop)).StatusCode);
        await live.StopAsync(Stop);
    }
}
