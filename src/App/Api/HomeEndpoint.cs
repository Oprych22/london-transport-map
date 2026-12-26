using System.Text.Json;
using Transport.App.Map;
using Transport.App.Network;

namespace Transport.App.Api;

/// <summary>
/// Home and the places the Home board shows, from a file on the server. There is no login, so whoever reaches the map can read them: on the public side
/// there is nothing here, as if there were no file.
/// </summary>
public static class HomeEndpoint
{
    const int MostPlaces = 6;
    sealed record Spot(double? Lat, double? Lon);
    sealed record Wanted(string? Label, string? Group);
    sealed record Settings(Spot? Home, List<Wanted?>? Places);

    /// <summary>The file is read each time, so that a change needs no restart. No file, no strip on the board: 404.</summary>
    public static void MapHome(this WebApplication app, NetworkStore network, IMovingMap map, TimeProvider clock, string? file, PublicSide? open = null)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Transport.App.Home");
        string? said = null;

        app.MapGet("/api/home", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (file is null || open?.Has(context) == true || !File.Exists(file)) return Results.NotFound();
            Settings settings;
            string? wrong;
            try
            {
                settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(file), MapServer.Json) ?? new(null, null);
                wrong = Wrong(settings);
            }
            catch (JsonException e) { (settings, wrong) = (new(null, null), $"it is not good JSON (line {e.LineNumber + 1})"); } // its message can quote the file
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { (settings, wrong) = (new(null, null), "it cannot be read"); }

            // Asked four times a minute: the same fault is written down once.
            if (Interlocked.Exchange(ref said, wrong) != wrong && wrong is not null) logger.LogError("The places for the Home board are not shown. In {File}: {Wrong}", file, wrong);
            if (wrong is not null) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

            var now = clock.GetUtcNow();
            return Results.Json(new { ServerNow = now.ToUnixTimeMilliseconds(), settings.Home, Places = settings.Places!.Select(p => Shown(p!)), map.Sources(now).Sources }, MapServer.Json);
        });

        object Shown(Wanted place)
        {
            var group = network.StopsInGroup(place.Group!);
            var stop = group.Count == 0 ? null : StopText.NamedAfter(group);
            return new { place.Group, Label = place.Label!.Trim(), Name = stop is null ? null : StopText.NameIn(group, stop), stop?.Lat, stop?.Lon };
        }
    }

    static string? Wrong(Settings s) =>
        s.Home is not { Lat: >= 51.2 and <= 51.8, Lon: >= -0.6 and <= 0.4 } ? "home needs a lat and a lon in London"
        : s.Places is not { Count: > 0 and <= MostPlaces } ? $"places needs 1 to {MostPlaces} of them"
        : s.Places.Any(p => string.IsNullOrWhiteSpace(p?.Label) || string.IsNullOrWhiteSpace(p.Group)) ? "each place needs a label and a group"
        : null;
}
