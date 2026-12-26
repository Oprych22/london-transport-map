using System.Text.Json;

namespace Transport.App.Map;

/// <summary>The part of the map a browser shows. Chosen: the vehicle it follows, which it gets wherever that is.</summary>
public sealed record MapView(double South, double West, double North, double East, double Zoom, string? Chosen)
{
    /// <summary>From {"bbox":[west,south,east,north],"zoom":12,"chosen":"key"}. Null when it makes no sense.</summary>
    public static MapView? Read(JsonElement message)
    {
        if (!message.TryGetProperty("bbox", out var box) || box.ValueKind != JsonValueKind.Array || box.GetArrayLength() != 4) return null;
        if (Number(box[0]) is not { } west || Number(box[1]) is not { } south || Number(box[2]) is not { } east || Number(box[3]) is not { } north) return null;
        if (west >= east || south >= north || !message.TryGetProperty("zoom", out var given) || Number(given) is not { } zoom) return null;
        if (!message.TryGetProperty("chosen", out var chosen)) return new(south, west, north, east, zoom, null);
        return chosen.ValueKind == JsonValueKind.String ? new(south, west, north, east, zoom, chosen.GetString()) : null;

        static double? Number(JsonElement value) => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number) ? number : null;
    }
}

/// <summary>What a browser has to be told. Full: these are all there are.</summary>
public sealed record Changes(bool Full, int StepSec, IReadOnlyList<MapVehicle> Vehicles, IReadOnlyList<string> Gone);

/// <summary>Remembers what one browser has been sent, and gives what it needs next. Not safe for use from two threads at once.</summary>
public sealed class BrowserView
{
    /// <summary>Every 15 s, less a second as timers are not exact. A path lasts 60 s, so a browser that misses one or two still has something to draw.</summary>
    static readonly TimeSpan Again = TimeSpan.FromSeconds(14);
    /// <summary>Border: a train can be 200 m long and is known by its front.</summary>
    const double Around = 0.2, SmallestBorderM = 300, MetresPerDegree = 111_195;
    /// <summary>
    /// A path that differs from the last one sent by more than this, at any time both cover, goes out at once. When a plan changes, the new path still starts
    /// where the old one is; a step later it does not, and the vehicle would leap or stand. Zoomed out, 50 m is about a pixel.
    /// </summary>
    const double DiffersM = 10, DiffersFarOutM = 50;
    const double FinePathsFrom = 11;
    const int CoarseStepSec = MapVehicle.StepSec * (MapVehicle.Points - 1);

    sealed record Sent(MapVehicle Vehicle, bool Coarse);
    readonly Dictionary<string, Sent> sent = [];
    bool started;

    /// <summary>Null when there is nothing to tell.</summary>
    public Changes? Next(MapPicture picture, MapView view, DateTimeOffset now)
    {
        var coarse = view.Zoom < FinePathsFrom;
        var (up, aside) = (Math.Max((view.North - view.South) * Around, SmallestBorderM / MetresPerDegree),
            Math.Max((view.East - view.West) * Around, SmallestBorderM / MetresPerDegree / Math.Cos(Math.Clamp(view.South, -80, 80) * Math.PI / 180)));
        var (south, west, north, east) = (view.South - up, view.West - aside, view.North + up, view.East + aside);
        bool Shows(Placed p) => (p.South <= north && p.North >= south && p.West <= east && p.East >= west) || p.Vehicle.K == view.Chosen;

        var gone = sent.Keys.Where(k => !picture.Vehicles.TryGetValue(k, out var placed) || !Shows(placed)).ToList();
        foreach (var key in gone) sent.Remove(key);

        var vehicles = new List<MapVehicle>();
        foreach (var placed in picture.Vehicles.Values)
        {
            if (!Shows(placed)) continue;
            var vehicle = placed.Vehicle;
            if (sent.TryGetValue(vehicle.K, out var had) && !IsNeeded(had, vehicle, coarse)) continue;
            sent[vehicle.K] = new(vehicle, coarse);
            vehicles.Add(coarse ? vehicle with { M = [vehicle.M[0], vehicle.M[^1]] } : vehicle);
        }

        var full = !started;
        started = true;
        return full || vehicles.Count > 0 || gone.Count > 0 ? new(full, coarse ? CoarseStepSec : MapVehicle.StepSec, vehicles, full ? [] : gone) : null;
    }

    static bool IsNeeded(Sent had, MapVehicle now, bool coarse) =>
        (had.Coarse && !coarse) || had.Vehicle.N != now.N || had.Vehicle.R != now.R || had.Vehicle.How != now.How || had.Vehicle.P != now.P || now.T - had.Vehicle.T >= Again.TotalMilliseconds
        || !(had.Vehicle.Off ?? []).SequenceEqual(now.Off ?? []) || Differs(had.Vehicle, now, coarse ? DiffersFarOutM : DiffersM);

    static bool Differs(MapVehicle had, MapVehicle now, double by)
    {
        const long stepMs = MapVehicle.StepSec * 1000;
        var end = had.T + (had.M.Length - 1) * stepMs;
        for (var i = 0; i < now.M.Length && now.T + i * stepMs <= end; i++)
            if (Math.Abs(At(had, now.T + i * stepMs) - now.M[i]) > by) return true;
        return false;
    }

    static double At(MapVehicle vehicle, long time)
    {
        var step = Math.Clamp((time - vehicle.T) / (MapVehicle.StepSec * 1000.0), 0, vehicle.M.Length - 1);
        var (from, to) = (vehicle.M[(int)step], vehicle.M[(int)Math.Ceiling(step)]);
        return from + (to - from) * (step % 1);
    }
}
