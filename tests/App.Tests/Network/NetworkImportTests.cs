using System.Net;
using System.Text;
using Transport.App.Network;
using Transport.Core;
using Transport.Core.Network;

namespace Transport.App.Tests.Network;

public sealed class NetworkImportTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory("network-").FullName;
    readonly FakeTfl tfl = new();
    string Database => Path.Combine(folder, "network.db");

    public void Dispose() => Directory.Delete(folder, true);

    Task<ImportResult> Import() => new NetworkImport(new HttpClient(tfl) { BaseAddress = new Uri("https://api.test") }, null, TimeSpan.Zero, null).RunAsync(Database, default);

    [Fact]
    public async Task Imports_real_routes_and_finds_stops()
    {
        await Import();
        var store = NetworkStore.Load(Database);

        Assert.Equal("HUBKGX", store.Find("490000129R")!.GroupId);
        Assert.Equal(Mode.Tube, store.Find("940GZZLUKSX")!.Mode);
        Assert.Contains(store.StopsInGroup("HUBKGX"), s => s.Id == "940GZZLUKSX");
        Assert.Contains(store.StopsInGroup("HUBKGX"), s => s.Id == "490001172X");
        Assert.Contains(store.StopsIn(51.52, -0.13, 51.54, -0.11), s => s.Id == "940GZZLUKSX");
        Assert.DoesNotContain(store.StopsIn(51.52, -0.13, 51.54, -0.11), s => s.Id == "940GZZLUBXN");
        Assert.Null(store.Find("nowhere"));
    }

    [Fact]
    public async Task Finds_a_station_by_its_platform_id()
    {
        await Import();
        var stop = NetworkStore.Load(Database).Find("9400ZZCRADD1")!;
        Assert.Equal(("940GZZCRADD", Mode.Tram), (stop.Id, stop.Mode));
    }

    [Fact]
    public async Task Search_ignores_case_and_punctuation_and_gives_a_station_once()
    {
        await Import();
        var store = NetworkStore.Load(Database);
        Assert.Equal("King's Cross St. Pancras Underground Station", Assert.Single(store.Search("KINGS cross", 20)).Name);
        Assert.Equal("940GZZLUKSX", Assert.Single(store.Search("king’s cross st pancras", 20)).Id);
        Assert.Empty(store.Search("100% _nothing", 20));
        Assert.Equal(3, store.Search("st", 3).Count);
    }

    [Fact]
    public async Task Knows_the_last_stop_of_each_route_and_direction()
    {
        await Import();
        var store = NetworkStore.Load(Database);
        var last = store.StopOrder("73", "inbound").Single()[^1];
        Assert.True(store.IsLastStop("73", "inbound", last));
        Assert.False(store.IsLastStop("73", "inbound", "490012837K"));
        Assert.False(store.IsLastStop("73", "outbound", last));
        // Tram routes from New Addington end at Church Street, which the Wimbledon trams run through.
        Assert.False(store.IsLastStop("tram", "outbound", "940GZZCRCHR"));
        Assert.True(store.IsLastStop("tram", "outbound", "940GZZCRWMB"));
    }

    [Fact]
    public async Task Refuses_an_import_that_shrank()
    {
        await Import();
        tfl.Without("73");

        var error = await Assert.ThrowsAsync<ImportRefusedException>(Import);

        Assert.Contains("Bus", error.Message);
        Assert.NotNull(NetworkStore.Load(Database).Find("490012837K"));
        Assert.Equal(["network.db"], Directory.GetFiles(folder).Select(Path.GetFileName));
    }

    [Fact]
    public async Task A_failed_request_keeps_the_old_data_and_never_shows_the_key()
    {
        await Import();
        tfl.Throw("/Line/victoria/Route/Sequence/outbound");
        var import = new NetworkImport(new HttpClient(tfl) { BaseAddress = new Uri("https://api.test") }, "SECRET", TimeSpan.Zero, null);

        var error = await Assert.ThrowsAsync<ImportRefusedException>(() => import.RunAsync(Database, default));

        Assert.DoesNotContain("SECRET", error.ToString());
        Assert.NotNull(NetworkStore.Load(Database).Find("940GZZLUBXN"));
    }

    [Fact]
    public async Task Replaces_the_database_in_one_step()
    {
        await Import();
        var before = NetworkStore.Load(Database);
        tfl.Rename("Brixton Underground Station", "New Brixton");
        var done = false;
        // Reads all the time, so also while the new data is written. A half-written file would throw or have no Brixton.
        var reading = Task.Run(() =>
        {
            var seen = new List<string>();
            while (!Volatile.Read(ref done)) seen.Add(NetworkStore.Load(Database).Find("940GZZLUBXN")!.Name);
            return seen;
        });
        for (var i = 0; i < 5; i++) await Import();
        Volatile.Write(ref done, true);

        Assert.Equal(["Brixton Underground Station", "New Brixton"], (await reading).Append("New Brixton").Distinct());
        Assert.Equal("Brixton Underground Station", before.Find("940GZZLUBXN")!.Name);
        Assert.Equal("New Brixton", NetworkStore.Load(Database).Find("940GZZLUBXN")!.Name);
    }

    [Fact]
    public async Task Routes_keep_their_shape_and_distances()
    {
        var result = await Import();
        var store = NetworkStore.Load(Database);

        var bus = Assert.Single(store.RoutesOf("73"));
        Assert.Equal(("73/inbound/0", Mode.Bus, "inbound", ShapeSource.Tfl), (bus.Id, bus.Mode, bus.Direction, bus.Source));
        Assert.Equal(34, bus.Stops.Count);
        Assert.True(bus.Shape.Count > 100);
        Assert.InRange(Geo.Metres(bus.At(bus.Stops[5].DistanceM), Place(store, bus.Stops[5].StopId)), 0, 100);
        Assert.Equal(3, store.RoutesOf("tram").Count);
        Assert.Empty(store.RoutesOf("nowhere"));

        // No track file was given, so rail is drawn straight, and the import says which.
        Assert.Contains("victoria/outbound/0 Brixton to Walthamstow Central", result.Straight);
        Assert.DoesNotContain(result.Straight, r => r.StartsWith("73"));
    }

    static LatLon Place(NetworkStore store, string id) => store.Find(id) is { } s ? new(s.Lat, s.Lon) : default;

    [Fact]
    public async Task Refuses_when_one_line_or_the_platforms_are_lost()
    {
        await Import();
        tfl.NotFound("/Line/victoria/Route/Sequence/outbound");
        Assert.Contains("victoria", (await Assert.ThrowsAsync<ImportRefusedException>(Import)).Message);

        tfl.NotFound("/Line/tram/StopPoints");
        Assert.Contains("tram", (await Assert.ThrowsAsync<ImportRefusedException>(Import)).Message);
        Assert.NotNull(NetworkStore.Load(Database).Find("9400ZZCRADD1"));
    }

    [Fact]
    public async Task Refuses_when_only_one_mode_lost_its_shapes()
    {
        await Import();
        // As if there had been many shaped bus routes and one shaped Tube route.
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Database};Pooling=False"))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "UPDATE routes SET source = 'Osm' WHERE line_id = 'victoria'";
            command.ExecuteNonQuery();
        }
        Assert.Contains("Tube", (await Assert.ThrowsAsync<ImportRefusedException>(Import)).Message);
    }

    [Fact]
    public async Task A_bus_route_TfL_no_longer_lists_is_reported_not_refused()
    {
        for (var i = 1; i <= 12; i++) tfl.AlsoBus($"n{i}");
        await Import();
        tfl.Without("n7");
        Assert.Equal(["n7"], (await Import()).Gone);
    }

    [Fact]
    public async Task Refuses_an_import_that_lost_its_tracks()
    {
        await Import();
        tfl.WithoutShapes = true;
        var error = await Assert.ThrowsAsync<ImportRefusedException>(Import);
        Assert.Contains("shape", error.Message);
    }

    [Fact]
    public async Task Waits_when_told_to_slow_down()
    {
        tfl.TooManyFirst = 5; // more than the three failures that would end it
        await Import();
        Assert.NotNull(NetworkStore.Load(Database).Find("940GZZLUBXN"));
    }

    [Fact]
    public async Task Kept_responses_are_used_only_when_asked()
    {
        var kept = Path.Combine(folder, "kept");
        NetworkImport With(bool reuse) => new(new HttpClient(new KeptResponses(kept, reuse, tfl)) { BaseAddress = new Uri("https://api.test") }, "SECRET", TimeSpan.Zero, null);
        await With(false).RunAsync(Database, default);
        var asked = 0;
        tfl.OnRequest = () => Interlocked.Increment(ref asked);

        await With(true).RunAsync(Database, default);
        Assert.Equal(0, asked);
        Assert.NotNull(NetworkStore.Load(Database).Find("940GZZLUBXN"));
        Assert.DoesNotContain(Directory.GetFiles(kept, "*", SearchOption.AllDirectories), f => f.Contains("SECRET"));

        await With(false).RunAsync(Database, default);
        Assert.NotEqual(0, asked);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"lineId\":")]
    public async Task A_broken_answer_is_not_kept(string body)
    {
        var kept = Path.Combine(folder, "kept");
        HttpClient Client(HttpMessageHandler inner) => new(new KeptResponses(kept, true, inner)) { BaseAddress = new Uri("https://api.test") };
        await Client(new Answer(HttpStatusCode.OK, body)).GetAsync("/Line/x");
        Assert.Equal("{}", await (await Client(new Answer(HttpStatusCode.OK, "{}")).GetAsync("/Line/x")).Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.NotFound, (await Client(new Answer(HttpStatusCode.NotFound, "")).GetAsync("/Line/y")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Client(new Answer(HttpStatusCode.OK, "{}")).GetAsync("/Line/y")).StatusCode);
    }

    sealed class Answer(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
    }

    [Fact]
    public async Task A_line_that_passes_its_last_stop_on_the_way_does_not_end_there()
    {
        // The Circle line outbound calls at Edgware Road tenth, and ends there.
        await Import();
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Database};Pooling=False"))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "UPDATE route_stops SET stop_id = '940GZZLUWWL' WHERE route_id = 'victoria/outbound/0' AND sequence = 5";
            command.ExecuteNonQuery();
        }
        Assert.False(NetworkStore.Load(Database).IsLastStop("victoria", "outbound", "940GZZLUWWL"));
    }

    /// <summary>Answers like api.tfl.gov.uk for one bus route, one Tube line and the trams.</summary>
    sealed class FakeTfl : HttpMessageHandler
    {
        readonly Dictionary<string, string> lines = new() { ["73"] = "bus", ["victoria"] = "tube", ["tram"] = "tram" };
        string? throwing, missing;
        (string From, string To)? rename;
        public Action? OnRequest;
        public bool WithoutShapes;
        public int TooManyFirst;

        public void Without(string line) => lines.Remove(line);
        public void Throw(string path) => throwing = path;
        public void NotFound(string path) => missing = path;
        public void AlsoBus(string line) => lines[line] = "bus";
        public void Rename(string from, string to) => rename = (from, to);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            OnRequest?.Invoke();
            if (Interlocked.Decrement(ref TooManyFirst) >= 0) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
            var path = request.RequestUri!.AbsolutePath;
            if (path == throwing) throw new HttpRequestException($"no answer from {request.RequestUri}");
            if (path == missing) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            var body = path.Split('/', StringSplitOptions.RemoveEmptyEntries) switch
            {
                ["Line", "Mode", _] => $"[{string.Join(',', lines.Select(l => $$"""{"id":"{{l.Key}}","name":"{{l.Key}}","modeName":"{{l.Value}}"}"""))}]",
                ["Line", "tram", "StopPoints"] => Read("tram-stoppoints.json"),
                ["Line", var line, "Route", "Sequence", var direction] => Read($"{(line.StartsWith('n') ? "73" : line)}-{direction}.json")?.Replace("\"lineId\": \"73\"", $"\"lineId\": \"{line}\""),
                _ => null,
            };
            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }

        string? Read(string name)
        {
            var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "routes", name);
            if (!File.Exists(path)) return null;
            var text = File.ReadAllText(path);
            if (WithoutShapes) text = text.Replace("\"lineStrings\"", "\"none\"");
            return rename is { } r ? text.Replace(r.From, r.To) : text;
        }
    }
}
