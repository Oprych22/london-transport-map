using Transport.Core;
using Transport.Core.Network;

namespace Transport.App.Map;

public readonly record struct NextStop(string StopId, double DistanceM, DateTimeOffset At);

/// <summary>Made-up vehicles on the real routes, for building the map before live positions exist (A7 to A10). Where each one is follows from the time alone.</summary>
public sealed class PretendVehicles
{
    const double LayoverSec = 60;
    readonly Dictionary<string, Vehicle> vehicles = [];

    sealed record Schedule(Route Route, double[] Arrive, double[] Leave);
    sealed record Vehicle(string Key, Schedule Schedule, double PhaseSec, bool Gps, bool Quiet, bool Off);

    /// <summary>Rail and boats as often as they look right; buses fill the rest of the total.</summary>
    public PretendVehicles(IReadOnlyList<Route> routes, int total)
    {
        var random = new Random(4);
        foreach (var line in routes.Where(r => r.Mode is not (Mode.Bus or Mode.CableCar)).GroupBy(r => (r.LineId, r.Direction)))
        {
            var spacing = line.First().Mode switch { Mode.Tube => 2500, Mode.Dlr => 2500, Mode.Tram => 3000, _ => 5000 };
            var longest = line.Max(r => r.LengthM);
            Add([.. line], Math.Max(1, (int)(longest / spacing)));
        }
        // Night buses (N9, N29) would look wrong at noon.
        var buses = routes.Where(r => r.Mode == Mode.Bus && !(r.LineId.Length > 1 && r.LineId[0] == 'n' && char.IsDigit(r.LineId[1]))).ToList();
        var (left, metres) = (Math.Max(0, total - vehicles.Count), buses.Sum(r => r.LengthM));
        foreach (var route in buses) Add([route], (int)Math.Round(left * route.LengthM / metres));

        void Add(Route[] variants, int count)
        {
            var schedules = variants.Select(Plan).ToArray();
            for (var i = 0; i < count; i++)
            {
                var schedule = schedules[i % schedules.Length];
                var bus = schedule.Route.Mode == Mode.Bus;
                var key = $"pretend-{vehicles.Count}";
                var gps = bus && random.NextDouble() < 0.75;
                vehicles.Add(key, new(key, schedule, (i + random.NextDouble() * 0.6) / count * (schedule.Arrive[^1] + LayoverSec), gps,
                    Quiet: random.NextDouble() < 0.01, Off: gps && random.NextDouble() < 0.004));
            }
        }
    }

    public IReadOnlyList<MapVehicle> At(DateTimeOffset now) => vehicles.Values.Select(v => At(v, now)).ToList();

    public (Route Route, MapVehicle Now, IReadOnlyList<NextStop> Next)? Ahead(string key, DateTimeOffset now)
    {
        if (!vehicles.TryGetValue(key, out var vehicle)) return null;
        var (_, into) = Trip(vehicle, now);
        var next = vehicle.Schedule.Route.Stops.Select((s, i) => (s, In: vehicle.Schedule.Arrive[i] - into)).Where(s => s.In >= 0)
            .Select(s => new NextStop(s.s.StopId, s.s.DistanceM, now.AddSeconds(s.In))).ToList();
        return (vehicle.Schedule.Route, At(vehicle, now), next);
    }

    static MapVehicle At(Vehicle vehicle, DateTimeOffset now)
    {
        var (trip, into) = Trip(vehicle, now);
        var metres = new double[MapVehicle.Points];
        for (var i = 0; i < metres.Length; i++) metres[i] = Math.Round(Along(vehicle.Schedule, into + i * MapVehicle.StepSec), 1);
        double[]? off = null;
        if (vehicle.Off)
        {
            var place = vehicle.Schedule.Route.At(metres[0]);
            off = [Math.Round(place.Lon + 0.003, 5), Math.Round(place.Lat + 0.0015, 5)];
        }
        var age = vehicle.Quiet ? 200 : 5 + Math.Abs(vehicle.PhaseSec) % 25;
        return new(vehicle.Key, trip, vehicle.Schedule.Route.Id, now.ToUnixTimeMilliseconds(), metres, vehicle.Gps ? "gps" : "est",
            now.AddSeconds(-age).ToUnixTimeMilliseconds(), off);
    }

    static (long Trip, double IntoSec) Trip(Vehicle vehicle, DateTimeOffset now)
    {
        var (time, whole) = (now.ToUnixTimeMilliseconds() / 1000.0 + vehicle.PhaseSec, vehicle.Schedule.Arrive[^1] + LayoverSec);
        var trip = Math.Floor(time / whole);
        return ((long)trip, time - trip * whole);
    }

    static Schedule Plan(Route route)
    {
        var (speed, wait) = route.Mode switch { Mode.Bus => (5.5, 12.0), Mode.Tram => (8.0, 20.0), Mode.RiverBus => (7.0, 60.0), Mode.Elizabeth => (17.0, 30.0), _ => (12.0, 25.0) };
        var (arrive, leave) = (new double[route.Stops.Count], new double[route.Stops.Count]);
        for (var i = 0; i < arrive.Length; i++)
        {
            arrive[i] = i == 0 ? 0 : leave[i - 1] + Math.Max(1, (route.Stops[i].DistanceM - route.Stops[i - 1].DistanceM) / speed);
            leave[i] = arrive[i] + wait;
        }
        return new(route, arrive, leave);
    }

    /// <summary>Speeds up from each stop and slows down to the next.</summary>
    static double Along(Schedule schedule, double sec)
    {
        var next = Array.FindIndex(schedule.Arrive, a => a > sec);
        if (next < 0) return schedule.Route.Stops[^1].DistanceM;
        if (next == 0) return schedule.Route.Stops[0].DistanceM;
        var share = Math.Clamp((sec - schedule.Leave[next - 1]) / (schedule.Arrive[next] - schedule.Leave[next - 1]), 0, 1);
        var (from, to) = (schedule.Route.Stops[next - 1].DistanceM, schedule.Route.Stops[next].DistanceM);
        return from + (to - from) * share * share * (3 - 2 * share);
    }
}
