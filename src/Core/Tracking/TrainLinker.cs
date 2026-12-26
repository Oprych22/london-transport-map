using Transport.Core.Estimating;
using Transport.Core.Feeds;
using Transport.Core.Network;

namespace Transport.Core.Tracking;

/// <summary>The predictions of one train that carries no ID, in order. Ambiguous means another train fits nearly as well somewhere along it.
/// Rounded means its line gives whole minutes.</summary>
public sealed record LinkedTrain(IReadOnlyList<Prediction> Rows, bool Ambiguous, bool Rounded = false);

/// <summary>
/// Joins predictions without a vehicle ID into trains, by destination, stop order and usual run time. Rows that give the timetable are joined by
/// that and not by the estimate: each station hears at its own time that a train is late, but the timetable stays the same everywhere.
/// </summary>
public sealed class TrainLinker(Func<string, IReadOnlyList<Route>> routesOf, RunTimes runTimes)
{
    const double WorstMatchSec = 90, TooCloseSec = 45, NearlyAsGoodSec = 20;
    /// <summary>The DLR gives whole minutes, so neighbouring stops have the same time, or the later one is a moment earlier.</summary>
    const double MostSwappedSec = 5;
    /// <summary>A whole minute at each of two stops puts the time between them up to a minute out, on top of what the run time is out by.</summary>
    const double RoundedSec = 60;
    /// <summary>What a hop within one answer is allowed for it. On Boxing Day 2026, 45 followed as many trains as 60 (30 fewer), and it leaves less room to join a train to the one 2 minutes behind.</summary>
    const double RoundedHopSec = 45;
    /// <summary>A timetable has minutes to spare here and there: on 26 December 2026 up to 2.5 minutes more than the distance says.</summary>
    const double TimetableSec = 90;
    /// <summary>How many stops ahead to look when the next one has no prediction for the train.</summary>
    const int FarthestStop = 2;

    readonly record struct Hop(string From, string To, double RunSec);
    sealed class Call(Prediction row)
    {
        public readonly Prediction Row = row;
        public Call? Before, After;
        public bool Ambiguous;
    }

    public IReadOnlyList<LinkedTrain> Link(IEnumerable<Prediction> rows, DateTimeOffset now)
    {
        var trains = new List<LinkedTrain>();
        var hour = RunTimes.HourOf(now);
        // By line, and nearly all of its rows: now and then a DLR stop's times drift by some seconds for one answer.
        var rounded = rows.GroupBy(r => r.LineId).Where(line => line.Count(WholeMinutes) >= 0.9 * line.Count()).Select(line => line.Key).ToHashSet();
        var timetabled = rows.Where(r => r.Scheduled is not null).Select(r => r.LineId).ToHashSet();
        foreach (var group in rows.GroupBy(r => (r.LineId, To: r.DestinationId ?? r.DestinationName, Way: Compass(r))))
        {
            var isRounded = rounded.Contains(group.Key.LineId);
            var worst = WorstMatchSec + (isRounded ? RoundedHopSec : 0) + (timetabled.Contains(group.Key.LineId) ? TimetableSec : 0);
            // TfL leaves the direction out at the destination itself, so those rows may join either direction.
            var free = group.Where(r => r.Direction is null).ToList();
            foreach (var direction in group.Where(r => r.Direction is not null).GroupBy(r => r.Direction))
            {
                var linked = Chains([.. direction, .. free], Routes(group.Key.LineId, direction.Key, group.Key.To), hour, worst, isRounded);
                trains.AddRange(linked.Where(t => t.Rows.Any(r => r.Direction is not null)));
                free = linked.Where(t => t.Rows.All(r => r.Direction is null)).SelectMany(t => t.Rows).ToList();
            }
            if (free.Count == 0) continue;
            // In the wrong direction the times run backwards and nearly nothing joins.
            // Where trains come to one end from both sides, those that no other row joined are tried the other way.
            var ways = routesOf(group.Key.LineId).Select(r => r.Direction).Distinct().Select(d => Routes(group.Key.LineId, d, group.Key.To)).ToList();
            if (ways.Count == 0) ways.Add([]);
            while (ways.Count > 0 && free.Count > 0)
            {
                var (way, linked) = ways.Select(w => (w, Trains: Chains(free, w, hour, worst, isRounded))).MinBy(t => t.Trains.Count);
                ways.Remove(way);
                trains.AddRange(ways.Count == 0 ? linked : linked.Where(t => t.Rows.Count > 1));
                free = linked.Where(t => t.Rows.Count == 1).Select(t => t.Rows[0]).ToList();
            }
        }
        return trains;
    }

    /// <summary>How well a train of this poll matches one of the last: the mean difference in seconds at the stops they share. Null when they share none or differ too much.</summary>
    public static double? Difference(IReadOnlyList<Prediction> now, IReadOnlyList<Prediction> before, bool rounded = false)
    {
        if (now[0].LineId != before[0].LineId || (now[0].DestinationId ?? now[0].DestinationName) != (before[0].DestinationId ?? before[0].DestinationName)) return null;
        var (total, shared) = (0.0, 0);
        foreach (var row in now)
            if (before.FirstOrDefault(b => b.StopId == row.StopId) is { } same)
                (total, shared) = (total + Math.Abs((row.Scheduled is { } due && same.Scheduled is { } wasDue ? due - wasDue : row.Expected - same.Expected).TotalSeconds), shared + 1);
        // "10 min" in two answers is the same train, and its time has moved by as much as the answers are apart: that much more is allowed, and no more.
        var worst = WorstMatchSec + (rounded ? Math.Min(RoundedSec, Math.Abs((now.Max(r => r.AsOf) - before.Max(r => r.AsOf)).TotalSeconds)) : 0);
        return shared > 0 && total / shared <= worst ? total / shared : null;
    }

    /// <summary>True when the other match is too good to be sure of the chosen one: both fit well, or the other fits nearly as well.</summary>
    public static bool TooClose(double chosen, double other) => (chosen <= TooCloseSec && other <= TooCloseSec) || other - chosen <= NearlyAsGoodSec;

    /// <summary>Trains that give no destination and no direction still name the platform: "Northbound - Platform 3".</summary>
    static string? Compass(Prediction row) =>
        row.Direction is null && row.DestinationId is null && row.Platform?.Split(' ')[0] is { } word && word.EndsWith("bound", StringComparison.Ordinal) ? word : null;

    /// <summary>A route as far as the trains go: Last is the place where they end.</summary>
    readonly record struct Way(Route Route, int Last);

    List<Way> Routes(string lineId, string? direction, string destination)
    {
        var routes = routesOf(lineId).Where(r => r.Direction == direction).ToList();
        var there = routes.Where(r => r.Stops.Any(s => s.StopId == destination)).ToList();
        return there.Count > 0 ? there.Select(r => new Way(r, r.Stops.Select((s, i) => (s.StopId, i)).Last(s => s.StopId == destination).i)).ToList() : routes.Select(r => new Way(r, r.Stops.Count - 1)).ToList();
    }

    List<LinkedTrain> Chains(IReadOnlyList<Prediction> rows, List<Way> routes, int hour, double worst, bool roundedTimes)
    {
        var calls = RepeatsOut(rows, routes, roundedTimes).Select(r => new Call(r)).ToList();
        var at = calls.ToLookup(c => c.Row.StopId);
        for (var ahead = 1; ahead <= FarthestStop; ahead++)
        {
            var pairs = new List<(Call From, Call To, double OffSec)>();
            foreach (var hop in Hops(routes, ahead, hour))
                foreach (var from in at[hop.From].Where(c => c.After is null))
                    foreach (var to in at[hop.To].Where(c => c.Before is null))
                    {
                        var took = (Due(to.Row) - Due(from.Row)).TotalSeconds;
                        if (took >= -MostSwappedSec && Math.Abs(took - hop.RunSec) <= worst) pairs.Add((from, to, Math.Abs(took - hop.RunSec)));
                    }
            var joined = new Dictionary<(string, string), List<(Call From, Call To)>>();
            foreach (var (from, to, off) in pairs.OrderBy(p => p.OffSec))
            {
                if (from.After is not null || to.Before is not null) continue;
                var key = (from.Row.StopId, to.Row.StopId);
                if (!joined.TryGetValue(key, out var others)) joined.Add(key, others = []);
                // Trains on one track do not overtake.
                if (others.Any(o => Due(o.From.Row) < Due(from.Row) != Due(o.To.Row) < Due(to.Row))) continue;
                (from.After, to.Before) = (to, from);
                others.Add((from, to));
                if (pairs.Any(p => p.From == from != (p.To == to) && TooClose(off, p.OffSec))) from.Ambiguous = to.Ambiguous = true;
            }
        }
        return calls.Where(c => c.Before is null).Select(first =>
        {
            var train = new List<Call>();
            for (var call = first; call is not null; call = call.After) train.Add(call);
            return new LinkedTrain(InStep(train), train.Any(c => c.Ambiguous), roundedTimes);
        }).ToList();
    }

    static DateTimeOffset Due(Prediction row) => row.Scheduled ?? row.Expected;

    /// <summary>
    /// Where some stations do not know yet that the train is late, their times are too early: it takes at least half the timetabled run from the stop before.
    /// </summary>
    static List<Prediction> InStep(List<Call> train)
    {
        var rows = train.Select(c => c.Row).ToList();
        for (var i = 1; i < rows.Count; i++)
            if (rows[i].Scheduled is { } due && rows[i - 1].Scheduled is { } before && rows[i - 1].Expected + (due - before) / 2 is var soonest && rows[i].Expected < soonest)
                rows[i] = rows[i] with { Expected = soonest, ExpectedDeparture = rows[i].ExpectedDeparture < soonest ? soonest : rows[i].ExpectedDeparture };
        return rows;
    }

    /// <summary>The DLR says "3 min": its times are the time of the answer and a whole number of minutes.</summary>
    static bool WholeMinutes(Prediction row) => Math.Abs(Math.IEEERemainder((row.Expected - row.AsOf).TotalSeconds, 60)) <= 2;

    IEnumerable<Hop> Hops(List<Way> routes, int ahead, int hour)
    {
        var done = new HashSet<(string, string)>();
        foreach (var (route, last) in routes)
            for (var i = 0; i + ahead <= last; i++)
            {
                var (from, to) = (route.Stops[i].StopId, route.Stops[i + ahead].StopId);
                if (!done.Add((from, to))) continue;
                var run = 0.0;
                for (var k = i; k < i + ahead; k++)
                    run += (runTimes.Between(route.LineId, route.Stops[k].StopId, route.Stops[k + 1].StopId, hour)
                        ?? RunTimes.Guess(route.Mode, route.Stops[k + 1].DistanceM - route.Stops[k].DistanceM)).TotalSeconds;
                yield return new(from, to, run);
            }
    }

    /// <summary>
    /// One train listed at two platforms of a station has the same time at both. With whole minutes the two may be a minute apart, and then they
    /// are one train only where every route comes in from the same stop, or starts there: where two branches meet, two trains can be that close.
    /// A stop on none of the routes is left alone.
    /// </summary>
    static IEnumerable<Prediction> RepeatsOut(IEnumerable<Prediction> rows, List<Way> routes, bool rounded)
    {
        var from = routes.SelectMany(w => w.Route.Stops.Select((s, i) => (s.StopId, Before: i == 0 ? "" : w.Route.Stops[i - 1].StopId))).Distinct().ToLookup(s => s.StopId);
        return rows.OrderBy(Due).GroupBy(r => r.StopId).SelectMany(stop =>
        {
            var oneWayIn = rounded && from[stop.Key].Any() && from[stop.Key].Count(s => s.Before != "") <= 1;
            var kept = new List<Prediction>();
            foreach (var row in stop)
            {
                if (kept.Count == 0) { kept.Add(row); continue; }
                var otherPlatform = oneWayIn && row.Platform is not null && kept[^1].Platform is not null && row.Platform != kept[^1].Platform;
                if ((Due(row) - Due(kept[^1])).TotalSeconds > (otherPlatform ? RoundedSec + MostSwappedSec : MostSwappedSec)) kept.Add(row);
            }
            return kept;
        });
    }
}
