using System.Text.Json;
using Transport.App.Map;
using Transport.App.Polling;
using Transport.App.Recording;

namespace Transport.App.Api;

public static class HealthEndpoint
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    static readonly TimeSpan Frozen = TimeSpan.FromMinutes(1);

    /// <summary>503 only when every source is down, as a restart does not help one.</summary>
    public static void MapLiveHealth(this WebApplication app, LivePicture picture, SourceHealth health, TimeProvider clock, LiveMap map, Func<int>? sockets = null, EtaRecorder? recorder = null, Func<int>? publicSockets = null) => app.MapGet("/health", () =>
    {
        var now = clock.GetUtcNow();
        var sources = health.All(now);
        var moving = now - map.Newest.Get().Value.At < Frozen; // what browsers get, not only what was reckoned
        var state = sources.All(s => s.State == "down") ? "down" : moving && picture.Faults + map.Faults == 0 && sources.All(s => s.State == "ok") ? "ok" : "degraded";
        return Results.Json(new { State = state, Vehicles = picture.Paths.Count, picture.SteppedAt, Faults = picture.Faults + map.Faults, picture.WithoutStatus, Sockets = sockets?.Invoke() ?? 0, PublicSockets = publicSockets?.Invoke() ?? 0, RequestsLastMinute = health.RequestsLastMinute(now), Measured = recorder is null ? null : new { recorder.Arrivals, recorder.Failures }, Sources = sources },
            Json, statusCode: state == "down" ? StatusCodes.Status503ServiceUnavailable : null);
    });
}
