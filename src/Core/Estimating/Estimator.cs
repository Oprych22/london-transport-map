using Transport.Core.Network;
using Transport.Core.Tracking;

namespace Transport.Core.Estimating;

public enum Method { Gps, LocationText, Predicted }

/// <summary>Where a vehicle is, in metres along its route. LikelyErrorM is null until it has been measured. OffRoute: it has left its
/// route and was measured here; the distance is then only where it would have been.</summary>
public record Placement(double DistanceM, Method Method, DateTimeOffset AsOf, double? LikelyErrorM, LatLon? OffRoute = null);

/// <summary>Where a vehicle will be at any time, as far as its predictions go. Between two points it speeds up, runs and brakes; one that was
/// measured on its way is moving already. ByRoad: where it would be at the usual speed of the road; it is then taken to be half way between the two.</summary>
public sealed class Plan(IReadOnlyList<(DateTimeOffset At, double DistanceM)> points, Method method, DateTimeOffset asOf, double farthestM = double.PositiveInfinity, LatLon? offRoute = null, Func<DateTimeOffset, double>? byRoad = null)
{
    /// <summary>
    /// Whoever waits at a stop loses more by a bus shown late than by one shown early. With 3 s no more are late than by the times alone, and fewer
    /// early; with 6 s more are early (README.md).
    /// </summary>
    static readonly TimeSpan Lead = TimeSpan.FromSeconds(3);

    public Method Method => method;
    /// <summary>When it sets off from the first place known.</summary>
    public DateTimeOffset Begins => points[0].At;

    public Placement Place(DateTimeOffset time) => new(At(time), method, asOf, null, offRoute);

    /// <summary>Never goes down as time goes up.</summary>
    public double At(DateTimeOffset time) => Math.Min(farthestM, byRoad is null ? ByPoints(time) : (ByPoints(time + Lead) + byRoad(time + Lead)) / 2);

    double ByPoints(DateTimeOffset time)
    {
        if (time <= points[0].At) return points[0].DistanceM;
        for (var i = 1; i < points.Count; i++)
        {
            if (time >= points[i].At) continue;
            var (from, to) = (points[i - 1], points[i]);
            var share = (time - from.At) / (to.At - from.At);
            return from.DistanceM + (to.DistanceM - from.DistanceM) * (method == Method.Gps && i == 1 ? share : share * share * (3 - 2 * share));
        }
        return points[^1].DistanceM;
    }
}

/// <summary>Places a vehicle where it was measured, else by its location text where that names stops of its route, and otherwise by its predicted times.</summary>
public sealed class Estimator(RunTimes runTimes, Func<string, string>? nameOf = null, RoadSpeeds? roads = null)
{
    /// <summary>
    /// A train said to be in one place in this many answers before the newest is taken to be standing, and is held there. On 26 December 2026 a Tube
    /// train said to be at a stop twice running had left by the next answer four times in five; after four times, one in four.
    /// </summary>
    const int StandingAfter = 3;

    readonly Func<string, string> nameOf = nameOf ?? (id => id);
    readonly Dictionary<string, string> plainNames = [];

    public Placement? Place(TrackedVehicle vehicle, DateTimeOffset now) => PlanOf(vehicle)?.Place(now);

    /// <summary>Null for a vehicle whose route is not known.</summary>
    public Plan? PlanOf(TrackedVehicle vehicle)
    {
        if (vehicle.Route is not { } route) return null;
        if (vehicle.Gps is { } gps) return Measured(gps, vehicle, route);
        if (vehicle.Ahead.Count == 0) return null;
        var points = ByTimes(vehicle, route);
        if (Said(vehicle, route) is not { } said) return new(points, Method.Predicted, vehicle.AsOf);

        // The text is true at the moment it was given. If the times agree, they stand; if not, start from the text and go on to the next stop from there.
        // A standing train is held there: without the limit it would run ahead and leap back at every answer.
        var farthest = vehicle.SaidBefore >= StandingAfter ? said.To : double.PositiveInfinity;
        var byTimes = new Plan(points, Method.LocationText, vehicle.AsOf).At(vehicle.AsOf);
        if (byTimes >= said.From - 1 && byTimes <= said.To + 1) return new(points, Method.LocationText, vehicle.AsOf, farthest);
        return new(From(vehicle.AsOf, Math.Clamp(byTimes, said.From, said.To), vehicle, route), Method.LocationText, vehicle.AsOf, farthest);
    }

    /// <summary>From where it was measured it goes on to be at its next stops when it is expected there.</summary>
    Plan Measured(GpsPlace gps, TrackedVehicle vehicle, Route route)
    {
        if (gps.OffRoute is not null) return new(vehicle.Ahead.Count > 0 ? ByTimes(vehicle, route) : [(gps.At, gps.DistanceM)], Method.Gps, gps.At, offRoute: gps.OffRoute);
        if (vehicle.Ahead.Count == 0) return new(gps.Moving ? AsUsual(gps, route) : [(gps.At, gps.DistanceM)], Method.Gps, gps.At);
        // The times alone are as often far behind as far ahead, and so is the road alone; half way between is nearer than either (README.md).
        // One that waits to begin its trip stands until it is due to leave.
        var (end, leaves) = (route.Stops[vehicle.Calls[^1]].DistanceM, WaitsToBegin(vehicle) ? Later(vehicle.Ahead[0].Expected, gps.At) : gps.At);
        var points = From(leaves, gps.DistanceM, vehicle, route);
        if (leaves > gps.At) points.Insert(0, (gps.At, gps.DistanceM));
        return new(points, Method.Gps, gps.At, byRoad: roads is null || end <= gps.DistanceM ? null
            : time => time <= leaves ? gps.DistanceM : Math.Min(end, roads.After(route, gps.DistanceM, time - leaves)));
    }

    /// <summary>
    /// Measured standing at the first stop of its route, or on a stand near it, while that stop is still listed: the time there is when it leaves.
    /// Countdown does not say so itself. 26 December 2026: such buses were drawn over 50 m down the road 7 times in 10.
    /// </summary>
    public static bool WaitsToBegin(TrackedVehicle vehicle) =>
        vehicle is { Route: { } route, Gps: { OffRoute: null, Moving: false } gps, Calls: [0, ..] } && gps.DistanceM - route.Stops[0].DistanceM < AtTheStartM;

    const double AtTheStartM = 150;

    /// <summary>With no times of its own, as fast as the line usually goes, for as long as a position is used.</summary>
    List<(DateTimeOffset At, double DistanceM)> AsUsual(GpsPlace gps, Route route)
    {
        var points = new List<(DateTimeOffset At, double DistanceM)> { (gps.At, gps.DistanceM) };
        if (roads is not null)
        {
            for (var after = AsUsualStep; after <= AtThePlatform; after += AsUsualStep) points.Add((gps.At + after, roads.After(route, gps.DistanceM, after)));
            return points;
        }
        for (var place = 1; place < route.Stops.Count && points[^1].At < gps.At + AtThePlatform; place++)
        {
            var (behind, stop) = (route.Stops[place - 1], route.Stops[place]);
            if (stop.DistanceM <= points[^1].DistanceM + 1) continue;
            var whole = runTimes.Between(route.LineId, behind.StopId, stop.StopId, RunTimes.HourOf(gps.At)) ?? RunTimes.Guess(route.Mode, stop.DistanceM - behind.DistanceM);
            points.Add((points[^1].At + whole * Math.Min(1, (stop.DistanceM - points[^1].DistanceM) / (stop.DistanceM - behind.DistanceM)), stop.DistanceM));
        }
        return points;
    }

    /// <summary>
    /// The Overground and Elizabeth line list trains up to two hours before they run. Until shortly before one sets off nobody knows where it is, and
    /// drawn it would stand for an hour at a station. For vehicles that are not on the map yet: one that is there and is held up stays.
    /// </summary>
    public static bool NotOutYet(TrackedVehicle vehicle, Plan plan, DateTimeOffset now) => vehicle.Route?.Mode is Mode.Overground or Mode.Elizabeth && plan.Begins > now + AtThePlatform;

    static readonly TimeSpan AtThePlatform = TimeSpan.FromMinutes(3), AsUsualStep = TimeSpan.FromSeconds(10);

    static DateTimeOffset Later(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    /// <summary>Stops can be given the same time. No vehicle goes four times as fast as usual.</summary>
    static DateTimeOffset Soonest(Route route, (DateTimeOffset At, double DistanceM) from, double toM) => from.At + RunTimes.Guess(route.Mode, toM - from.DistanceM) / 4;

    List<(DateTimeOffset At, double DistanceM)> ByTimes(TrackedVehicle vehicle, Route route)
    {
        var points = new List<(DateTimeOffset At, double DistanceM)>();
        var (first, place) = (vehicle.Ahead[0], vehicle.Calls[0]);
        if (place > 0 && !first.Starts) points.Add((first.Expected - RunTo(vehicle, route, place, first.Expected, null), route.Stops[place - 1].DistanceM));
        for (var i = 0; i < vehicle.Ahead.Count; i++)
        {
            var (expected, stop) = (vehicle.Ahead[i].Expected, route.Stops[vehicle.Calls[i]].DistanceM);
            if (i > 0) expected = Later(expected, Soonest(route, points[^1], stop));
            points.Add((expected, stop));
            if (vehicle.Ahead[i].ExpectedDeparture is { } leaves && leaves > expected) points.Add((leaves, stop));
        }
        return points;
    }

    List<(DateTimeOffset At, double DistanceM)> From(DateTimeOffset at, double start, TrackedVehicle vehicle, Route route)
    {
        var points = new List<(DateTimeOffset At, double DistanceM)> { (at, start) };
        for (var i = 0; i < vehicle.Ahead.Count; i++)
        {
            var (place, last) = (vehicle.Calls[i], points[^1]);
            var stop = route.Stops[place].DistanceM;
            if (stop <= last.DistanceM + 1) continue;
            if (points.Count == 1 && place > 0 && Math.Abs(route.Stops[place - 1].DistanceM - start) <= 1)
            {
                // Standing at a stop: it leaves in time for the next one.
                var leaves = vehicle.Ahead[i].Expected - RunTo(vehicle, route, place, vehicle.Ahead[i].Expected, i > 0 && vehicle.Calls[i - 1] == place - 1 ? vehicle.Ahead[i - 1].Expected : null);
                if (leaves > last.At) points.Add(last = (leaves, start));
            }
            points.Add((Later(vehicle.Ahead[i].Expected, Soonest(route, last, stop)), stop));
        }
        return points;
    }

    /// <summary>The run from the stop before: by this vehicle's own times, else as the line usually does it, else by the distance.</summary>
    TimeSpan RunTo(TrackedVehicle vehicle, Route route, int place, DateTimeOffset expected, DateTimeOffset? leftBehind)
    {
        var (behind, stop) = (route.Stops[place - 1], route.Stops[place]);
        if ((leftBehind ?? (vehicle.LastSaid.TryGetValue(behind.StopId, out var said) ? said : null)) is { } left && left < expected) return expected - left;
        return runTimes.Between(route.LineId, behind.StopId, stop.StopId, RunTimes.HourOf(expected)) ?? RunTimes.Guess(route.Mode, stop.DistanceM - behind.DistanceM);
    }

    /// <summary>The part of the route the text allows; null when there is no text, it does not fit the route, or the train cannot be there yet.</summary>
    (double From, double To)? Said(TrackedVehicle vehicle, Route route)
    {
        if (vehicle.Text is not { } text) return null;
        double D(int place) => route.Stops[place].DistanceM;
        var (next, until) = (vehicle.Calls[0], vehicle.Ahead[0].Expected - vehicle.AsOf);
        if (TextPlace.Of(text, route, next, NameOf) is not { } named || TextPlace.Beyond(named, next, until)) return null;
        return named.Approaching ? ((D(named.From) + D(named.To)) / 2, D(named.To)) : (D(named.From), D(named.To));
    }

    string NameOf(string stopId) => plainNames.TryGetValue(stopId, out var name) ? name : plainNames[stopId] = PlaceName.Plain(nameOf(stopId));
}
