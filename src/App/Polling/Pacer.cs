namespace Transport.App.Polling;

/// <summary>Starts at most five requests in any second, however many come at once, and counts them. TfL allows 500 a minute.</summary>
public sealed class Pacer(TimeProvider clock, SourceHealth health, HttpMessageHandler inner) : DelegatingHandler(inner)
{
    static readonly TimeSpan Between = TimeSpan.FromMilliseconds(200);
    readonly Lock gate = new();
    readonly long began = clock.GetTimestamp(); // not the time of day: that can be set back
    TimeSpan next;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
    {
        TimeSpan wait;
        lock (gate)
        {
            var now = clock.GetElapsedTime(began);
            var at = next > now ? next : now;
            next = at + Between;
            wait = at - now;
        }
        if (wait > TimeSpan.Zero) await Task.Delay(wait, clock, stop);
        health.Asked(clock.GetUtcNow());
        return await base.SendAsync(request, stop);
    }
}
