using System.Net.WebSockets;
using System.Text.Json;
using Transport.App.Map;

namespace Transport.App.Api;

/// <summary>
/// /ws/map. The browser says where it looks and gets every vehicle there ("full"), and after that only what it needs ("update", "gone"). "sources"
/// says how the feeds do. Each message carries the server's time, and "time" asks for just that.
/// </summary>
public sealed class MapSocket(IMovingMap map, string network, TimeProvider clock, int most, PublicSide? publicSide = null)
{
    /// <summary>A browser that hears nothing for 45 s connects again.</summary>
    static readonly TimeSpan LongestSilence = TimeSpan.FromSeconds(15), LongestSend = TimeSpan.FromSeconds(30);
    const int LongestMessage = 1024;
    int open, openPublic;

    public int Open => Volatile.Read(ref open);
    /// <summary>How many of them came in by the public side.</summary>
    public int OpenPublic => Volatile.Read(ref openPublic);

    public async Task ServeAsync(HttpContext context, CancellationToken stopping)
    {
        if (!context.WebSockets.IsWebSocketRequest) { context.Response.StatusCode = 400; return; }
        var isPublic = publicSide?.Has(context) == true;
        if (isPublic && Interlocked.Increment(ref openPublic) > publicSide!.MostSockets) { Interlocked.Decrement(ref openPublic); context.Response.StatusCode = 503; return; }
        if (Interlocked.Increment(ref open) > most)
        {
            Interlocked.Decrement(ref open);
            if (isPublic) Interlocked.Decrement(ref openPublic);
            context.Response.StatusCode = 503;
            return;
        }
        try
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync(new WebSocketAcceptContext { DangerousEnableCompression = true }); // only public data
            using var done = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, stopping);
            using var sending = new SemaphoreSlim(1);
            async Task Send(byte[] message)
            {
                await sending.WaitAsync(done.Token);
                // A browser that stopped reading must not keep its place: cancelling a send ends the socket.
                using var late = new CancellationTokenSource(LongestSend, clock);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(done.Token, late.Token);
                try { await socket.SendAsync(message, WebSocketMessageType.Text, true, limit.Token); }
                finally { sending.Release(); }
            }
            async Task KeepSending(Latest<MapView?> looks)
            {
                // Whatever ends the sending ends the socket too, or the browser would wait for a map that never comes.
                try { await Keep(map, network, looks, Send, clock, done.Token); }
                finally { done.Cancel(); }
            }
            var looks = new Latest<MapView?>(null);
            var keeping = KeepSending(looks);
            try { await Listen(socket, looks, Send, done.Token); }
            finally
            {
                done.Cancel();
                try { await keeping; } catch (Exception e) when (IsTheEnd(e)) { }
            }
            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, new CancellationTokenSource(2000).Token);
        }
        catch (Exception e) when (IsTheEnd(e)) { }
        finally
        {
            Interlocked.Decrement(ref open);
            if (isPublic) Interlocked.Decrement(ref openPublic);
        }
    }

    static bool IsTheEnd(Exception e) => e is OperationCanceledException or WebSocketException or IOException;

    /// <summary>Tells one browser what it needs until stopped. While a message is on its way nothing is queued: the next is made from the newest picture.</summary>
    public static async Task Keep(IMovingMap map, string network, Latest<MapView?> looks, Func<byte[], Task> send, TimeProvider clock, CancellationToken stop)
    {
        var browser = new BrowserView();
        var (said, saidAt) = ("", DateTimeOffset.MinValue);
        while (true)
        {
            var (picture, moved) = map.Newest.Get();
            var (view, looked) = looks.Get();
            var now = clock.GetUtcNow();
            var sources = map.Sources(now);
            var words = JsonSerializer.Serialize(sources, MapServer.Json);
            if (words != said || now - saidAt >= LongestSilence)
            {
                (said, saidAt) = (words, now);
                await send(Bytes(new { Type = "sources", ServerNow = Now(), sources.Sources, sources.Closed, sources.Note }));
            }
            if (view is not null && browser.Next(picture, view, now) is { } changes)
            {
                if (changes.Full || changes.Vehicles.Count > 0)
                    await send(Bytes(new { Type = changes.Full ? "full" : "update", ServerNow = Now(), map.Pretend, Network = network, changes.StepSec, changes.Vehicles }));
                if (changes.Gone.Count > 0) await send(Bytes(new { Type = "gone", ServerNow = Now(), Keys = changes.Gone }));
            }
            await Task.WhenAny(moved, looked, Task.Delay(LongestSilence, clock, stop));
            stop.ThrowIfCancellationRequested();
        }

        long Now() => clock.GetUtcNow().ToUnixTimeMilliseconds();
    }

    /// <summary>Until the browser leaves or sends something else than the messages we know.</summary>
    async Task Listen(WebSocket socket, Latest<MapView?> looks, Func<byte[], Task> send, CancellationToken stop)
    {
        var buffer = new byte[LongestMessage];
        while (true)
        {
            var part = await socket.ReceiveAsync(buffer, stop);
            if (part.MessageType != WebSocketMessageType.Text || !part.EndOfMessage) return;
            try
            {
                using var message = JsonDocument.Parse(buffer.AsMemory(0, part.Count));
                var root = message.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String) return;
                if (type.ValueEquals("time") && root.TryGetProperty("id", out var given) && given.ValueKind == JsonValueKind.Number && given.TryGetInt32(out var id))
                    await send(Bytes(new { Type = "time", Id = id, ServerNow = clock.GetUtcNow().ToUnixTimeMilliseconds() }));
                else if (type.ValueEquals("view") && MapView.Read(root) is { } view) looks.Set(view);
                else return;
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { return; } // the second: text that is no text, as \ud800
        }
    }

    static byte[] Bytes(object value) => JsonSerializer.SerializeToUtf8Bytes(value, MapServer.Json);
}

public static class MapSocketEndpoint
{
    public static MapSocket MapSockets(this WebApplication app, IMovingMap map, string network, TimeProvider clock, int most = 500, PublicSide? open = null)
    {
        var socket = new MapSocket(map, network, clock, most, open);
        app.Map("/ws/map", context => socket.ServeAsync(context, app.Lifetime.ApplicationStopping));
        return socket;
    }
}
