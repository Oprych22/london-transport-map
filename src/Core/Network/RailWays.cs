using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Transport.Core.Network;

/// <summary>A place a train goes through, by its TIPLOC, and whether it stops there.</summary>
public readonly record struct RailCall(string Tiploc, bool Stops);

/// <summary>What was found for one list of places: a route, or why there is none. Ignored: places that are not on the route, as we do
/// not know where they are or have them wrong, with a star when the train stops there: the line past such a stop is then a guess.</summary>
public sealed record RailWay(Route? Route, IReadOnlyList<string> Ignored, string? Why);

/// <summary>Finds the line a National Rail train takes from the places it goes through. A train it finds no line for gets none, never a straight one. Safe for use from several threads.</summary>
public sealed class RailWays(TrackGraph tracks, IReadOnlyDictionary<string, RailPlace> places, Func<LatLon, bool> inArea)
{
    /// <summary>Stations are given by their entrance or middle, junctions by a point on the track. On 26 December 2026, 598 of 601 stations and 869 of 930 junctions were this near.</summary>
    const double StationM = 400, JunctionM = 100;
    /// <summary>A way between two places longer than this is not the train's: Waterloo to Richmond once went round by 2.4 times the straight line. RouteBuilder allows more, as TfL's stops are fewer.</summary>
    const double LongestDetour = 1.6, DetourAllowedM = 1000;
    const int MostDropped = 3;
    const string TooFew = "fewer than two places inside the area";

    readonly ConcurrentDictionary<string, bool> nearTrack = new();
    readonly ConcurrentDictionary<(string, string), bool> joined = new();

    public RailWay Find(IReadOnlyList<RailCall> calls)
    {
        var ignored = new List<string>();
        var inside = Inside(calls);
        var used = new List<RailCall>();
        foreach (var call in inside)
            if (places.ContainsKey(call.Tiploc) && IsNearTrack(call.Tiploc)) used.Add(call);
            else if (call.Stops && places.ContainsKey(call.Tiploc)) return new(null, ignored, $"{call.Tiploc} is too far from any track");
            else ignored.Add(KeyOf([call]));
        used = Joined(used);
        if (used.Count < 2) return new(null, ignored, TooFew);

        var why = Why(used);
        var miss = new RailWay(null, ignored.ToList(), why); // what is left out below helped nothing, so it is not blamed
        // Stops stay, so between two of them nothing can be mended.
        if (Enumerable.Range(1, used.Count - 1).Any(i => used[i - 1].Stops && used[i].Stops && !IsJoined(used[i - 1], used[i]))) return miss;
        for (var dropped = 0; ; dropped++)
        {
            if (Way(used) is { } way) return new(Route(KeyOf(calls), used, way), ignored, null);
            if (dropped == MostDropped) return miss;
            // A place at a wrong position spoils the hops beside it.
            var spoilt = Enumerable.Range(0, used.Count).Where(i => !used[i].Stops && ((i > 0 && !IsJoined(used[i - 1], used[i])) || (i < used.Count - 1 && !IsJoined(used[i], used[i + 1])))).ToList();
            if (spoilt.Count == 0) spoilt = Enumerable.Range(0, used.Count).Where(i => !used[i].Stops).ToList();
            var without = spoilt.Select(i => (Place: used[i].Tiploc, Left: Joined(used.Where((_, n) => n != i)))).Where(w => w.Left.Count >= 2).Select(w => (w.Place, w.Left, Way: Way(w.Left))).ToList();
            if (without.Count == 0) return miss;
            var best = without.OrderBy(w => w.Way is null).ThenBy(w => w.Way?.StopDistances[^1] ?? Enumerable.Range(1, w.Left.Count - 1).Count(i => !IsJoined(w.Left[i - 1], w.Left[i]))).First();
            ignored.Add(best.Place);
            used = best.Left;
        }
    }

    /// <summary>"BROMLYS* SHRTLND": the places in order, with a star where the train stops.</summary>
    public static string KeyOf(IReadOnlyList<RailCall> calls) => string.Join(' ', calls.Select(c => c.Stops ? c.Tiploc + "*" : c.Tiploc));

    public static IReadOnlyList<RailCall> Read(string key) => key.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(c => new RailCall(c.TrimEnd('*'), c.EndsWith('*'))).ToList();

    static Route Route(string key, List<RailCall> used, Fit way) => new("rail/" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16], "national-rail", Mode.NationalRail, "", way.Shape,
        used.Select((c, i) => new RouteStop(c.Tiploc, i, way.StopDistances[i])).ToList(), ShapeSource.Osm);

    /// <summary>The longest run of places without one outside the area. One that nobody knows does not break it.</summary>
    List<RailCall> Inside(IReadOnlyList<RailCall> calls)
    {
        var runs = new List<List<RailCall>> { new() };
        foreach (var call in calls)
            if (places.TryGetValue(call.Tiploc, out var place) && !inArea(place.At)) runs.Add([]);
            else runs[^1].Add(call);
        return runs.MaxBy(run => run.Count(c => places.ContainsKey(c.Tiploc)))!;
    }

    /// <summary>The same place twice running is one.</summary>
    static List<RailCall> Joined(IEnumerable<RailCall> calls)
    {
        var kept = new List<RailCall>();
        foreach (var call in calls)
            if (kept.Count > 0 && kept[^1].Tiploc == call.Tiploc) kept[^1] = new(call.Tiploc, kept[^1].Stops || call.Stops);
            else kept.Add(call);
        return kept;
    }

    bool IsNearTrack(string tiploc) => nearTrack.GetOrAdd(tiploc, id => tracks.OffM(places[id].At) <= (places[id].IsStation ? StationM : JunctionM));
    bool IsJoined(RailCall from, RailCall to) => joined.GetOrAdd((from.Tiploc, to.Tiploc), _ => Way([from, to]) is not null);

    string Why(List<RailCall> used)
    {
        var hop = Enumerable.Range(1, used.Count - 1).FirstOrDefault(i => !IsJoined(used[i - 1], used[i]));
        return hop > 0 ? $"no way from {used[hop - 1].Tiploc} to {used[hop].Tiploc}" : "no way through all places";
    }

    Fit? Way(IReadOnlyList<RailCall> calls)
    {
        var stops = calls.Select(c => places[c.Tiploc].At).ToList();
        return tracks.Path(stops, StationM, turnsAt: Enumerable.Range(0, calls.Count).Where(i => calls[i].Stops).ToHashSet(),
            accept: way => Enumerable.Range(1, stops.Count - 1).All(i => way.StopDistances[i] - way.StopDistances[i - 1] <= Geo.Metres(stops[i - 1], stops[i]) * LongestDetour + DetourAllowedM));
    }
}
