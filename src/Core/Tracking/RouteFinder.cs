using Transport.Core.Feeds;
using Transport.Core.Network;

namespace Transport.Core.Tracking;

/// <summary>
/// Ahead holds the predictions that fit the route, in its order; Calls says which stop of the route each one is. TextAgainst: its location text
/// names a place it cannot be at on this route.
/// </summary>
public sealed record RouteFit(Route Route, IReadOnlyList<Prediction> Ahead, IReadOnlyList<int> Calls, bool TextAgainst = false);

/// <summary>Finds the route a vehicle is on from the order of the stops it is expected at.</summary>
public sealed class RouteFinder
{
    /// <summary>A diversion or a stop we do not know must not lose the vehicle.</summary>
    const double ShareThatMustFit = 0.75;
    /// <summary>Real answers have neighbouring stops the wrong way round by 30 to 40 s.</summary>
    static readonly TimeSpan MostSwapped = TimeSpan.FromSeconds(60);
    static readonly TimeSpan SameCall = TimeSpan.FromSeconds(90);

    sealed record Known(Route Route, Dictionary<string, int[]> Places, string LastName, int Order);
    readonly Dictionary<string, Known[]> lines;
    readonly Func<string, string> nameOf;
    readonly Dictionary<string, string> plainNames = [];

    public RouteFinder(IReadOnlyList<Route> routes, Func<string, string> nameOf)
    {
        this.nameOf = nameOf;
        lines = routes.GroupBy(r => r.LineId).ToDictionary(line => line.Key, line => line.Select((r, order) => new Known(r,
            r.Stops.Select((s, i) => (s.StopId, i)).GroupBy(s => s.StopId).ToDictionary(s => s.Key, s => s.Select(x => x.i).ToArray()),
            PlaceName.Plain(nameOf(r.Stops[^1].StopId)), order)).ToArray());
    }

    string PlainName(string stopId) => plainNames.TryGetValue(stopId, out var name) ? name : plainNames[stopId] = PlaceName.Plain(nameOf(stopId));

    public IReadOnlyList<Route> RoutesOf(string lineId) => lines.TryGetValue(lineId, out var line) ? line.Select(k => k.Route).ToList() : [];

    /// <summary>
    /// Null when no route has the stops in this order. Between routes that fit: the direction the feed gives, then the most stops, then the
    /// destination, then the route it was on before unless its text was against that twice running, then where its text can be true, then the one
    /// with the fewest stops left out. One text may run ahead of the times; two say the route is the wrong way round.
    /// </summary>
    public RouteFit? Find(string lineId, IReadOnlyList<Prediction> rows, RouteFit? before)
    {
        if (rows.Count == 0 || !lines.TryGetValue(lineId, out var line)) return null;
        var calls = WithoutRepeats(rows);
        var direction = calls.Select(r => r.Direction).FirstOrDefault(d => d is not null);
        var destination = calls[^1].DestinationId;
        var destinationName = PlaceName.Plain(calls[^1].DestinationName);

        (RouteFit Fit, (bool, int, int, bool, int, int, int) Rank)? best = null;
        foreach (var known in line)
        {
            if (Match(known, calls, before?.Route.Id == known.Route.Id ? before.Calls[0] : null) is not { } fit) continue;
            var ends = destination is not null
                ? known.Route.Stops[^1].StopId == destination ? 2 : known.Places.TryGetValue(destination, out var places) && places[^1] >= fit.Calls[^1] ? 1 : 0
                : destinationName.Length > 0 && known.LastName.StartsWith(destinationName, StringComparison.Ordinal) ? 2 : 0;
            // "At Euston Square" with Liverpool Street next is true one way round only.
            var agrees = TextPlace.Of(fit.Ahead[0].LocationText, known.Route, fit.Calls[0], PlainName) is not { } named ? 0
                : TextPlace.Beyond(named, fit.Calls[0], fit.Ahead[0].Expected - fit.Ahead[0].AsOf) ? -1 : 1;
            var stays = before?.Route.Id == known.Route.Id && !(agrees < 0 && before.TextAgainst);
            fit = fit with { TextAgainst = agrees < 0 };
            var rank = (direction == known.Route.Direction, fit.Calls.Count, ends, stays, agrees, fit.Calls[0] - fit.Calls[^1], -known.Order);
            if (best is null || rank.CompareTo(best.Value.Rank) > 0) best = (fit, rank);
        }
        return best?.Fit;
    }

    /// <summary>In order of time. A station lists one train at each platform it may use.</summary>
    public static List<Prediction> WithoutRepeats(IEnumerable<Prediction> rows)
    {
        var sorted = rows.OrderBy(r => r.Expected).ToList();
        if (sorted.Select(r => r.StopId).ToHashSet().Count == sorted.Count) return sorted;
        var kept = new List<Prediction>();
        foreach (var row in sorted)
            if (!kept.Any(k => k.StopId == row.StopId && row.Expected - k.Expected < SameCall)) kept.Add(row);
        return kept;
    }

    /// <summary>The longest run of predictions that goes forward along the route. Their times never go down: a swapped one takes the time before it.</summary>
    static RouteFit? Match(Known known, List<Prediction> calls, int? placeBefore)
    {
        // Nearly always every stop is on the route once, in order.
        var plain = new int[calls.Count];
        for (var i = 0; ; i++)
        {
            if (i == plain.Length) return new(known.Route, calls, plain);
            if (!known.Places.TryGetValue(calls[i].StopId, out var once) || once.Length > 1 || (i > 0 && once[0] <= plain[i - 1])) break;
            plain[i] = once[0];
        }

        // Forward along the route, where a stop may be due a little before the one ahead of it.
        var steps = calls.SelectMany((call, row) => known.Places.GetValueOrDefault(call.StopId, []).Select(place => (Row: row, Place: place)))
            .OrderBy(s => s.Place).ThenBy(s => calls[s.Row].Expected).ToArray();
        if (steps.Length == 0) return null;
        // For each step: how many fit up to here, how many of those are swapped, the first place of that run, and the step before.
        var (count, swapped, first, from) = (new int[steps.Length], new int[steps.Length], new int[steps.Length], new int[steps.Length]);
        var best = 0;
        for (var i = 0; i < steps.Length; i++)
        {
            (count[i], first[i], from[i]) = (1, steps[i].Place, -1);
            for (var j = 0; j < i; j++)
            {
                var gap = calls[steps[i].Row].Expected - calls[steps[j].Row].Expected;
                if (steps[j].Place >= steps[i].Place || gap < -MostSwapped) continue;
                var swaps = swapped[j] + (gap < TimeSpan.Zero ? 1 : 0);
                if ((count[j] + 1, -swaps, first[j]).CompareTo((count[i], -swapped[i], first[i])) > 0 && !Uses(j, steps[i].Row))
                    (count[i], swapped[i], first[i], from[i]) = (count[j] + 1, swaps, first[j], j);
            }
            if (Rank(i).CompareTo(Rank(best)) > 0) best = i;
        }
        // The other way along the same stops is all swaps.
        if (count[best] < Math.Ceiling(calls.Count * ShareThatMustFit) || swapped[best] > Math.Max(1, count[best] / 4)) return null;
        var run = new List<(int Row, int Place)>();
        for (var i = best; i >= 0; i = from[i]) run.Add(steps[i]);
        run.Reverse();
        var ahead = run.Select(s => calls[s.Row]).ToList();
        for (var i = 1; i < ahead.Count; i++) if (ahead[i].Expected < ahead[i - 1].Expected) ahead[i] = ahead[i] with { Expected = ahead[i - 1].Expected };
        return new(known.Route, ahead, run.Select(s => s.Place).ToList());

        bool Uses(int step, int row)
        {
            for (; step >= 0; step = from[step]) if (steps[step].Row == row) return true;
            return false;
        }

        // As many as fit, then few swaps, then no stops left out, then near where it was.
        (int, int, int, int) Rank(int i) => (count[i], -swapped[i], first[i] - steps[i].Place, placeBefore is { } p ? -Math.Abs(first[i] - p) : -first[i]);
    }
}
