using Transport.Core.Estimating;
using Transport.Core.Feeds;
using Transport.Core.Network;
using Transport.Core.Tracking;

namespace Transport.Core.Trips;

/// <summary>One vehicle, one place to get on, and the best place to get off after it. About: no feed gives that arrival, or it may be another train's. AsOf is the older of the two rows used.</summary>
public record DirectTrip(string VehicleKey, Prediction Board, string AlightStopId, DateTimeOffset ArrivesAt, int WalkMin, bool About, DateTimeOffset AsOf);

/// <summary>Finds vehicles that take someone from one of some stops to one of others without a change. Safe for use from several threads.</summary>
public sealed class TripFinder(IReadOnlyList<Route> routes, RunTimes runTimes, Func<string, string> nameOf)
{
    readonly RouteFinder finder = new(routes, nameOf);

    /// <summary>Order is the place in the trip: on a loop a stop comes twice.</summary>
    readonly record struct Alight(int Order, string StopId, DateTimeOffset At, int WalkMin, bool Beyond, DateTimeOffset AsOf);

    /// <summary>
    /// toWalkMin: where to get off, and the walk from there. listed gives the row as the feed has it now, or null when it has gone: the tracker keeps
    /// what an answer left out, and moves times a little, which is right for the map and not for catching a bus. In doubt a trip is left out.
    /// </summary>
    public IReadOnlyList<DirectTrip> Find(IEnumerable<TrackedVehicle> vehicles, IReadOnlySet<string> from, IReadOnlyDictionary<string, int> toWalkMin, DateTimeOffset now, Func<Prediction, Prediction?>? listed = null)
    {
        listed ??= r => r;
        var found = new List<DirectTrip>();
        foreach (var vehicle in vehicles)
        {
            if (vehicle.Mixed || (vehicle.Route is null && vehicle.Ahead[0].Mode == Mode.Tube)) continue; // may be two trains with one number
            Add(vehicle.Key, vehicle.Ahead, vehicle.Route, vehicle.Calls, vehicle.Link == LinkQuality.Ambiguous);
            foreach (var next in vehicle.NextTrips ?? [])
            {
                if (!next.Any(r => from.Contains(r.StopId))) continue;
                var fit = finder.Find(next[0].LineId, next, null);
                Add(vehicle.Key, fit?.Ahead ?? next, fit?.Route, fit?.Calls ?? [], false);
            }
        }
        return found;

        void Add(string key, IReadOnlyList<Prediction> ahead, Route? route, IReadOnlyList<int> calls, bool unsure)
        {
            List<Alight>? alights = null;
            for (var i = 0; i < ahead.Count; i++)
            {
                if (!from.Contains(ahead[i].StopId) || listed(ahead[i]) is not { } board || (board.ExpectedDeparture ?? board.Expected) < now) continue;
                alights ??= Alights(ahead, route, calls, toWalkMin, listed);
                if (alights.Where(a => a.Order > i).OrderBy(a => a.At.AddMinutes(a.WalkMin)).ThenBy(a => a.WalkMin).Cast<Alight?>().FirstOrDefault() is { } off)
                    found.Add(new(key, board, off.StopId, off.At, off.WalkMin, unsure || off.Beyond, board.AsOf < off.AsOf ? board.AsOf : off.AsOf));
            }
        }
    }

    /// <summary>A stop left out between two predicted ones may be closed or on a diversion, so it is not among them.</summary>
    List<Alight> Alights(IReadOnlyList<Prediction> ahead, Route? route, IReadOnlyList<int> calls, IReadOnlyDictionary<string, int> toWalkMin, Func<Prediction, Prediction?> listed)
    {
        var alights = new List<Alight>();
        for (var i = 0; i < ahead.Count; i++)
            if (toWalkMin.TryGetValue(ahead[i].StopId, out var walk) && listed(ahead[i]) is not null) alights.Add(new(i, ahead[i].StopId, ahead[i].Expected, walk, false, ahead[i].AsOf));
        if (route is null || EndOf(route, ahead[^1], calls[^1]) is not { } end) return alights;
        for (var place = calls[^1] + 1; place <= end; place++)
            if (toWalkMin.TryGetValue(route.Stops[place].StopId, out var walk))
                alights.Add(new(ahead.Count + place, route.Stops[place].StopId, ahead[^1].Expected + runTimes.Along(route, calls[^1], place, ahead[^1].Expected), walk, true, ahead[^1].AsOf));
        return alights;
    }

    /// <summary>Whether it can be offered beyond its last prediction.</summary>
    public bool EndIsKnown(TrackedVehicle vehicle) => vehicle.Route is { } route && EndOf(route, vehicle.Ahead[^1], vehicle.Calls[^1]) is not null;

    /// <summary>Which stop of the route the vehicle ends at; null when what the feed says is no stop from here on.</summary>
    int? EndOf(Route route, Prediction last, int lastCall)
    {
        var ahead = Enumerable.Range(lastCall, route.Stops.Count - lastCall);
        if (last.DestinationId is { } id) return First(place => route.Stops[place].StopId == id);
        var name = PlaceName.Plain(last.DestinationName);
        if (name.Length == 0) return null;
        // "Putney" is on the way to Putney Bridge. Of two that could be meant it is the first.
        string NameOf(int place) => PlaceName.Plain(nameOf(route.Stops[place].StopId));
        return First(place => NameOf(place) == name) ?? First(place => NameOf(place).StartsWith(name, StringComparison.Ordinal));

        int? First(Func<int, bool> fits) => ahead.Where(fits).Cast<int?>().FirstOrDefault();
    }

    /// <summary>The ids of the lines whose routes go from one of these stops to one of those, whatever runs now.</summary>
    public IReadOnlySet<string> LinesBetween(IReadOnlySet<string> from, IReadOnlySet<string> to)
    {
        var lines = new HashSet<string>();
        foreach (var route in routes)
        {
            if (lines.Contains(route.LineId)) continue;
            var on = false;
            foreach (var stop in route.Stops)
            {
                if (on && to.Contains(stop.StopId)) { lines.Add(route.LineId); break; }
                on |= from.Contains(stop.StopId);
            }
        }
        return lines;
    }
}
