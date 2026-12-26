using Transport.App.Network;
using Transport.Core;
using Transport.Core.Estimating;
using Transport.Core.Feeds;
using Transport.Core.Tracking;
using Transport.Core.Trips;
using Path = Transport.Core.Estimating.Path;

namespace Transport.App.Polling;

public readonly record struct Shown(Path Path, TrackedVehicle Vehicle, Placement Place);

/// <summary>Metres along the route. Waits: the bus was measured standing there before it is due to begin its trip.</summary>
public sealed record CallPlace(string Route, double Metres) { public bool Waits { get; init; } }

/// <summary>
/// The latest rows of every source, and the vehicles made from them. Safe for use from several threads: what it gives out never changes afterwards.
/// </summary>
public sealed class LivePicture
{
    static readonly TimeSpan WithoutNews = TimeSpan.FromSeconds(15), StatusLasts = TimeSpan.FromHours(1), SameCall = TimeSpan.FromSeconds(90), SameRound = TimeSpan.FromMinutes(5);

    readonly NetworkStore network;
    readonly RunTimes runTimes = new();
    readonly RoadSpeeds roads = new();
    VehicleTracker tracker;
    GpsFollower follower;
    readonly Estimator estimator;
    readonly TripFinder trips;
    readonly Lock gate = new(), stepping = new();
    readonly Dictionary<string, IReadOnlyList<Prediction>> latest = [];
    readonly Dictionary<string, DateTimeOffset> statusGiven = [];
    volatile IReadOnlyList<GpsFix> positions = [];
    volatile IReadOnlyDictionary<string, LineStatus> statuses = new Dictionary<string, LineStatus>();
    volatile IReadOnlyDictionary<string, Shown> paths = new Dictionary<string, Shown>();
    volatile IReadOnlyList<TrackedVehicle> vehicles = [], measured = [];
    DateTimeOffset? steppedAt;
    bool news;

    public LivePicture(NetworkStore network)
    {
        this.network = network;
        tracker = NewTracker();
        estimator = new(runTimes, Name, roads);
        follower = NewFollower();
        trips = new(network.Routes, runTimes, Name);
    }

    string Name(string id) => network.Find(id)?.Name ?? id;
    VehicleTracker NewTracker() => new(network.Routes, runTimes, id => network.Find(id)?.Id ?? id, Name);

    GpsFollower NewFollower() => new(network.Routes, estimator, roads);

    /// <summary>By line id.</summary>
    public IReadOnlyDictionary<string, LineStatus> Statuses => statuses;

    /// <summary>Every vehicle that can be drawn, by key, as of the last step.</summary>
    public IReadOnlyDictionary<string, Shown> Paths => paths;

    /// <summary>Every vehicle that is followed, also those that cannot be drawn, as of the last step. Not those that only the positions have: nobody knows when they come.</summary>
    public IReadOnlyList<TrackedVehicle> Vehicles => vehicles;

    /// <summary>The same with the measured positions of the buses, and with those that only the positions have, as of the last step.</summary>
    public IReadOnlyList<TrackedVehicle> Measured => measured;

    /// <summary>How often the following of vehicles had to start afresh. Keys from before may then be another vehicle.</summary>
    public int Resets { get; private set; }

    /// <summary>Vehicles left out of the last step because of a fault of ours.</summary>
    public int Faults { get; private set; }

    /// <summary>Lines with rows that the last step did not draw because their status is not known.</summary>
    public IReadOnlyList<string> WithoutStatus { get; private set; } = [];

    public DateTimeOffset? SteppedAt { get { lock (gate) return steppedAt; } }

    /// <summary>All rows of a source at once: nothing of its answer before is kept. One station of many is not news by itself: they come nearly three a second.</summary>
    public void Replace(string source, IReadOnlyList<Prediction> rows, bool isNews = true)
    {
        lock (gate) (latest[source], news) = (rows, news || isNews);
    }

    /// <summary>The latest measured positions of the buses.</summary>
    public void SetPositions(IReadOnlyList<GpsFix> fixes)
    {
        lock (gate) (positions, news) = (fixes, true);
    }

    /// <summary>A line that is missing from the answer keeps the status it had, for an hour.</summary>
    public void SetStatuses(IReadOnlyDictionary<string, LineStatus> said, DateTimeOffset now)
    {
        lock (gate)
        {
            var all = new Dictionary<string, LineStatus>(statuses);
            foreach (var (line, status) in said)
                if (status.Severities.Count > 0) (all[line], statusGiven[line]) = (status, now);
            (statuses, news) = (all, true);
            ForgetOldStatuses(now);
        }
    }

    void ForgetOldStatuses(DateTimeOffset now)
    {
        if (statusGiven.Values.All(at => now - at < StatusLasts)) return;
        foreach (var line in statusGiven.Where(s => now - s.Value >= StatusLasts).Select(s => s.Key).ToList()) statusGiven.Remove(line);
        statuses = statuses.Where(s => statusGiven.ContainsKey(s.Key)).ToDictionary();
    }

    /// <summary>The rows for these stops, given by stop or platform id. Rows of closed lines are among them.</summary>
    public IReadOnlyList<Prediction> ForStops(IReadOnlySet<string> stopIds) =>
        Rows().Where(r => stopIds.Contains(r.StopId) || (network.Find(r.StopId) is { } stop && stopIds.Contains(stop.Id))).ToList();

    /// <summary>What goes from one of these stops to one of those without a change, as of the last step. Stop ids, not platforms.</summary>
    public IReadOnlyList<DirectTrip> Trips(IReadOnlySet<string> from, IReadOnlyDictionary<string, int> toWalkMin, DateTimeOffset now)
    {
        var said = statuses; // may be newer than the last step
        var rows = Rows().Select(r => r with { StopId = network.Find(r.StopId)?.Id ?? r.StopId }).Where(r => from.Contains(r.StopId) || toWalkMin.ContainsKey(r.StopId))
            .ToLookup(r => (r.LineId, r.VehicleId, r.StopId));
        return trips.Find(vehicles.Where(v => v.Ahead[0] is var next && (next.Mode == Mode.Bus || (said.TryGetValue(next.LineId, out var status) && !LineClosure.IsClosed(status)))), from, toWalkMin, now, known => Listed.Now(known, rows[(known.LineId, known.VehicleId, known.StopId)], SameCall));
    }

    /// <summary>
    /// Where on its route a vehicle on the map makes this call. Null when it is not of the trip it is on: the way back, the next round, or a stop it has left.
    /// </summary>
    public CallPlace? CallOf(string? vehicleKey, Prediction row)
    {
        if (vehicleKey is null || !paths.TryGetValue(vehicleKey, out var shown) || shown.Vehicle is not { Route: { } route } vehicle) return null;
        var same = vehicle.Ahead.Zip(vehicle.Calls).Where(c => c.First.StopId == row.StopId && c.First.LineId == row.LineId && c.First.Direction == row.Direction && c.First.TripId == row.TripId
            && (c.First.Expected - row.Expected).Duration() < SameRound).ToList();
        if (same.Count == 0) return null;
        var (call, place) = same.MinBy(c => (c.First.Expected - row.Expected).Duration());
        return new(route.Id, route.Stops[place].DistanceM) { Waits = place == 0 && call.Expected > SteppedAt && Estimator.WaitsToBegin(vehicle) };
    }

    /// <summary>How fast buses go on the next minute's road from here, in m/s.</summary>
    public double RoadSpeed(Route route, double metres) => (roads.After(route, metres, TimeSpan.FromMinutes(1)) - metres) / 60;

    /// <summary>The lines whose routes go there, whatever runs now.</summary>
    public IReadOnlySet<string> LinesBetween(IReadOnlySet<string> from, IReadOnlySet<string> to) => trips.LinesBetween(from, to);

    /// <summary>Steps when something new has come, and else every 15 s, as a path covers only a minute.</summary>
    public bool StepIfDue(DateTimeOffset now)
    {
        lock (gate) if (!news && steppedAt is { } last && now - last < WithoutNews) return false;
        Step(now);
        return true;
    }

    /// <summary>Follows, places and moves every vehicle.</summary>
    public void Step(DateTimeOffset now)
    {
        lock (stepping)
        {
            lock (gate)
            {
                news = false;
                ForgetOldStatuses(now);
            }
            var said = statuses;
            // A closed line still sends trains, so without a status nobody knows whether they are real. Bus status says nothing useful, and is not asked for.
            var rows = Rows().ToLookup(r => r.Mode == Mode.Bus || said.ContainsKey(r.LineId));
            var before = paths;
            var after = new Dictionary<string, Shown>();
            // What it remembers may be what it fails on, and then it would fail for ever: the next step starts afresh.
            try
            {
                vehicles = tracker.Update(rows[true].ToList(), said, now);
                measured = follower.Follow(vehicles, positions, now);
            }
            catch { (tracker, follower, vehicles, measured) = (NewTracker(), NewFollower(), [], []); Resets++; throw; }
            var faults = 0;
            foreach (var vehicle in measured)
                try
                {
                    if (vehicle.Ahead is [var next, ..] && next.Mode != Mode.Bus && !said.ContainsKey(next.LineId)) continue; // followed until its status ran out
                    if (estimator.PlanOf(vehicle) is not { } plan) continue;
                    var shown = before.TryGetValue(vehicle.Key, out var was) && was.Vehicle.Route!.Id == vehicle.Route!.Id ? was.Path : null;
                    if (!before.ContainsKey(vehicle.Key) && Estimator.NotOutYet(vehicle, plan, now)) continue;
                    if (Motion.Next(shown, vehicle.Key, vehicle.Trip, plan.Place(now), plan.At, now, vehicle.Route!.Mode) is { } path) after.Add(vehicle.Key, new(path, vehicle, plan.Place(now)));
                }
                catch (Exception) { faults++; } // one vehicle is lost and not the map; /health counts them
            paths = after;
            (Faults, WithoutStatus) = (faults, rows[false].Select(r => r.LineId).Distinct().Order(StringComparer.Ordinal).ToList());
            lock (gate) steppedAt = now;
        }
    }

    List<Prediction> Rows()
    {
        lock (gate) return latest.Values.SelectMany(r => r).ToList();
    }
}
