using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Transport.App.Api;
using Transport.App.Map;
using Transport.App.Network;
using Transport.Core;
using Transport.Core.Network;
using static Transport.App.Tests.Polling.Stub;

namespace Transport.App.Tests;

public sealed class HomeEndpointTests : IAsyncLifetime
{
    static CancellationToken Stop => TestContext.Current.CancellationToken;

    const string Good = """{"home":{"lat":51.4567,"lon":0.0123},"places":[{"label":" Work ","group":"HUBMKT"},{"label":"Gran","group":"gone"}]}""";
    readonly string file = Path.GetTempFileName();
    readonly StopEndpointsTests.Logs logs = new();
    readonly List<WebApplication> apps = [];

    static NetworkStore Network() => new(
        [new("marketT", "Market Underground Station", null, Mode.Tube, 51.5, 0.05, "HUBMKT"), new("marketB", "Market Station", "M", Mode.Bus, 51.6, 0.06, "HUBMKT")], new(), []);

    async Task<HttpClient> Serve(string? places)
    {
        var app = MapServer.Builder(AppContext.BaseDirectory, "http://127.0.0.1:0").Build();
        apps.Add(app);
        app.Services.GetRequiredService<ILoggerFactory>().AddProvider(logs);
        var network = Network();
        app.MapHome(network, new PretendMap(network, 0, new FakeTimeProvider(Noon)), new FakeTimeProvider(Noon), places);
        await app.StartAsync(Stop);
        return new() { BaseAddress = new Uri(app.Urls.First()) };
    }

    async Task<HttpResponseMessage> Ask(string content)
    {
        await File.WriteAllTextAsync(file, content, Stop);
        return await (await Serve(file)).GetAsync("/api/home", Stop);
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;
    public async ValueTask DisposeAsync()
    {
        foreach (var app in apps) await app.DisposeAsync();
        File.Delete(file);
    }

    [Fact]
    public async Task Gives_home_and_the_places_with_their_stops()
    {
        var answer = await Ask(Good);
        Assert.True(answer.Headers.CacheControl!.NoStore);
        var given = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(Stop)).RootElement;
        Assert.Equal(Noon.ToUnixTimeMilliseconds(), given.GetProperty("serverNow").GetInt64());
        Assert.Equal((51.4567, 0.0123), (given.GetProperty("home").GetProperty("lat").GetDouble(), given.GetProperty("home").GetProperty("lon").GetDouble()));
        Assert.Equal(JsonValueKind.Array, given.GetProperty("sources").ValueKind);
        var places = given.GetProperty("places").EnumerateArray().ToList();
        Assert.Equal(("HUBMKT", "Work", "Market", 51.5), (places[0].GetProperty("group").GetString(), places[0].GetProperty("label").GetString(), places[0].GetProperty("name").GetString(), places[0].GetProperty("lat").GetDouble()));
        Assert.Equal("Gran", places[1].GetProperty("label").GetString());
        Assert.False(places[1].TryGetProperty("lat", out _)); // its stop is not in our list any more
    }

    [Fact]
    public async Task On_the_public_side_there_is_no_home_though_the_file_is_there()
    {
        await File.WriteAllTextAsync(file, Good, Stop);
        var open = new PublicSide($"http://127.0.0.1:{MapSocketTests.FreePort()}", 1);
        var app = MapServer.Builder(AppContext.BaseDirectory, "http://127.0.0.1:0", open).Build();
        apps.Add(app);
        var network = Network();
        app.MapHome(network, new PretendMap(network, 0, new FakeTimeProvider(Noon)), new FakeTimeProvider(Noon), file, open);
        await app.StartAsync(Stop);
        using var http = new HttpClient();
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"{open.Address}/api/home", Stop)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"{app.Urls.Single(u => u != open.Address)}/api/home", Stop)).StatusCode);
    }

    [Fact]
    public async Task Without_a_file_there_is_nothing()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await (await Serve(null)).GetAsync("/api/home", Stop)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await (await Serve(file + ".none")).GetAsync("/api/home", Stop)).StatusCode);
        Assert.DoesNotContain(logs.Lines, l => l.Contains("Home board"));
    }

    [Theory]
    [InlineData("""{"home":{"lat":51.4567,"lon":0.0123},"places":[{"label":"Secret","group":"HUBMKT"},}""")]
    [InlineData(""), InlineData("null"), InlineData("""{"home":{"lat":"Secret","lon":0.0123}}""")]
    [InlineData("""{"places":[{"label":"Secret","group":"HUBMKT"}]}""")]
    [InlineData("""{"home":{"lat":51.4567},"places":[{"label":"Secret","group":"HUBMKT"}]}""")]
    [InlineData("""{"home":{"lat":0.0123,"lon":51.4567},"places":[{"label":"Secret","group":"HUBMKT"}]}""")]
    [InlineData("""{"home":{"lat":51.4567,"lon":0.0123}}"""), InlineData("""{"home":{"lat":51.4567,"lon":0.0123},"places":[]}"""), InlineData("""{"home":{"lat":51.4567,"lon":0.0123},"places":[null]}""")]
    [InlineData("""{"home":{"lat":51.4567,"lon":0.0123},"places":[{"label":" ","group":"HUBMKT"}]}"""), InlineData("""{"home":{"lat":51.4567,"lon":0.0123},"places":[{"label":"Secret"}]}""")]
    public async Task A_mistake_is_written_down_without_quoting_it(string content)
    {
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Ask(content)).StatusCode);
        Assert.Single(logs.Lines, l => l.Contains("Home board"));
        Assert.DoesNotContain(logs.Lines, l => l.Contains("Secret") || l.Contains("51.4567") || l.Contains("0.0123") || l.Contains("HUBMKT"));
    }

    [Theory]
    [InlineData(6, HttpStatusCode.OK), InlineData(7, HttpStatusCode.ServiceUnavailable)]
    public async Task At_most_six(int count, HttpStatusCode code) =>
        Assert.Equal(code, (await Ask($$"""{"home":{"lat":51.5,"lon":0},"places":[{{string.Join(',', Enumerable.Repeat("""{"label":"A","group":"HUBMKT"}""", count))}}]}""")).StatusCode);

    [Fact]
    public async Task A_change_shows_without_a_restart_and_a_fault_is_said_once()
    {
        var http = await Serve(file);
        async Task<HttpStatusCode> Now(string content)
        {
            await File.WriteAllTextAsync(file, content, Stop);
            return (await http.GetAsync("/api/home", Stop)).StatusCode;
        }
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK], [await Now(Good), await Now("{"), await Now("{"), await Now(Good)]);
        Assert.Single(logs.Lines, l => l.Contains("Home board"));
    }
}
