using Path = Transport.Core.Estimating.Path;

namespace Transport.Core.Recording;

/// <summary>
/// What someone at the roadside sees: how much later or earlier than it did pass a spot did the map show it passing?
/// AheadM is the same error at that moment in metres. Both are over 0 when the map was ahead, that is too early.
/// </summary>
public readonly record struct PassError(double EarlySec, double AheadM);

/// <summary>
/// Compares when buses passed spots along their routes with when they were shown to. The spots lie between two reports, as they do for whoever stands there;
/// where a bus reported from, the map is always nearly right. It is taken to have gone evenly from one report to the next.</summary>
public sealed class PassErrors
{
    /// <summary>Longest: a pass shown further off than this counts as not shown.</summary>
    static readonly TimeSpan Longest = TimeSpan.FromMinutes(4), LongestGap = TimeSpan.FromSeconds(75);
    const double SpotsM = 200;

    readonly record struct Seen(DateTimeOffset At, double DistanceM);
    sealed class Bus
    {
        public required string Route;
        public required int Trip;
        public Path? Shown;
        public DateTimeOffset ShownFrom;
        public readonly List<Seen> Drawn = [];
        public readonly Queue<Seen> Waiting = [];
        public Seen? Last;
        public double Farthest;
    }

    readonly Dictionary<string, Bus> buses = [];

    public List<PassError> Errors { get; } = [];
    /// <summary>Buses that passed a spot, and were not shown there within 4 minutes either way.</summary>
    public int NotShown { get; private set; }

    /// <summary>To be called at every step, with the path shown from now on and the newest place measured, if any.</summary>
    public void Observe(string key, string route, Path path, DateTimeOffset now, (DateTimeOffset At, double DistanceM)? measured)
    {
        if (!buses.TryGetValue(key, out var bus) || bus.Route != route || bus.Trip != path.Trip) buses[key] = bus = new() { Route = route, Trip = path.Trip };
        // What was on the screen since the last step is known now.
        if (bus.Shown is { } shown) for (var at = bus.ShownFrom; at < now; at = at.AddSeconds(1)) bus.Drawn.Add(new(at, shown.At(at)));
        (bus.Shown, bus.ShownFrom) = (path, now);

        if (measured is { } fix && (bus.Last is null || fix.At > bus.Last.Value.At))
        {
            var newest = new Seen(fix.At, fix.DistanceM);
            if (bus.Last is { } last && newest.At - last.At <= LongestGap)
                for (var spot = (Math.Floor(Math.Max(last.DistanceM, bus.Farthest) / SpotsM) + 1) * SpotsM; spot <= newest.DistanceM; spot += SpotsM)
                {
                    var passed = last.At + (newest.At - last.At) * ((spot - last.DistanceM) / (newest.DistanceM - last.DistanceM));
                    if (bus.Drawn is [var oldest, ..] && oldest.At <= passed) bus.Waiting.Enqueue(new(passed, spot));
                }
            (bus.Last, bus.Farthest) = (newest, Math.Max(bus.Farthest, newest.DistanceM));
        }
        while (bus.Waiting.TryPeek(out var spot) && now - spot.At >= Longest) Judge(bus, bus.Waiting.Dequeue());
        bus.Drawn.RemoveAll(d => now - d.At > 2 * Longest);
    }

    void Judge(Bus bus, Seen spot)
    {
        double? nearest = null;
        double ahead = 0;
        for (var i = 1; i < bus.Drawn.Count; i++)
        {
            var (from, to) = (bus.Drawn[i - 1], bus.Drawn[i]);
            if (from.At <= spot.At && to.At > spot.At) ahead = from.DistanceM - spot.DistanceM;
            if (from.DistanceM >= spot.DistanceM || to.DistanceM < spot.DistanceM) continue;
            var early = (spot.At - to.At).TotalSeconds;
            if (Math.Abs(early) <= Longest.TotalSeconds && (nearest is null || Math.Abs(early) < Math.Abs(nearest.Value))) nearest = early;
        }
        if (nearest is { } error) Errors.Add(new(error, ahead));
        else NotShown++;
    }
}
