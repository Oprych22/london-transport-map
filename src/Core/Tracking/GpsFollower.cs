using Transport.Core.Estimating;
using Transport.Core.Feeds;
using Transport.Core.Network;

namespace Transport.Core.Tracking;

/// <summary>
/// Where a vehicle was measured, and when. OffRoute: it has left its route, and this is where it was; DistanceM then says nothing. Moving: it had gone
/// on since the position before.
/// </summary>
public record GpsPlace(DateTimeOffset At, double DistanceM, LatLon? OffRoute, bool Moving);

/// <summary>Gives the vehicles their measured places, by number plate, and adds those that only the positions have. Not safe for use from two threads at once.</summary>
public sealed class GpsFollower(IReadOnlyList<Route> routes, Estimator estimator, RoadSpeeds roads)
{
    /// <summary>TooOld: under the two minutes after which a browser dims a vehicle, with room for the 15 s until the next step.</summary>
    static readonly TimeSpan TooOld = TimeSpan.FromSeconds(100), ClocksDiffer = TimeSpan.FromSeconds(30), Forgotten = TimeSpan.FromMinutes(10);
    /// <summary>GoesBackM: less than this is how exact a position is, more is another part of the route.</summary>
    const double OffRouteM = 100, GoesBackM = 100, MovedM = 30, AtAnEndM = 150;
    /// <summary>On two roads beside each other, a metre away from one counts as much as this many metres along it.</summary>
    const double AsideWorth = 10;

    sealed class Known
    {
        public required Route Route;
        public required int Trip;
        /// <summary>The newest position looked at, and how many running were off the route.</summary>
        public DateTimeOffset Looked;
        public int Off;
        public GpsPlace? Good, OffRoute;
        /// <summary>The first position of those since which it has not moved.</summary>
        public GpsPlace? Stood;
    }

    readonly ILookup<(string Line, string Direction), Route> lines = routes.Where(r => r.Mode == Mode.Bus).ToLookup(r => (r.LineId.ToUpperInvariant(), r.Direction));
    readonly Dictionary<string, Known> buses = [];

    /// <summary>
    /// Vehicles that only the positions have come with nothing Ahead. They are left out where they are not on a route of their line: they may be on their
    /// way to the garage.
    /// </summary>
    public IReadOnlyList<TrackedVehicle> Follow(IReadOnlyList<TrackedVehicle> vehicles, IReadOnlyList<GpsFix> fixes, DateTimeOffset now)
    {
        var fresh = new Dictionary<string, GpsFix>();
        foreach (var fix in fixes)
            if (fix.Plate is { } plate && now - fix.RecordedAt < TooOld && fix.RecordedAt - now < ClocksDiffer && (!fresh.TryGetValue(plate, out var other) || other.RecordedAt < fix.RecordedAt)) fresh[plate] = fix;

        var all = new List<TrackedVehicle>(vehicles.Count);
        var placed = new HashSet<string>();
        foreach (var vehicle in vehicles)
        {
            if (vehicle.Route is not { Mode: Mode.Bus } route) { if (!fresh.ContainsKey(vehicle.Key)) all.Add(vehicle); continue; }
            placed.Add(vehicle.Key);
            all.Add(vehicle with { Gps = fresh.TryGetValue(vehicle.Key, out var fix) ? Place(vehicle, route, fix, now) : null });
        }
        foreach (var (plate, fix) in fresh)
            if (!placed.Contains(plate) && Alone(plate, fix) is { } vehicle) all.Add(vehicle);
        all.AddRange(vehicles.Where(v => v.Route is null && fresh.ContainsKey(v.Key) && !all.Any(a => a.Key == v.Key)));

        foreach (var key in buses.Where(b => now - b.Value.Looked > Forgotten).Select(b => b.Key).ToList()) buses.Remove(key);
        return all;
    }

    GpsPlace? Place(TrackedVehicle vehicle, Route route, GpsFix fix, DateTimeOffset now)
    {
        // At the end of a route one feed can be a trip ahead of the other: then this position is not on the way the vehicle is drawn on.
        if (!IsOn(route, fix)) return null;
        if (!buses.TryGetValue(vehicle.Key, out var known) || known.Route.Id != route.Id || known.Trip != vehicle.Trip) buses[vehicle.Key] = known = new() { Route = route, Trip = vehicle.Trip };
        if (fix.RecordedAt > known.Looked) Look(known, fix, estimator.PlanOf(vehicle)?.At(fix.RecordedAt));
        var place = known.OffRoute ?? known.Good;
        return place is not null && now - place.At < TooOld ? place : null;
    }

    void Look(Known known, GpsFix fix, double? expected)
    {
        known.Looked = fix.RecordedAt;
        var spot = new LatLon(fix.Lat, fix.Lon);
        if (Nearest(known.Route, spot, known.Good?.DistanceM, expected) is not { } metres)
        {
            if (++known.Off >= 2) known.OffRoute = new(fix.RecordedAt, known.Good?.DistanceM ?? 0, spot, Moving: true);
            return;
        }
        if (known.Stood is { } stood && Math.Abs(metres - stood.DistanceM) > MovedM) known.Stood = null;
        var standsLong = known.Stood is { } since && fix.RecordedAt - since.At > LongestStop;
        if (known.Good is { } left && known.OffRoute is null && !standsLong && !WaitsAtAnEnd(known.Route, left.DistanceM, metres)) roads.Learn(known.Route, left.At, left.DistanceM, fix.RecordedAt, metres);
        known.Good = new(fix.RecordedAt, metres, null, known.Good is { } before && Math.Abs(metres - before.DistanceM) > MovedM);
        known.Stood ??= known.Good;
        (known.Off, known.OffRoute) = (0, null);
    }

    /// <summary>
    /// A stop, a light or a queue is the road, and all who use it have it. A bus that stands longer than those take is changing its driver or is held to
    /// even out the service: the others pass it, so the rest of its stand teaches nothing.
    /// </summary>
    static readonly TimeSpan LongestStop = TimeSpan.FromSeconds(90);

    /// <summary>Between two trips it stands for minutes. That says nothing of the road, which others only pass along.</summary>
    static bool WaitsAtAnEnd(Route route, double left, double came) => Math.Abs(came - left) <= MovedM && (left < AtAnEndM || left > route.LengthM - AtAnEndM);

    TrackedVehicle? Alone(string plate, GpsFix fix)
    {
        var known = buses.GetValueOrDefault(plate);
        if (known is null || fix.RecordedAt > known.Looked || !IsOn(known.Route, fix))
        {
            var spot = new LatLon(fix.Lat, fix.Lon);
            if (fix.Direction is null) return null;
            if (known is null || !IsOn(known.Route, fix) || Nearest(known.Route, spot, null, null) is null)
            {
                var route = lines[(fix.PublishedLine.ToUpperInvariant(), fix.Direction)].Select(r => (Route: r, Away: Passes(r, spot).Select(p => p.Away).DefaultIfEmpty(double.PositiveInfinity).Min()))
                    .Where(r => r.Away <= OffRouteM).OrderBy(r => r.Away).Select(r => r.Route).FirstOrDefault();
                if (route is null) return null;
                buses[plate] = known = new() { Route = route, Trip = known is null ? 0 : known.Trip + 1 };
            }
            Look(known, fix, known.Good?.DistanceM);
        }
        return known is { Good: { } good, OffRoute: null } && good.At == fix.RecordedAt
            ? new(plate, known.Trip, known.Route, [], [], new Dictionary<string, DateTimeOffset>(), LinkQuality.ById, good.At, Gps: good) : null;
    }

    static bool IsOn(Route route, GpsFix fix) => string.Equals(route.LineId, fix.PublishedLine, StringComparison.OrdinalIgnoreCase) && route.Direction == fix.Direction;

    /// <summary>How far along the route it is; null when it is not on it. Where the route passes twice: ahead of the last place, then nearest to where it is expected.</summary>
    static double? Nearest(Route route, LatLon spot, double? before, double? expected)
    {
        var passes = Passes(route, spot);
        if (before is { } last && passes.Where(p => p.Along >= last - GoesBackM).ToList() is { Count: > 0 } ahead) passes = ahead;
        return passes.Count == 0 ? null : passes.MinBy(p => p.Away * AsideWorth + Math.Abs(p.Along - (expected ?? before ?? 0))).Along;
    }

    /// <summary>The nearest point of each stretch of the route that is near enough.</summary>
    static List<(double Along, double Away)> Passes(Route route, LatLon spot)
    {
        var passes = new List<(double Along, double Away)>();
        var (along, near) = (0.0, false);
        for (var i = 1; i < route.Shape.Count; i++)
        {
            var (from, to) = (route.Shape[i - 1], route.Shape[i]);
            var (share, length) = (Geo.NearestShare(from, to, spot), Geo.Metres(from, to));
            var away = Geo.Metres(Geo.Between(from, to, share), spot);
            if (away > OffRouteM) near = false;
            else if (!near) { passes.Add((along + length * share, away)); near = true; }
            else if (away < passes[^1].Away) passes[^1] = (along + length * share, away);
            along += length;
        }
        return passes;
    }
}
