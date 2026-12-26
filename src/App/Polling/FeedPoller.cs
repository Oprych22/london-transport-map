using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Transport.App.Polling;

/// <summary>Asks one URL again and again. Whatever goes wrong is noted in the health and tried again later. Never logs the URL: it holds a key.</summary>
public sealed class FeedPoller : BackgroundService
{
    static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(30), LongestAsked = TimeSpan.FromHours(1);
    static readonly TimeSpan[] AfterFailures = [TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(120), TimeSpan.FromSeconds(300)];

    readonly PolledFeed feed;
    readonly HttpClient http;
    readonly SourceHealth health;
    readonly TimeProvider clock;
    readonly ILogger log;
    readonly string label;
    int failures;
    string? logged;

    public FeedPoller(PolledFeed feed, HttpClient http, SourceHealth health, TimeProvider clock, ILogger log)
    {
        (this.feed, this.http, this.health, this.clock, this.log) = (feed, http, health, clock, log);
        health.Expect(feed.Name, feed.Every, feed.Part, feed.Line);
        label = feed.Part ?? feed.Name;
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await Task.Delay(feed.StartAfter, clock, stop);
        while (true) await Task.Delay(await PollOnceAsync(stop), clock, stop);
    }

    /// <summary>Asks once and gives the time to wait before the next.</summary>
    public async Task<TimeSpan> PollOnceAsync(CancellationToken stop)
    {
        var started = clock.GetTimestamp(); // not the time of day: that can be set back
        RetryConditionHeaderValue? retry = null;
        string why;
        // HttpClient's own timeout ends at the headers, and a body can stall for ever.
        using var limit = new CancellationTokenSource(GiveUpAfter, clock);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(stop, limit.Token);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, feed.Url);
            request.Headers.AcceptEncoding.ParseAdd("gzip");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, either.Token);
            if (response.IsSuccessStatusCode)
            {
                using var body = new MemoryStream(); // the readers cannot be stopped half way, so first all of it, still packed
                await response.Content.CopyToAsync(body, either.Token);
                body.Position = 0;
                await using Stream unpacked = response.Content.Headers.ContentEncoding.Contains("gzip") ? new GZipStream(body, CompressionMode.Decompress) : body;
                var answer = feed.Take(unpacked);
                Note(health.Good(feed.Name, answer, clock.GetUtcNow(), feed.Part));
                failures = 0;
                if (answer.AskAgain is { } wait) return wait;
                var left = feed.Every - clock.GetElapsedTime(started);
                return left > TimeSpan.Zero ? left : TimeSpan.Zero;
            }
            why = $"HTTP {(int)response.StatusCode}";
            retry = response.Headers.RetryAfter;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException) { why = "no answer"; }
        catch (Exception e)
        {
            why = "unreadable answer";
            // Broken answers happen. Anything else is a fault of ours, and one feed's fault must not end the others.
            if (e is not (JsonException or FormatException or InvalidDataException or System.Xml.XmlException)) log.LogError("{Source}: {Fault}\n{Trace}", label, e.GetType().Name, e.StackTrace);
        }

        health.Failed(feed.Name, why, feed.Part);
        Note(why);
        var pause = AfterFailures[Math.Min(failures++, AfterFailures.Length - 1)];
        if ((retry?.Delta ?? retry?.Date - clock.GetUtcNow()) is { } asked) pause = TimeSpan.FromTicks(Math.Clamp(asked.Ticks, AfterFailures[0].Ticks, LongestAsked.Ticks));
        return pause;
    }

    void Note(string? why)
    {
        if (why != logged) log.LogWarning("{Source}: {Why}", label, why ?? "ok");
        logged = why;
    }
}
