using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Transport.App.Api;
using Transport.App.Polling;
using static Transport.App.Tests.Polling.Stub;

namespace Transport.App.Tests.Polling;

public sealed class LiveServerTests
{
    static readonly string Folder = AppContext.BaseDirectory;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Arrivals_are_measured_only_when_a_file_is_given(bool given)
    {
        var folder = Directory.CreateTempSubdirectory("accuracy-");
        var file = System.IO.Path.Combine(folder.FullName, "accuracy.db");
        var clock = new FakeTimeProvider(Noon);
        HttpResponseMessage Answers(Uri url)
        {
            var sec = (clock.GetUtcNow() - Noon).TotalSeconds;
            return url.AbsolutePath.EndsWith("/Status") ? Ok(Status(10))
                : url.Host.StartsWith("countdown") ? Ok(Countdown(clock.GetUtcNow(), [.. new[] { ("b", 330.0), ("d", 3000) }.Where(c => c.Item2 >= sec).Select(c => (c.Item1, c.Item2 - sec))])) : Ok("[]");
        }
        await using (var app = LiveServer.Build(MadeNetwork(), "SECRET", "countdown", new Stub(Answers), clock, Folder, Folder, "http://127.0.0.1:0", given ? file : null))
        {
            await app.StartAsync();
            using var http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
            JsonElement measured = default;
            for (var i = 1; i <= 700; i++)
            {
                clock.Advance(TimeSpan.FromSeconds(1));
                await Task.Delay(5);
                if (i % 50 != 0) continue;
                measured = JsonDocument.Parse(await http.GetStringAsync("/health")).RootElement.GetProperty("measured");
                if (given && measured.GetProperty("arrivals").GetInt64() == 1) break;
            }
            if (given) Assert.Equal((1, 0), (measured.GetProperty("arrivals").GetInt64(), measured.GetProperty("failures").GetInt32()));
            else Assert.Equal(JsonValueKind.Null, measured.ValueKind);
            await app.StopAsync();
        }
        Assert.Equal(given, File.Exists(file));
        folder.Delete(true);
    }

    [Fact]
    public async Task Health_is_503_only_when_every_source_is_down_and_shows_no_key()
    {
        var clock = new FakeTimeProvider(Noon);
        var (tube, rest) = (true, true);
        HttpResponseMessage Answers(Uri url) =>
            url.AbsolutePath.Contains("/tube/Arrivals") ? tube ? Ok(Tube(clock.GetUtcNow(), ("w", 60), ("x", 180))) : throw new HttpRequestException(url.ToString())
            : !rest ? throw new HttpRequestException(url.ToString())
            : url.AbsolutePath.EndsWith("/Status") ? Ok(Status(10)) : url.Host.StartsWith("countdown") ? Ok(Countdown(clock.GetUtcNow(), ("b", 60), ("c", 180))) : Ok("[]");
        await using var app = LiveServer.Build(MadeNetwork(), "SECRET", "countdown", new Stub(Answers), clock, Folder, Folder, "http://127.0.0.1:0");
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };

        var health = await Until(h => h.State == "ok" && h.States.Values.All(s => s == "ok") && h.Vehicles == 2);
        Assert.Equal((HttpStatusCode.OK, "ok"), (health.Code, health.State));
        Assert.True(JsonDocument.Parse(await http.GetStringAsync("/health")).RootElement.GetProperty("requestsLastMinute").GetInt32() > 0); // so the pacer is in place

        rest = false;
        health = await Until(h => h.States["countdown"] == "down" && h.States["status"] == "down");
        Assert.Equal((HttpStatusCode.OK, "degraded"), (health.Code, health.State));

        tube = false;
        health = await Until(h => h.States.Values.All(s => s == "down"));
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "down"), (health.Code, health.State));
        await app.StopAsync();

        async Task<(HttpStatusCode Code, string? State, Dictionary<string, string?> States, int Vehicles)> Until(Func<(HttpStatusCode Code, string? State, Dictionary<string, string?> States, int Vehicles), bool> reached)
        {
            for (var i = 0; i < 400; i++)
            {
                clock.Advance(TimeSpan.FromSeconds(1));
                await Task.Delay(10);
                var answer = await http.GetAsync("/health");
                var text = await answer.Content.ReadAsStringAsync();
                Assert.DoesNotContain("SECRET", text);
                Assert.DoesNotContain("http", text);
                var json = JsonDocument.Parse(text).RootElement;
                var now = (answer.StatusCode, json.GetProperty("state").GetString(),
                    json.GetProperty("sources").EnumerateArray().ToDictionary(s => s.GetProperty("name").GetString()!, s => s.GetProperty("state").GetString()), json.GetProperty("vehicles").GetInt32());
                if (reached(now)) return now;
            }
            throw new TimeoutException();
        }
    }

    [Fact]
    public async Task A_live_train_reaches_the_browser_and_its_details_are_found_by_the_key_with_a_slash()
    {
        var clock = new FakeTimeProvider(Noon);
        HttpResponseMessage Answers(Uri url) => url.AbsolutePath.Contains("/tube/Arrivals") ? Ok(Tube(clock.GetUtcNow(), ("w", 60), ("x", 180)))
            : url.AbsolutePath.EndsWith("/Status") ? Ok(Status(10)) : url.Host.StartsWith("countdown") ? Ok(Countdown(clock.GetUtcNow(), ("b", 60))) : Ok("[]");
        await using var app = LiveServer.Build(MadeNetwork(), "SECRET", "countdown", new Stub(Answers), clock, Folder, Folder, "http://127.0.0.1:0");
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        for (var i = 0; i < 400 && !(await http.GetStringAsync("/health")).Contains("\"vehicles\":2"); i++) { clock.Advance(TimeSpan.FromSeconds(1)); await Task.Delay(10); }

        using var socket = new System.Net.WebSockets.ClientWebSocket();
        await socket.ConnectAsync(new Uri(app.Urls.First().Replace("http", "ws") + "/ws/map"), default);
        await socket.SendAsync("""{"type":"view","bbox":[-0.1,51.4,0.1,51.6],"zoom":14}"""u8.ToArray(), System.Net.WebSockets.WebSocketMessageType.Text, true, default);
        var (buffer, text) = (new byte[65536], "");
        while (!text.Contains("\"full\"")) text = System.Text.Encoding.UTF8.GetString(buffer, 0, (await socket.ReceiveAsync(buffer, default)).Count);
        Assert.Contains("victoria/101", text);
        Assert.Contains("\"pretend\":false", text);
        var details = JsonDocument.Parse(await http.GetStringAsync("/api/vehicles/victoria%2F101")).RootElement;
        Assert.Equal("w", details.GetProperty("next")[0].GetProperty("name").GetString());
        Assert.Equal(1, JsonDocument.Parse(await http.GetStringAsync("/health")).RootElement.GetProperty("sockets").GetInt32());
        await app.StopAsync();
    }

    [Fact]
    public async Task A_picture_that_stands_still_is_degraded_though_every_source_is_ok()
    {
        var (clock, picture, health) = (new FakeTimeProvider(Noon), new LivePicture(MadeNetwork()), new SourceHealth());
        health.Expect("tube", TimeSpan.FromMinutes(10));
        health.Good("tube", new(1, 0, null), Noon);
        picture.Step(Noon);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        await using var app = builder.Build();
        var map = new Transport.App.Map.LiveMap(MadeNetwork(), picture, health);
        map.Take(Noon);
        app.MapLiveHealth(picture, health, clock, map);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        async Task<string?> State() => JsonDocument.Parse(await http.GetStringAsync("/health")).RootElement.GetProperty("state").GetString();
        Assert.Equal("ok", await State());
        clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal("degraded", await State());
        picture.Step(clock.GetUtcNow()); // the picture moves, but browsers do not get it
        Assert.Equal("degraded", await State());
        map.Take(clock.GetUtcNow());
        Assert.Equal("ok", await State());
        await app.StopAsync();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void Does_not_start_without_a_key(string? key) =>
        Assert.ThrowsAny<ArgumentException>(() => LiveServer.Build(MadeNetwork(), key, "countdown", new Stub(_ => Ok("")), TimeProvider.System, Folder, Folder, "http://127.0.0.1:0"));
}
