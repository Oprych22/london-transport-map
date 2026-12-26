using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Transport.App.Map;
using Transport.App.Network;
using Transport.Core;
using Transport.Core.Network;

namespace Transport.App.Tests.Map;

public sealed class MapServerTests : IAsyncLifetime
{
    readonly string folder = Directory.CreateTempSubdirectory().FullName;
    WebApplication app = null!;
    HttpClient http = null!;
    static CancellationToken Stop => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        File.WriteAllText($"{folder}/london.pmtiles", "0123456789");
        var stops = new[]
        {
            new Stop("a", "Brixton Underground Station", null, Mode.Tube, 51.5, -0.1, "HUBBRX"), new Stop("b", "Stockwell Underground Station", null, Mode.Tube, 51.5, 0, "g2"),
            new Stop("c", "Vauxhall", "P", Mode.Bus, 51.5, -0.1, "g3"), new Stop("d", "Marble Arch", null, Mode.Bus, 51.5, 0, "g4"),
        };
        Route Line(string id, Mode mode, string from, string to) => new($"{id}/outbound/0", id, mode, "outbound", [new(51.5, -0.1), new(51.5, 0)],
            [new(from, 0, 0), new(to, 1, 6922)], ShapeSource.Osm);
        app = MapServer.BuildPretend(new NetworkStore(stops, [], [Line("victoria", Mode.Tube, "a", "b"), Line("159", Mode.Bus, "c", "d")]), 10, folder, folder, "http://127.0.0.1:0");
        await app.StartAsync(Stop);
        http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
    }

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        await app.StopAsync(CancellationToken.None);
        await app.DisposeAsync();
        Directory.Delete(folder, true);
    }

    [Fact]
    public async Task Routes_come_in_two_parts_rail_first()
    {
        var rail = await http.GetFromJsonAsync<JsonElement>("/api/routes/rail", Stop);
        var route = Assert.Single(rail.EnumerateArray().ToList());
        Assert.Equal(("victoria", "Tube", "Stockwell"), (route.GetProperty("line").GetString(), route.GetProperty("mode").GetString(), route.GetProperty("to").GetString()));
        Assert.Equal("_ibE_ibE", MapServer.Encode([new(1, 1)]));
        Assert.Single((await http.GetFromJsonAsync<JsonElement>("/api/routes/bus", Stop)).EnumerateArray().ToList());
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/routes/other", Stop)).StatusCode);
    }

    [Fact]
    public async Task Routes_and_vehicles_name_the_same_network_and_unchanged_routes_are_not_sent_again()
    {
        var first = await http.GetAsync("/api/routes/rail", Stop);
        using var socket = new ClientWebSocket();
        await socket.ConnectAsync(new Uri(http.BaseAddress!.ToString().Replace("http", "ws") + "ws/map"), Stop);
        await Next(socket);
        await Look(socket);
        Assert.Equal(first.Headers.ETag!.Tag, $"\"{(await Next(socket)).GetProperty("network").GetString()}\"");
        var again = new HttpRequestMessage(HttpMethod.Get, "/api/routes/rail") { Headers = { IfNoneMatch = { first.Headers.ETag } } };
        Assert.Equal(HttpStatusCode.NotModified, (await http.SendAsync(again, Stop)).StatusCode);
    }

    [Fact]
    public async Task Stations_are_rail_only_with_short_names()
    {
        var names = (await http.GetFromJsonAsync<JsonElement>("/api/stations", Stop)).EnumerateArray().Select(s => s.GetProperty("name").GetString());
        Assert.Equal(["Brixton", "Stockwell"], names);
        // Its group is what a board is asked by.
        Assert.All((await http.GetFromJsonAsync<JsonElement>("/api/stations", Stop)).EnumerateArray(), s => Assert.NotEqual("", s.GetProperty("group").GetString()));
    }

    [Fact]
    public async Task Tiles_are_served_in_parts()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/tiles/london.pmtiles") { Headers = { Range = new(2, 4) } };
        var answer = await http.SendAsync(request, Stop);
        Assert.Equal((HttpStatusCode.PartialContent, "234"), (answer.StatusCode, await answer.Content.ReadAsStringAsync(Stop)));
    }

    [Fact]
    public async Task The_socket_starts_with_sources_and_everything_marked_as_pretend_and_answers_the_clock()
    {
        using var socket = new ClientWebSocket();
        await socket.ConnectAsync(new Uri(http.BaseAddress!.ToString().Replace("http", "ws") + "ws/map"), Stop);
        var sources = await Next(socket);
        Assert.Equal("sources", sources.GetProperty("type").GetString());
        Assert.Contains(sources.GetProperty("sources").EnumerateArray(), s => s.GetProperty("name").GetString() == "Tube" && s.GetProperty("count").GetInt32() > 0);
        await Look(socket);
        var full = await Next(socket);
        Assert.Equal(("full", true), (full.GetProperty("type").GetString(), full.GetProperty("pretend").GetBoolean()));
        var key = full.GetProperty("vehicles")[0].GetProperty("k").GetString();

        await socket.SendAsync(Encoding.UTF8.GetBytes("""{"type":"time","id":7}"""), WebSocketMessageType.Text, true, Stop);
        var time = await Next(socket);
        Assert.Equal(("time", 7), (time.GetProperty("type").GetString(), time.GetProperty("id").GetInt32()));
        Assert.InRange(time.GetProperty("serverNow").GetInt64(), DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeMilliseconds(), DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeMilliseconds());

        var one = await http.GetFromJsonAsync<JsonElement>($"/api/vehicles/{Uri.EscapeDataString(key!)}", Stop);
        Assert.True(one.GetProperty("pretend").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/vehicles/nothing", Stop)).StatusCode);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"type":"time"}""")]
    [InlineData("[]")]
    [InlineData("""{"type":"\ud800","id":1}""")]
    public async Task A_message_that_makes_no_sense_closes_only_that_socket(string text)
    {
        using var other = new ClientWebSocket();
        using var socket = new ClientWebSocket();
        var address = new Uri(http.BaseAddress!.ToString().Replace("http", "ws") + "ws/map");
        await other.ConnectAsync(address, Stop);
        await socket.ConnectAsync(address, Stop);
        await Next(socket); await Next(other);
        await socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, Stop);
        Assert.Equal(WebSocketMessageType.Close, (await socket.ReceiveAsync(new byte[1000], Stop)).MessageType);
        await other.SendAsync(Encoding.UTF8.GetBytes("""{"type":"time","id":1}"""), WebSocketMessageType.Text, true, Stop);
        Assert.Equal("time", (await Next(other)).GetProperty("type").GetString());
    }

    static Task Look(ClientWebSocket socket) =>
        socket.SendAsync(Encoding.UTF8.GetBytes("""{"type":"view","bbox":[-0.2,51.4,0.1,51.6],"zoom":12}"""), WebSocketMessageType.Text, true, Stop);

    static async Task<JsonElement> Next(ClientWebSocket socket)
    {
        var (buffer, all) = (new byte[8192], new MemoryStream());
        WebSocketReceiveResult part;
        do { part = await socket.ReceiveAsync(buffer, Stop); all.Write(buffer, 0, part.Count); } while (!part.EndOfMessage);
        return JsonDocument.Parse(all.ToArray()).RootElement;
    }
}
