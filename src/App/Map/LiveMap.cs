using System.Globalization;
using Transport.App.Network;
using Transport.App.Polling;
using Transport.Core;
using Transport.Core.Estimating;
using Transport.Core.Tracking;

namespace Transport.App.Map;

/// <summary>The live picture as browsers get it.</summary>
public sealed class LiveMap(NetworkStore network, LivePicture picture, SourceHealth health) : IMovingMap
{
    static readonly TimeSpan Frozen = TimeSpan.FromMinutes(1), JustLeft = TimeSpan.FromSeconds(20);
    static readonly TimeZoneInfo London = TimeZoneInfo.FindSystemTimeZoneById("Europe/London");
    /// <summary>The cable car has no positions, and is left out.</summary>
    static readonly (Mode Mode, string[] Feeds)[] Feeds =
    [
        (Mode.Tube, ["tube"]), (Mode.Dlr, ["dlr"]), (Mode.Overground, ["overground"]), (Mode.Elizabeth, ["elizabeth-line"]), (Mode.Tram, ["tram", "countdown"]),
        (Mode.Bus, ["unified-bus", "countdown"]), (Mode.RiverBus, ["river-bus", "countdown"]),
    ];

    /// <summary>The feeds that can have this mode. Only one of them is asked.</summary>
    public static IReadOnlyList<string> FeedsOf(Mode mode) => Feeds.FirstOrDefault(f => f.Mode == mode).Feeds ?? [];

    readonly Dictionary<string, Mode> lines = network.Routes.DistinctBy(r => r.LineId).ToDictionary(r => r.LineId, r => r.Mode);
    /// <summary>How often each vehicle has jumped, and whether it is off its route: going there and coming back is a jump too, as there is no way to move it along.</summary>
    Dictionary<string, (int Times, bool Off)> jumps = [];

    public bool Pretend => false;
    public Latest<MapPicture> Newest { get; } = new(new(DateTimeOffset.MinValue, new Dictionary<string, Placed>()));

    /// <summary>Vehicles left out of the newest picture because of a fault of ours.</summary>
    public int Faults { get; private set; }

    /// <summary>Makes a new picture for the browsers. To be called after each step of the live picture.</summary>
    public void Take(DateTimeOffset now)
    {
        var (vehicles, faults) = (new Dictionary<string, Placed>(), 0);
        var before = jumps;
        jumps = [];
        foreach (var (key, shown) in picture.Paths)
            try
            {
                if (shown.Vehicle.Route is not { } route) continue;
                var (had, off) = (before.TryGetValue(key, out var last), shown.Place.OffRoute is not null);
                var jumped = last.Times + (shown.Path.Jumped || (had && last.Off != off) ? 1 : 0);
                vehicles.Add(key, Placed.On(route, Vehicle(shown, jumped)));
                jumps.Add(key, (jumped, off));
            }
            catch (Exception) { faults++; } // one vehicle is lost and not the map; /health counts them
        Faults = faults;
        Newest.Set(new(now, vehicles));
    }

    MapVehicle Vehicle(Shown shown, int jumped)
    {
        var (path, vehicle, place) = shown;
        var (to, end) = (Destination(vehicle), EndOf(vehicle));
        var metres = path.Points.Select(p => double.IsFinite(p.DistanceM) ? Math.Round(p.DistanceM, 1) : throw new InvalidOperationException("No distance")).ToArray();
        // A jump counts as a new trip: the browser then moves the vehicle there, faded, from wherever it has it.
        return new(path.Key, path.Trip + jumped, vehicle.Route!.Id, path.From.ToUnixTimeMilliseconds(), metres, How(shown), place.AsOf.ToUnixTimeMilliseconds(), place.OffRoute is { } off ? [off.Lon, off.Lat] : null, to == end ? null : to,
            vehicle.Gps is { OffRoute: null } gps ? Math.Round(gps.DistanceM, 1) : null, vehicle.Gps is { OffRoute: null } from ? Math.Round(picture.RoadSpeed(vehicle.Route, from.DistanceM), 1) : null);
    }

    static string How(Shown shown) => shown.Place.Method == Method.Gps ? "gps" : "est";
    string Name(string stopId) => MapServer.ShortName(network.Find(stopId)?.Name ?? stopId);
    string EndOf(TrackedVehicle vehicle) => Name(vehicle.Route!.Stops[^1].StopId);

    /// <summary>The stop's own name where the feed gives its id, so that "Tottenham Crt Rd" is not taken for another place than the end of the route.</summary>
    string Destination(TrackedVehicle vehicle)
    {
        if (vehicle.Ahead is not [var said, ..]) return EndOf(vehicle);
        if (said.DestinationId is { } id && network.Find(id) is { } stop) return MapServer.ShortName(stop.Name);
        return said.DestinationName.Length > 0 ? MapServer.ShortName(said.DestinationName) : EndOf(vehicle);
    }

    public VehicleDetails? Find(string key, DateTimeOffset now)
    {
        if (!picture.Paths.TryGetValue(key, out var shown) || shown.Vehicle.Route is not { } route) return null;
        var vehicle = shown.Vehicle;
        var next = vehicle.Ahead.Zip(vehicle.Calls).Where(s => s.First.Expected > now - JustLeft).Take(6)
            .Select(s => new NextCall(Name(route.Stops[s.Second].StopId), s.First.Expected.ToUnixTimeMilliseconds())).ToList();
        return new(key, route.LineId, route.Mode.ToString(), Destination(vehicle), How(shown), shown.Place.Method == Method.LocationText,
            shown.Place.AsOf.ToUnixTimeMilliseconds(), shown.Place.OffRoute is not null, now.ToUnixTimeMilliseconds(), next);
    }

    public MapSources Sources(DateTimeOffset now)
    {
        var newest = Newest.Get().Value;
        var counts = newest.Vehicles.Values.CountBy(v => v.Mode).ToDictionary();
        var states = health.All(now).ToDictionary(s => s.Name);
        var unsure = picture.WithoutStatus.Select(l => lines.TryGetValue(l, out var mode) ? mode : (Mode?)null).ToHashSet();
        var still = newest.At != DateTimeOffset.MinValue && now - newest.At > Frozen;

        MapSource Of(Mode mode, string[] feeds)
        {
            var count = counts.GetValueOrDefault(mode);
            if (feeds.Length == 0) return new(mode.ToString(), "absent", 0);
            if (still) return new(mode.ToString(), "down", count, $"no new positions since {Clock(newest.At)}");
            if (feeds.Select(f => states.GetValueOrDefault(f)).FirstOrDefault(s => s is not null) is not { } state || state.State == "down")
                return new(mode.ToString(), "down", count, feeds.Select(f => states.GetValueOrDefault(f)?.LastGood).FirstOrDefault(t => t is not null) is { } good ? $"no data since {Clock(good)}" : "no data");
            return unsure.Contains(mode) ? new(mode.ToString(), "degraded", count, count > 0 ? "some lines not shown" : "line status unknown") : new(mode.ToString(), state.State, count);
        }

        return new([.. Feeds.Select(f => Of(f.Mode, f.Feeds))],
            [.. picture.Statuses.Values.Where(s => lines.ContainsKey(s.LineId) && LineClosure.IsClosed(s)).OrderBy(s => s.LineId, StringComparer.Ordinal).Select(s => new ClosedLine(s.LineId, s.Description))],
            states.GetValueOrDefault("status") is { State: "down", LastGood: { } checkedAt } ? $"Line closures were last checked at {Clock(checkedAt)}." : null);
    }

    static string Clock(DateTimeOffset time) => TimeZoneInfo.ConvertTime(time, London).ToString("HH:mm", CultureInfo.InvariantCulture);
}
