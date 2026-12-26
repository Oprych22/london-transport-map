using Transport.App.Api;
using Transport.App.Map;
using Transport.App.Network;
using Transport.App.Recording;

namespace Transport.App.Polling;

/// <summary>The map with live vehicles: polls the feeds, and says how that goes at /health.</summary>
public static class LiveServer
{
    /// <summary>Without a key TfL refuses most of the requests, so there must be one. The errors of predicted arrivals are measured only when there is a file to keep them in.</summary>
    public static WebApplication Build(NetworkStore network, string? tflKey, string busSource, HttpMessageHandler feeds, TimeProvider clock, string webFolder, string dataFolder, string address, string? accuracyFile = null, string? homeFile = null, string? bodsKey = null, PublicSide? open = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tflKey);
        var builder = MapServer.Builder(webFolder, address, open);
        var (health, picture) = (new SourceHealth(), new LivePicture(network));
        var map = new LiveMap(network, picture, health);
        builder.Services.AddSingleton(_ => new HttpClient(new Pacer(clock, health, feeds)) { Timeout = Timeout.InfiniteTimeSpan }); // each poll has its own limit
        foreach (var feed in LiveFeeds.All(tflKey, busSource, network, picture, clock, bodsKey))
            builder.Services.AddSingleton<IHostedService>(s => new FeedPoller(feed, s.GetRequiredService<HttpClient>(), health, clock, s.GetRequiredService<ILogger<FeedPoller>>()));
        if (accuracyFile is not null)
        {
            builder.Services.AddSingleton(_ => new EtaStore(accuracyFile));
            builder.Services.AddSingleton(s => new EtaRecorder(network, picture, s.GetRequiredService<EtaStore>(), s.GetRequiredService<ILogger<EtaRecorder>>()));
        }
        builder.Services.AddSingleton<IHostedService>(s =>
        {
            var recorder = s.GetService<EtaRecorder>();
            return new PictureStepper(picture, clock, s.GetRequiredService<ILogger<PictureStepper>>(), now => { map.Take(now); recorder?.Take(now); });
        });

        var app = builder.Build();
        var socket = app.ServeMap(network, map, webFolder, dataFolder, clock, open);
        app.MapBoards(network, picture, health, clock);
        app.MapTrips(network, picture, health, clock);
        app.MapHome(network, map, clock, homeFile, open);
        app.MapLiveHealth(picture, health, clock, map, () => socket.Open, app.Services.GetService<EtaRecorder>(), () => socket.OpenPublic);
        return app;
    }
}
