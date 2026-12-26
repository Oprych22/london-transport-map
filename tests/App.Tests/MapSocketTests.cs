using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Transport.App.Api;
using Transport.App.Map;
using Transport.Core;

namespace Transport.App.Tests;

public sealed class MapSocketTests : IAsyncLifetime
{
    sealed class MadeMap : IMovingMap
    {
        public bool Pretend => false;
        public Latest<MapPicture> Newest { get; } = new(new(Noon, new Dictionary<string, Placed>()));
        public string State = "ok";
        public MapSources Sources(DateTimeOffset now) => State == "broken" ? throw new InvalidOperationException() : new([new("Tube", State, 1)], [new("dlr", "Planned Closure")]);
        public VehicleDetails? Find(string key, DateTimeOffset now) => null;
        /// <summary>One vehicle in the middle of the city for each key.</summary>
        public void Show(DateTimeOffset at, params string[] keys) => Newest.Set(new(at, keys.ToDictionary(k => k,
            k => new Placed(new(k, 1, "r", at.ToUnixTimeMilliseconds(), [1, 2], "est", at.ToUnixTimeMilliseconds()), Mode.Tube, 51.5, -0.1, 51.5, -0.1))));
    }

    static readonly DateTimeOffset Noon = new(2027, 1, 5, 12, 0, 0, TimeSpan.Zero);
    const string City = """{"type":"view","bbox":[-0.15,51.45,-0.05,51.55],"zoom":14}""", Elsewhere = """{"type":"view","bbox":[0.15,51.45,0.25,51.55],"zoom":14}""";
    readonly FakeTimeProvider clock = new(Noon);
    readonly MadeMap map = new();
    readonly PublicSide open = new($"http://127.0.0.1:{FreePort()}", 1);
    WebApplication app = null!;
    MapSocket sockets = null!;
    static CancellationToken Stop => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0", open.Address);
        builder.Logging.ClearProviders();
        app = builder.Build();
        app.UseWebSockets();
        sockets = app.MapSockets(map, "v1", clock, most: 2, open);
        await app.StartAsync(Stop);
        map.Show(Noon, "a");
    }

    public async ValueTask DisposeAsync() => await app.DisposeAsync();

    async Task<ClientWebSocket> Open(string? address = null)
    {
        var socket = new ClientWebSocket();
        await socket.ConnectAsync(new Uri((address ?? app.Urls.First(u => u != open.Address)).Replace("http", "ws") + "/ws/map"), Stop);
        return socket;
    }

    /// <summary>A port nobody listens on, for an address that must be known before the server starts.</summary>
    public static int FreePort()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    }

    [Fact]
    public async Task The_public_side_has_its_own_smaller_number_of_places_and_leaves_the_others_free()
    {
        using var first = await Open(open.Address);
        await Assert.ThrowsAsync<WebSocketException>(() => Open(open.Address));
        using var atHome = await Open();
        await Next(atHome, "sources");
        await Say(atHome, City);
        Assert.Equal(["a"], Keys(await Next(atHome, "full")));
    }

    static Task Say(ClientWebSocket socket, string text) => socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, Stop);

    static async Task<JsonElement> Next(ClientWebSocket socket, string type)
    {
        var (buffer, all) = (new byte[8192], new MemoryStream());
        WebSocketReceiveResult part;
        do { part = await socket.ReceiveAsync(buffer, Stop); all.Write(buffer, 0, part.Count); } while (!part.EndOfMessage);
        Assert.Equal(WebSocketMessageType.Text, part.MessageType);
        var message = JsonDocument.Parse(all.ToArray()).RootElement;
        Assert.Equal(type, message.GetProperty("type").GetString());
        Assert.True(message.GetProperty("serverNow").GetInt64() >= Noon.ToUnixTimeMilliseconds());
        return message;
    }

    static string[] Keys(JsonElement message) => [.. message.GetProperty("vehicles").EnumerateArray().Select(v => v.GetProperty("k").GetString()!)];

    [Fact]
    public async Task Sources_come_first_and_all_vehicles_once_the_browser_says_where_it_looks()
    {
        using var socket = await Open();
        var sources = await Next(socket, "sources");
        Assert.Equal(("dlr", "Planned Closure"), (sources.GetProperty("closed")[0].GetProperty("line").GetString(), sources.GetProperty("closed")[0].GetProperty("words").GetString()));
        await Say(socket, City);
        var full = await Next(socket, "full");
        Assert.Equal((false, "v1", 5), (full.GetProperty("pretend").GetBoolean(), full.GetProperty("network").GetString(), full.GetProperty("stepSec").GetInt32()));
        Assert.Equal(["a"], Keys(full));

        map.Show(Noon.AddSeconds(5), "a", "b");
        Assert.Equal(["b"], Keys(await Next(socket, "update")));
        map.Show(Noon.AddSeconds(10), "b");
        Assert.Equal("a", (await Next(socket, "gone")).GetProperty("keys")[0].GetString());
    }

    [Fact]
    public async Task Moving_the_map_is_answered_without_waiting_for_the_next_picture()
    {
        using var socket = await Open();
        await Next(socket, "sources");
        await Say(socket, Elsewhere);
        Assert.Empty(Keys(await Next(socket, "full")));
        await Say(socket, City);
        Assert.Equal(["a"], Keys(await Next(socket, "update")));
    }

    [Fact]
    public async Task A_new_connection_starts_with_everything_again()
    {
        for (var i = 0; i < 2; i++)
        {
            using var socket = await Open();
            await Next(socket, "sources");
            await Say(socket, City);
            Assert.Equal(["a"], Keys(await Next(socket, "full")));
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, Stop);
        }
    }

    [Fact]
    public async Task Sources_come_every_15_s_though_nothing_moves_and_at_once_when_they_change()
    {
        using var socket = await Open();
        await Next(socket, "sources");
        await Say(socket, City);
        await Next(socket, "full");
        map.State = "down";
        map.Show(Noon.AddSeconds(1), "a");
        Assert.Equal("down", (await Next(socket, "sources")).GetProperty("sources")[0].GetProperty("state").GetString());
        var next = Next(socket, "sources");
        for (var i = 0; i < 200 && !next.IsCompleted; i++) { clock.Advance(TimeSpan.FromSeconds(1)); await Task.Delay(10, Stop); }
        await next;
        Assert.InRange((clock.GetUtcNow() - Noon).TotalSeconds, 15, 30);
    }

    [Fact]
    public async Task A_slow_browser_gets_the_newest_state_and_no_queue()
    {
        var (told, may) = (new List<string>(), new SemaphoreSlim(0));
        var looks = new Latest<MapView?>(new(51.45, -0.15, 51.55, -0.05, 14, null));
        using var done = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        var keeping = MapSocket.Keep(map, "v1", looks, async message =>
        {
            lock (told) told.Add(Encoding.UTF8.GetString(message));
            await may.WaitAsync(done.Token);
        }, clock, done.Token);
        async Task Until(int count) { while (true) { lock (told) if (told.Count >= count) return; await Task.Delay(5, Stop); } }
        await Until(1); // sources
        may.Release();
        await Until(2); // full, and its sending takes long
        for (var i = 1; i <= 50; i++) map.Show(Noon.AddSeconds(i), "a", $"b{i}");
        may.Release();
        await Until(3);
        may.Release();
        await Task.Delay(100, Stop);
        Assert.Equal(3, told.Count);
        Assert.Contains("\"b50\"", told[2]);
        Assert.DoesNotContain("\"b49\"", told[2]);
        done.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => keeping);
    }

    [Theory]
    [InlineData("""{"type":"view","bbox":[1,2,3],"zoom":14}""")]
    [InlineData("""{"type":"other"}""")]
    [InlineData(null)] // too long
    public async Task A_bad_message_closes_only_that_socket(string? text)
    {
        using var other = await Open();
        using var socket = await Open();
        await Next(other, "sources");
        await Next(socket, "sources");
        await Say(socket, text ?? $$"""{"type":"view","bbox":[-0.15,51.45,-0.05,51.55],"zoom":14,"chosen":"{{new string('a', 2000)}}"}""");
        Assert.Equal(WebSocketMessageType.Close, (await socket.ReceiveAsync(new byte[1000], Stop)).MessageType);
        await Say(other, City);
        await Next(other, "full");
    }

    [Fact]
    public async Task When_the_sending_fails_the_socket_ends_so_that_the_browser_comes_again()
    {
        using var socket = await Open();
        await Next(socket, "sources");
        map.State = "broken";
        map.Show(Noon.AddSeconds(1), "a");
        try { Assert.Equal(WebSocketMessageType.Close, (await socket.ReceiveAsync(new byte[1000], Stop).WaitAsync(TimeSpan.FromSeconds(5), Stop)).MessageType); }
        catch (WebSocketException) { } // cut off: also an end
    }

    [Fact]
    public async Task A_browser_that_stops_reading_loses_its_place()
    {
        using var socket = await Open();
        await Say(socket, City);
        var keys = Enumerable.Range(0, 40_000).Select(i => $"a-vehicle-with-a-long-name-{i}").ToArray();
        for (var i = 0; i < 400 && (i < 5 || sockets.Open > 0); i++)
        {
            if (i < 5) map.Show(Noon.AddSeconds(i * 20), keys); // more than the buffers hold
            clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(20, Stop);
        }
        Assert.Equal(0, sockets.Open);
    }

    [Fact]
    public async Task One_socket_too_many_is_refused_and_a_place_that_comes_free_can_be_taken()
    {
        using var first = await Open();
        using var second = await Open();
        await Assert.ThrowsAsync<WebSocketException>(() => Open());
        await first.CloseAsync(WebSocketCloseStatus.NormalClosure, null, Stop);
        for (var i = 0; ; i++)
            try { using var third = await Open(); break; }
            catch (WebSocketException) when (i < 100) { await Task.Delay(10, Stop); }
    }
}
