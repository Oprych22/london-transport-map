using System.Collections.Concurrent;
using System.Globalization;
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

public sealed class StopEndpointsTests : IAsyncLifetime
{
    static readonly string Folder = AppContext.BaseDirectory;
    static CancellationToken Stop => TestContext.Current.CancellationToken;

    readonly FakeTimeProvider clock = new(Noon);
    readonly SourceHealth health = new();
    readonly Logs logs = new();
    LivePicture picture = null!;
    WebApplication app = null!;
    HttpClient http = null!;

    /// <summary>
    /// Hammersmith is two Tube stations and two bus stops; bus 110 comes from "far" and calls at both bus stops, the second being its last.
    /// 300 bus stops lie in a row to the east.
    /// </summary>
    static NetworkStore Network()
    {
        Stop At(string id, string name, Mode mode, double lon, string group, string? letter = null) => new(id, name, letter, mode, 51.5, lon, group);
        Route Line(string id, Mode mode, params string[] stops) => new(id, id.Split('/')[0], mode, id.Split('/')[1], [new(51.5, 0), new(51.5, 1)], [.. stops.Select((s, i) => new RouteStop(s, i, i * 100))], ShapeSource.Osm);
        return new(
            [
                At("hc", "Hammersmith (H&C Line) Underground Station", Mode.Tube, -0.2, "HUBHMS"), At("dp", "Hammersmith (Dist&Picc Line) Underground Station", Mode.Tube, -0.2, "HUBHMS"),
                At("busA", "Hammersmith Bus Station", Mode.Bus, -0.2, "HUBHMS", "A"), At("busB", "Hammersmith Bus Station", Mode.Bus, -0.2, "HUBHMS", "B"),
                At("far", "Far Away", Mode.Bus, -0.3, "far", "F"), At("acton", "Acton Town Underground Station", Mode.Tube, -0.3, "acton"),
                At("edg", "Edgware Road (Circle Line) Underground Station", Mode.Tube, -0.3, "edg"),
                At("edgBus", "Edgware Road Station", Mode.Bus, -0.3, "edg", "C"),
                At("kenT", "Kensington (Olympia) Underground Station", Mode.Tube, -0.35, "ken"), At("kenO", "Kensington (Olympia) Rail Station", Mode.CableCar, -0.35, "ken"),
                At("wat", "Watford Junction Rail Station", Mode.CableCar, -0.36, "wat"), At("padH", "Paddington (H&C Line)-Underground", Mode.Tube, -0.36, "pad"),
                At("market1", "Zebra Lane", Mode.Bus, -0.37, "market", "->S"), At("market2", "Market", Mode.Bus, -0.37, "market"), At("market3", "Market", Mode.Bus, -0.37, "market"),
                At("ele", "Elephant & Castle Underground Station", Mode.Tube, -0.38, "ele"), At("nh", "North Harrow Underground Station", Mode.Tube, -0.38, "nh"),
                .. Enumerable.Range(0, 25).Select(i => At($"harrow{i}", $"Harrow Lane {i}", Mode.Bus, -0.39, $"harrow{i}")),
                .. Enumerable.Range(0, 300).Select(i => At($"row{i}", "Long Row", Mode.Bus, 0.1 + i * 0.0002, $"row{i}")),
            ],
            new() { ["dp-platform"] = "dp", ["acton-platform"] = "acton" },
            [
                Line("110/outbound/0", Mode.Bus, "far", "busA", "busB"), Line("110/inbound/0", Mode.Bus, "busB", "far"), Line("9/outbound/0", Mode.Bus, "busA", "far"),
                Line("piccadilly/outbound/0", Mode.Tube, "dp", "acton"), Line("piccadilly/inbound/0", Mode.Tube, "acton", "dp"), Line("circle/inbound/0", Mode.Tube, "hc", "edg"),
            ]);
    }

    public async ValueTask InitializeAsync()
    {
        var network = Network();
        picture = new(network);
        health.Expect("tube", TimeSpan.FromSeconds(30));
        health.Expect("unified-bus", TimeSpan.FromSeconds(60));
        picture.SetStatuses(new[] { ("piccadilly", 10), ("circle", 4) }.ToDictionary(l => l.Item1, l => new LineStatus(l.Item1, Mode.Tube, [l.Item2], "")), Noon);
        var builder = MapServer.Builder(Folder, "http://127.0.0.1:0");
        app = builder.Build();
        app.Services.GetRequiredService<ILoggerFactory>().AddProvider(logs);
        app.MapStops(network);
        app.MapBoards(network, picture, health, clock);
        await app.StartAsync(Stop);
        http = new() { BaseAddress = new Uri(app.Urls.First()) };
    }

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        await app.DisposeAsync();
    }

    static Prediction Row(string line, Mode mode, string vehicle, string stop, double inSec, string? direction = "outbound", string? to = null, string toName = "") =>
        new("made", mode, line, line, vehicle, null, stop, direction, to, toName, null, null, Noon.AddSeconds(inSec), null, null, Noon.AddSeconds(inSec + 30), Noon, true, false);

    async Task<JsonElement> Get(string url) => JsonDocument.Parse(await http.GetStringAsync(url, Stop)).RootElement;
    async Task<HttpStatusCode> Code(string url) => (await http.GetAsync(url, Stop)).StatusCode;
    async Task<JsonElement> Board(string group) => Assert.Single((await Get($"/api/boards?groups={group}")).GetProperty("boards").EnumerateArray().ToList());
    static List<string?> All(JsonElement list, string field) => list.EnumerateArray().Select(e => e.TryGetProperty(field, out var value) ? value.ToString() : null).ToList();

    [Fact]
    public async Task Stops_in_the_box_are_given_with_what_the_walk_and_the_board_need()
    {
        var answer = await Get("/api/stops?bbox=-0.25,51.45,-0.15,51.55"); // exactly 0.1 degrees each way
        Assert.False(answer.GetProperty("more").GetBoolean());
        Assert.Equal(["busA", "busB", "dp", "hc"], All(answer.GetProperty("stops"), "id").Order());
        var stop = answer.GetProperty("stops").EnumerateArray().Single(s => s.GetProperty("id").GetString() == "busA");
        Assert.Equal(("Hammersmith Bus Station", "A", "Bus", 51.5, -0.2, "HUBHMS"), (stop.GetProperty("name").GetString(), stop.GetProperty("letter").GetString(),
            stop.GetProperty("mode").GetString(), stop.GetProperty("lat").GetDouble(), stop.GetProperty("lon").GetDouble(), stop.GetProperty("group").GetString()));
    }

    [Fact]
    public async Task Of_too_many_stops_the_200_nearest_the_middle_are_given_and_it_says_there_are_more()
    {
        var answer = await Get("/api/stops?bbox=0.0999,51.46,0.1601,51.54");
        Assert.True(answer.GetProperty("more").GetBoolean());
        var ids = All(answer.GetProperty("stops"), "id").Select(id => int.Parse(id![3..], CultureInfo.InvariantCulture)).ToList();
        Assert.Equal((200, 50, 249), (ids.Count, ids.Min(), ids.Max()));
    }

    [Theory]
    [InlineData("-0.25,51.45,-0.14,51.55")] // too wide
    [InlineData("-0.25,51.45,-0.15,51.56")] // too high
    [InlineData("-0.15,51.45,-0.25,51.55")] // the wrong way round
    [InlineData("-0.25,51.45,-0.15")]
    [InlineData("-0.25,51.45,-0.15,NaN")]
    [InlineData("a,b,c,d")]
    [InlineData("")]
    public async Task A_box_that_is_too_large_or_no_box_is_400(string box) => Assert.Equal(HttpStatusCode.BadRequest, await Code($"/api/stops?bbox={box}"));

    [Fact]
    public async Task Search_gives_each_group_once_by_the_name_of_the_whole_station()
    {
        var found = Assert.Single((await Get("/api/search?q=hammersmith")).EnumerateArray().ToList());
        Assert.Equal(("HUBHMS", "Hammersmith", "Tube", 51.5, -0.2), (found.GetProperty("group").GetString(), found.GetProperty("name").GetString(), found.GetProperty("mode").GetString(),
            found.GetProperty("lat").GetDouble(), found.GetProperty("lon").GetDouble()));
        Assert.Equal(["Edgware Road (Circle Line)"], All(await Get("/api/search?q=edgware"), "name")); // the brackets tell it from the other one
        Assert.Equal(20, (await Get("/api/search?q=long%20row")).GetArrayLength());
        Assert.Equal(0, (await Get("/api/search?q=nowhere")).GetArrayLength());
    }

    [Fact]
    public async Task Search_and_stops_name_the_lines_and_a_lone_stops_letter_to_tell_places_with_one_name_apart()
    {
        var found = Assert.Single((await Get("/api/search?q=hammersmith")).EnumerateArray().ToList());
        Assert.Equal(["circle", "piccadilly", "9", "110"], found.GetProperty("lines").EnumerateArray().Select(l => l.GetString())); // rail first
        Assert.False(found.TryGetProperty("letter", out _)); // it has two
        Assert.Equal([null], All(await Get("/api/search?q=edgware"), "letter")); // C is only the bus stop
        Assert.Equal(["F"], All(await Get("/api/search?q=far%20away"), "letter"));
        var stops = (await Get("/api/stops?bbox=-0.25,51.45,-0.15,51.55")).GetProperty("stops").EnumerateArray();
        Assert.Equal(["9", "110"], stops.Single(s => s.GetProperty("id").GetString() == "busA").GetProperty("lines").EnumerateArray().Select(l => l.GetString()));
    }

    [Fact]
    public async Task A_compass_direction_is_not_a_letter_on_a_stop() =>
        Assert.Equal([null, null, null], All((await Board("market")).GetProperty("stops"), "letter")); // TfL writes "->S" where a stop has none

    [Fact]
    public async Task A_departure_names_its_vehicle_as_the_map_does()
    {
        picture.Replace("unified-bus", [Row("9", Mode.Bus, "LTZ1000", "busA", 60)]);
        picture.Replace("tube", [Row("piccadilly", Mode.Tube, "101", "dp", 90, to: "acton"), Row("piccadilly", Mode.Tube, null!, "dp", 120, to: "acton")]);
        Assert.Equal(["LTZ1000", "piccadilly/101", null], All((await Board("HUBHMS")).GetProperty("departures"), "vehicle"));
    }

    [Theory]
    [InlineData("?q=h"), InlineData("?q=h'"), InlineData("?q="), InlineData("")]
    public async Task Search_needs_two_letters(string query) => Assert.Equal(HttpStatusCode.BadRequest, await Code("/api/search" + query));

    [Fact]
    public async Task A_board_gives_departures_by_stop_id_with_the_age_limit_of_their_feed()
    {
        picture.Replace("tube", [Row("piccadilly", Mode.Tube, "1", "dp-platform", 300, to: "acton-platform", toName: "Acton Tn") with { Platform = "Westbound - Platform 2" }]);
        picture.Replace("unified-bus", [Row("9", Mode.Bus, "B", "busA", 120, toName: "Far Away") with { ExpectedDeparture = Noon.AddSeconds(150) }]);

        var response = await http.GetAsync("/api/boards?groups=HUBHMS", Stop);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Stop)).RootElement;
        Assert.Equal((Noon.ToUnixTimeMilliseconds(), 2), (answer.GetProperty("serverNow").GetInt64(), answer.GetProperty("marginMin").GetInt32()));
        var board = answer.GetProperty("boards")[0];
        Assert.Equal(("HUBHMS", "Hammersmith"), (board.GetProperty("group").GetString(), board.GetProperty("name").GetString()));
        Assert.Equal(["busA", "busB", "dp", "hc"], All(board.GetProperty("stops"), "id").Order());

        var departures = board.GetProperty("departures");
        Assert.Equal(["9", "piccadilly"], All(departures, "line"));
        Assert.Equal(["Far Away", "Acton Town"], All(departures, "destination"));
        Assert.Equal([null, "Westbound - Platform 2"], All(departures, "platform"));
        Assert.Equal(["Bus", "Tube"], All(departures, "mode"));
        Assert.Equal(["busA", "dp"], All(departures, "stopId"));
        Assert.Equal([$"{Noon.AddSeconds(150).ToUnixTimeMilliseconds()}", $"{Noon.AddSeconds(300).ToUnixTimeMilliseconds()}"], All(departures, "leavesAt"));
        Assert.Equal([$"{Noon.ToUnixTimeMilliseconds()}", $"{Noon.ToUnixTimeMilliseconds()}"], All(departures, "asOf"));
        Assert.Equal(["180", "120"], All(departures, "maxAgeSec"));
        Assert.Equal(["True", "True"], All(departures, "isLive"));
    }

    [Fact]
    public async Task A_closed_line_that_calls_here_is_named_though_it_sends_nothing()
    {
        var note = Assert.Single((await Board("HUBHMS")).GetProperty("notes").EnumerateArray().ToList());
        Assert.Equal(("LineClosed", "Tube", "circle"), (note.GetProperty("kind").GetString(), note.GetProperty("mode").GetString(), note.GetProperty("line").GetString()));
        note = Assert.Single((await Board("far")).GetProperty("notes").EnumerateArray().ToList());
        Assert.Equal("NothingInLiveData", note.GetProperty("kind").GetString());
    }

    [Fact]
    public async Task A_train_that_ends_here_is_not_offered_when_the_feed_names_the_platform()
    {
        picture.Replace("tube", [Row("piccadilly", Mode.Tube, "1", "dp-platform", 60, null, "dp-platform")]);
        Assert.Equal(0, (await Board("HUBHMS")).GetProperty("departures").GetArrayLength());
    }

    [Fact]
    public async Task A_bus_that_only_goes_on_to_another_stop_of_this_station_is_not_offered()
    {
        picture.Replace("unified-bus", [Row("110", Mode.Bus, "ENDS", "busA", 60, "outbound"), Row("110", Mode.Bus, "GOES", "busB", 90, "inbound")]);
        Assert.Equal(["busB"], All((await Board("HUBHMS")).GetProperty("departures"), "stopId"));
    }

    [Fact]
    public async Task Forty_departures_are_given_for_each_stop_line_and_direction()
    {
        IEnumerable<Prediction> Many(string line, string stop, string direction, int count, int from) =>
            Enumerable.Range(1, count).Select(i => Row(line, Mode.Bus, $"{line}{direction}{i}", stop, from + i * 10, direction));
        picture.Replace("unified-bus", [.. Many("9", "busA", "outbound", 42, 0), .. Many("9", "busA", "inbound", 2, 600), .. Many("110", "busB", "inbound", 2, 700)]);
        var departures = (await Board("HUBHMS")).GetProperty("departures");
        Assert.Equal([.. Enumerable.Repeat("9", 42), "110", "110"], All(departures, "line"));
        Assert.Equal($"{Noon.AddSeconds(400).ToUnixTimeMilliseconds()}", All(departures, "leavesAt")[39]);
    }

    [Fact]
    public async Task A_departure_keeps_the_age_of_its_row_and_whether_it_is_live()
    {
        picture.Replace("unified-bus", [Row("9", Mode.Bus, "B", "busA", 120) with { AsOf = Noon.AddSeconds(-50), IsLive = false }]);
        var departures = (await Board("HUBHMS")).GetProperty("departures");
        Assert.Equal([$"{Noon.AddSeconds(-50).ToUnixTimeMilliseconds()}"], All(departures, "asOf"));
        Assert.Equal(["False"], All(departures, "isLive"));
    }

    [Fact]
    public async Task The_age_limit_is_of_the_feed_that_is_asked()
    {
        health.Expect("countdown", TimeSpan.FromSeconds(60)); // trams have a feed of their own too, and here it is not asked
        picture.Replace("countdown", [Row("tram", Mode.Tram, "T", "busA", 120)]);
        picture.SetStatuses(new Dictionary<string, LineStatus> { ["tram"] = new("tram", Mode.Tram, [10], "") }, Noon);
        Assert.Equal(["180"], All((await Board("HUBHMS")).GetProperty("departures"), "maxAgeSec"));
    }

    [Fact]
    public async Task A_kind_of_train_that_no_feed_gives_is_named_and_never_called_nothing_in_the_data()
    {
        async Task<List<(string?, string?)>> Notes(string group) =>
            (await Board(group)).GetProperty("notes").EnumerateArray().Select(n => (n.GetProperty("kind").GetString(), n.TryGetProperty("mode", out var mode) ? mode.GetString() : null)).ToList();
        Assert.Equal([("NotFollowed", "CableCar")], await Notes("wat"));
        Assert.Equal([("NothingInLiveData", null), ("NotFollowed", "CableCar")], await Notes("ken")); // its Tube is followed, and has nothing
    }

    [Fact]
    public async Task Names_keep_the_brackets_that_every_stop_of_the_station_has()
    {
        Assert.Equal("Kensington (Olympia)", (await Board("ken")).GetProperty("name").GetString());
        Assert.Equal(["Kensington (Olympia)"], All(await Get("/api/search?q=olympia"), "name"));
        Assert.Equal(["Paddington (H&C Line)"], All((await Board("pad")).GetProperty("stops"), "name"));
        Assert.Equal("Market", (await Board("market")).GetProperty("name").GetString()); // the commonest name
    }

    [Theory]
    [InlineData("elephant and castle"), InlineData("Elephant & Castle"), InlineData("elephant castle")]
    public async Task Search_takes_and_for_the_sign(string text) =>
        Assert.Equal(["Elephant & Castle"], All(await Get($"/api/search?q={Uri.EscapeDataString(text)}"), "name"));

    [Fact]
    public async Task Search_gives_stations_with_the_word_before_bus_stops() =>
        Assert.Equal("North Harrow", All(await Get("/api/search?q=harrow"), "name")[0]);

    [Fact]
    public async Task Boards_come_in_the_order_asked_each_with_its_own_departures()
    {
        picture.Replace("unified-bus", [Row("9", Mode.Bus, "A", "busA", 60), Row("110", Mode.Bus, "F", "far", 60)]);
        var boards = (await Get("/api/boards?groups=far,HUBHMS,far")).GetProperty("boards").EnumerateArray().ToList();
        Assert.Equal(["far", "HUBHMS"], boards.Select(b => b.GetProperty("group").GetString()));
        Assert.Equal(["110", "9"], boards.Select(b => Assert.Single(All(b.GetProperty("departures"), "line"))));
    }

    [Fact]
    public async Task Boards_are_for_1_to_12_known_groups()
    {
        string Rows(int count) => string.Join(',', Enumerable.Range(0, count).Select(i => $"row{i}"));
        Assert.Equal(HttpStatusCode.OK, await Code($"/api/boards?groups={Rows(12)}"));
        Assert.Equal(HttpStatusCode.BadRequest, await Code($"/api/boards?groups={Rows(13)}"));
        Assert.Equal(HttpStatusCode.BadRequest, await Code("/api/boards?groups="));
        Assert.Equal(HttpStatusCode.BadRequest, await Code("/api/boards"));
        var unknown = await http.GetAsync("/api/boards?groups=far,gone", Stop);
        Assert.Equal((HttpStatusCode.NotFound, true), (unknown.StatusCode, unknown.Headers.CacheControl?.NoStore));
    }

    [Fact]
    public async Task Request_logs_hold_no_query_string()
    {
        app.MapGet("/fails", string () => throw new InvalidOperationException("Made to fail"));
        foreach (var url in (string[])["/api/stops?bbox=-0.21,51.49,-0.19,51.51", "/api/stops?bbox=-0.21,51.49", "/api/search?q=hammersmith", "/api/boards?groups=HUBHMS", "/api/boards?groups=gone", "/fails?bbox=-0.21"])
            await http.GetAsync(url, Stop);
        Assert.Contains(logs.Lines, l => l.Contains("Made to fail")); // so the logs are really read
        Assert.DoesNotContain(logs.Lines, l => l.Contains("-0.21") || l.Contains("hammersmith") || l.Contains("HUBHMS") || l.Contains("gone"));
    }

    [Fact]
    public async Task Stops_and_search_are_there_with_pretend_vehicles_and_boards_too_with_live_ones()
    {
        await using var pretend = MapServer.BuildPretend(Network(), 1, Folder, Folder, "http://127.0.0.1:0");
        await using var live = LiveServer.Build(Network(), "SECRET", "countdown", new Polling.Stub(_ => Ok("[]")), clock, Folder, Folder, "http://127.0.0.1:0");
        foreach (var (server, boards) in new[] { (pretend, HttpStatusCode.NotFound), (live, HttpStatusCode.OK) })
        {
            await server.StartAsync(Stop);
            var address = server.Urls.First();
            Assert.Equal(HttpStatusCode.OK, await Code($"{address}/api/stops?bbox=-0.25,51.45,-0.15,51.55"));
            Assert.Equal(HttpStatusCode.OK, await Code($"{address}/api/search?q=acton"));
            Assert.Equal(boards, await Code($"{address}/api/boards?groups=far"));
            await server.StopAsync(Stop);
        }
    }

    internal sealed class Logs : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Lines { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Lines.Enqueue($"{formatter(state, exception)} {exception}");
    }
}
