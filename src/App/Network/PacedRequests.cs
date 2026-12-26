namespace Transport.App.Network;

/// <summary>Starts requests no closer together than this.</summary>
public sealed class PacedRequests(TimeSpan between, HttpMessageHandler inner) : DelegatingHandler(inner)
{
    readonly SemaphoreSlim turn = new(1, 1);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
    {
        await turn.WaitAsync(stop);
        try { await Task.Delay(between, stop); }
        finally { turn.Release(); }
        return await base.SendAsync(request, stop);
    }
}
