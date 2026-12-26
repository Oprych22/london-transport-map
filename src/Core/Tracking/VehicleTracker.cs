using Transport.Core.Estimating;
using Transport.Core.Feeds;
using Transport.Core.Network;

namespace Transport.Core.Tracking;

public enum LinkQuality { ById, Linked, Ambiguous }

/// <summary>
/// One vehicle. Trip goes up when it turns round or changes route. Ahead: its predictions in route order; Calls: which stop of the route each one is.
/// LastSaid: the last predicted time for each stop already passed, when it left if the feed says that. Text: where its newest row says it is, always naming
/// the stop; SaidBefore: how many answers just before this one said the same.
/// Without a Route it is known but cannot be drawn. NextTrips: what the feed already says of its later trips, each in order of time.
/// Mixed: its rows do not make one trip of a train, so some may be of another with the same number. Gps: where it was measured, when that was not long ago.
/// One that only GPS knows has nothing Ahead; the tracker gives none of those.
/// </summary>
public record TrackedVehicle(string Key, int Trip, Route? Route, IReadOnlyList<Prediction> Ahead, IReadOnlyList<int> Calls,
    IReadOnlyDictionary<string, DateTimeOffset> LastSaid, LinkQuality Link, DateTimeOffset AsOf, string? Text = null, int SaidBefore = 0,
    IReadOnlyList<IReadOnlyList<Prediction>>? NextTrips = null, bool Mixed = false, GpsPlace? Gps = null);

/// <summary>Turns the predictions of each poll into vehicles that keep their key from poll to poll. Not safe for use from two threads at once.</summary>
public sealed class VehicleTracker
{
    static readonly TimeSpan GoneAfter = TimeSpan.FromMinutes(10), StillNews = TimeSpan.FromSeconds(90), TripOver = TimeSpan.FromSeconds(30),
        RanOutWhenSaid = TimeSpan.FromSeconds(5), UnlinkedGoneAfter = TimeSpan.FromSeconds(60), NearlyDue = TimeSpan.FromSeconds(30), OneAnswer = TimeSpan.FromSeconds(20), OldAnswer = TimeSpan.FromMinutes(3);
    const double SameTimetable = 30; // seconds
    /// <summary>A number seen farther away than this, plus the distance a fast train makes since, is another train.</summary>
    const double NearM = 1000, FastestMps = 30;

    sealed class Known(string key, string? number)
    {
        public readonly string Key = key;
        /// <summary>What the feed calls it: null for trains without an ID.</summary>
        public readonly string? Number = number;
        public int Trip;
        public RouteFit? Fit;
        /// <summary>The feed's own id of the trip.</summary>
        public string? TripId;
        public Dictionary<string, DateTimeOffset> LastSaid = [];
        public required TrackedVehicle Now;
    }
    sealed record Seen(string? Number, IReadOnlyList<Prediction> Rows, RouteFit? Fit, LinkQuality Link, IReadOnlyList<IReadOnlyList<Prediction>>? NextTrips = null, bool Mixed = false);

    readonly RouteFinder finder;
    readonly TrainLinker linker;
    readonly RunTimes runTimes;
    readonly Func<string, string> stationOf, nameOf;
    readonly Dictionary<string, LatLon> places = [];
    readonly Dictionary<string, Known> vehicles = [];
    readonly Dictionary<(string Source, string Line), DateTimeOffset> newestUsed = [];
    long unnumbered;

    /// <summary>stationOf turns a platform id into the id the routes use; nameOf gives the name of a stop.</summary>
    public VehicleTracker(IReadOnlyList<Route> routes, RunTimes runTimes, Func<string, string>? stationOf = null, Func<string, string>? nameOf = null)
    {
        this.runTimes = runTimes;
        this.stationOf = stationOf ?? (id => id);
        this.nameOf = nameOf ?? (id => id);
        finder = new(routes, this.nameOf);
        linker = new(finder.RoutesOf, runTimes);
        foreach (var route in routes)
            foreach (var stop in route.Stops) places.TryAdd(stop.StopId, route.At(stop.DistanceM));
    }

    /// <summary>Takes the latest predictions of every source, also those that are unchanged since the last call.</summary>
    public IReadOnlyList<TrackedVehicle> Update(IReadOnlyList<Prediction> predictions, IReadOnlyDictionary<string, LineStatus> statuses, DateTimeOffset now)
    {
        var closed = statuses.Values.Where(LineClosure.IsClosed).Select(s => s.LineId).ToHashSet();
        var numbered = new Dictionary<string, List<Prediction>>();
        var unnumberedRows = new List<Prediction>();
        var hidden = new Dictionary<string, List<Prediction>>();
        var withdrawn = new List<Prediction>();
        var cancelledCalls = new List<Prediction>();
        var freshest = new Dictionary<string, DateTimeOffset>();
        var outdated = Outdated(predictions, now);
        foreach (var said in predictions)
        {
            if (closed.Contains(said.LineId) || !IsNews(said, now) || (outdated.Count > 0 && outdated.Contains((said.Source, said.LineId)))) continue;
            var row = said with { StopId = stationOf(said.StopId), DestinationId = said.DestinationId is { } to ? stationOf(to) : null };
            if (!freshest.TryGetValue(row.LineId, out var newest) || row.AsOf > newest) freshest[row.LineId] = row.AsOf;
            var number = Number(row);
            if (OffTheLine(row.LocationText))
            {
                if (number is null) withdrawn.Add(row);
                else if (hidden.TryGetValue(number, out var inDepot)) inDepot.Add(row);
                else hidden.Add(number, [row]);
            }
            else if (row is { Cancelled: true, VehicleId: null, Scheduled: not null }) cancelledCalls.Add(row); // one station speaks for itself only
            else if (row.Cancelled) withdrawn.Add(row);
            else if (number is null) unnumberedRows.Add(row);
            else if (numbered.TryGetValue(number, out var rows)) rows.Add(row);
            else numbered.Add(number, [row]);
        }

        // Numbers are reused, so another train with the number of one in a depot can be out on the line: its destination tells them apart.
        foreach (var (number, inDepot) in hidden)
            if (numbered.TryGetValue(number, out var rows) && rows.RemoveAll(r => inDepot.Any(d => MayShareDestination(d, r))) > 0 && rows.Count == 0) numbered.Remove(number);

        foreach (var known in vehicles.Values.ToList())
            if (closed.Contains(known.Now.Ahead[0].LineId) || (known.Number is { } n ? (hidden.TryGetValue(n, out var inDepot) && (!numbered.ContainsKey(n) || inDepot.Any(d => MayShareDestination(d, known.Now.Ahead[0]))))
                    || (!numbered.ContainsKey(n) && withdrawn.Any(w => Number(w) == n))
                : withdrawn.Any(w => TrainLinker.Difference([w], known.Now.Ahead) is not null)))
                vehicles.Remove(known.Key);

        var seen = new HashSet<string>();
        var byNumber = vehicles.Values.Where(v => v.Number is not null).ToLookup(v => v.Number!);
        foreach (var (number, rows) in numbered)
            TakeNumbered(number, rows, byNumber[number].ToList(), seen, now);
        TakeUnnumbered(linker.Link(unnumberedRows, now), seen, now);

        foreach (var known in vehicles.Values.Where(v => !seen.Contains(v.Key)).ToList())
        {
            var last = known.Now;
            var newest = freshest.GetValueOrDefault(last.Ahead[0].LineId);
            var skipped = known.Number is null && now - last.AsOf > UnlinkedGoneAfter && newest > last.AsOf;
            // A numbered train at its last stop stays while the answer is only old, or it would blink when the next one still has it. Not for long: an answer without the line looks the same.
            var onlyOld = known.Number is not null && last.Ahead[0].Mode != Mode.Bus && now - last.AsOf < OldAnswer && last.Ahead[^1].Expected <= last.AsOf + TripOver && newest <= last.AsOf + OneAnswer;
            var cancelled = known.Number is null && cancelledCalls.Any(c => TrainLinker.Difference([c], last.Ahead) < SameTimetable);
            if (skipped || cancelled || (last.Ahead[^1].Expected + TripOver < now && !onlyOld)) vehicles.Remove(known.Key);
        }
        foreach (var known in vehicles.Values.Where(v => now - v.Now.AsOf >= GoneAfter).ToList()) vehicles.Remove(known.Key);
        return vehicles.Values.Select(v => v.Now).ToList();
    }

    /// <summary>The lines of a source whose answer is older than one already used: TfL's caches sometimes give those. A clock an hour wrong must not block a line, so only near times count.</summary>
    HashSet<(string, string)> Outdated(IReadOnlyList<Prediction> predictions, DateTimeOffset now)
    {
        var newest = new Dictionary<(string, string), DateTimeOffset>();
        foreach (var row in predictions)
            if (!newest.TryGetValue((row.Source, row.LineId), out var asOf) || row.AsOf > asOf) newest[(row.Source, row.LineId)] = row.AsOf;
        var outdated = new HashSet<(string, string)>();
        foreach (var (line, asOf) in newest)
            if (newestUsed.TryGetValue(line, out var used) && asOf < used && used - asOf < GoneAfter) outdated.Add(line);
            else if (asOf <= now + StillNews) newestUsed[line] = asOf;
        return outdated;
    }

    /// <summary>
    /// A Tube row runs out at the moment of arrival, so a train at the platform has just run out by the time we have it: that is still news.
    /// A row that had run out long before the feed said it is not.
    /// </summary>
    static bool IsNews(Prediction row, DateTimeOffset now) => row.Expires > now || (row.Expires >= row.AsOf - RanOutWhenSaid && row.AsOf >= now - StillNews);

    internal static bool OffTheLine(string? text) => text is not null && (text.Contains("Sidings", StringComparison.OrdinalIgnoreCase) || text.Contains("Depot", StringComparison.OrdinalIgnoreCase));

    /// <summary>False only when both say where they go and it differs: some rows of a train leave it out.</summary>
    static bool MayShareDestination(Prediction a, Prediction b) =>
        a.DestinationId is not null && b.DestinationId is not null ? a.DestinationId == b.DestinationId
            : a.DestinationName == "" || b.DestinationName == "" || a.DestinationName == b.DestinationName;

    /// <summary>A bus plate is one bus wherever it is. A train number only means something on its line. This is the key of a vehicle on the map, unless two share a number.</summary>
    public static string? Number(Prediction row) => row.VehicleId is null ? null : row.Mode == Mode.Bus ? row.VehicleId : $"{row.LineId}/{row.VehicleId}";

    void TakeNumbered(string number, List<Prediction> rows, List<Known> before, HashSet<string> seen, DateTimeOffset now)
    {
        rows.Sort((a, b) => a.Expected.CompareTo(b.Expected));
        if (rows[0].Mode != Mode.Tube)
        {
            // The rows of the next trip, back or on another route, come in the same answer, and may be due before the end of this one: they wait.
            var known = before.FirstOrDefault();
            var trips = rows.GroupBy(r => (r.LineId, r.Direction, r.TripId)).ToList();
            var trip = trips.FirstOrDefault(t => known is { TripId: not null } && t.Key == (known.Now.Ahead[0].LineId, known.Now.Ahead[0].Direction, known.TripId)) ?? trips[0];
            var current = trip.ToList();
            Take(known, new(number, current, finder.Find(current[0].LineId, current, known?.Fit), LinkQuality.ById, trips.Where(t => t != trip).Select(t => t.ToList()).ToList()), number, seen, now);
            return;
        }

        // Tube numbers are reused, so one number can be two trains at once.
        var trains = new List<List<Prediction>>();
        var oneDestination = rows.Select(r => r.DestinationId).OfType<string>().Distinct().Count() == 1;
        foreach (var trip in rows.GroupBy(r => oneDestination ? "" : r.DestinationId ?? r.DestinationName).SelectMany(g => Apart(g.ToList(), now)))
            if (!trains.Any(t => t[^1].Expected <= trip[0].Expected && Metres(t[^1].StopId, trip[0].StopId) <= NearM)) trains.Add(trip);

        var free = before.ToList();
        var pairs = trains.Select(train => (Train: train, Fits: free.Select(known => (Known: known, Gap: Gap(known, train))).Where(f => f.Gap <= NearM + FastestMps * Math.Max(0, (now - f.Known.Now.AsOf).TotalSeconds)).ToList()))
            .SelectMany(t => t.Fits.Select(f => (t.Train, f.Known, f.Gap, Turned: f.Known.Now.Ahead[0].Direction != t.Train[0].Direction))).OrderBy(p => p.Turned).ThenBy(p => p.Gap).ToList();
        var taken = new Dictionary<List<Prediction>, Known>();
        foreach (var pair in pairs)
            if (!taken.ContainsKey(pair.Train) && free.Remove(pair.Known)) taken.Add(pair.Train, pair.Known);
        foreach (var train in trains)
        {
            var known = taken.GetValueOrDefault(train);
            var fit = finder.Find(train[0].LineId, train, known?.Fit);
            var mixed = fit is null || fit.Ahead.Count < RouteFinder.WithoutRepeats(train).Count(r => places.ContainsKey(r.StopId));
            Take(known, new(number, train, fit, LinkQuality.ById, Mixed: mixed), number, seen, now);
        }
    }

    /// <summary>Rows that fit no route together can be two trains with one number.</summary>
    IEnumerable<List<Prediction>> Apart(List<Prediction> rows, DateTimeOffset now)
    {
        if (rows.Count < 2 || finder.Find(rows[0].LineId, rows, null) is not null) return [rows];
        var trains = linker.Link(rows, now).Select(t => t.Rows.ToList()).ToList();
        return trains.Count == 2 && trains.All(t => finder.Find(t[0].LineId, t, null) is not null) ? trains.OrderBy(t => t[0].Expected) : [rows];
    }

    void TakeUnnumbered(IReadOnlyList<LinkedTrain> trains, HashSet<string> seen, DateTimeOffset now)
    {
        var before = vehicles.Values.Where(v => v.Number is null).ToLookup(v => v.Now.Ahead[0].LineId);
        var pairs = trains.SelectMany(train => before[train.Rows[0].LineId].Select(known => (Train: train, Known: known, Off: TrainLinker.Difference(train.Rows, known.Now.Ahead, train.Rounded))))
            .Where(p => p.Off is not null).Select(p => (p.Train, p.Known, Off: p.Off!.Value)).OrderBy(p => p.Off - (SameFront(p.Train, p.Known) ? FrontWorthSec : 0)).ToList();
        var chosen = new Dictionary<LinkedTrain, (Known Known, double Off)>();
        var used = new HashSet<Known>();
        foreach (var (train, known, off) in pairs)
            if (!chosen.ContainsKey(train) && used.Add(known)) chosen.Add(train, (known, off));
        // When every train slips, each can look most like the one behind it, which leaves one over at both ends: then move each along by one.
        for (var moved = true; moved;)
        {
            moved = false;
            foreach (var (train, known, off) in pairs)
            {
                if (used.Contains(known) || !chosen.TryGetValue(train, out var match2)) continue;
                var next = pairs.FirstOrDefault(p => p.Known == match2.Known && !chosen.ContainsKey(p.Train));
                if (next.Train is null) continue;
                (chosen[train], chosen[next.Train]) = ((known, off), (next.Known, next.Off));
                moved = used.Add(known);
                break;
            }
        }
        var rivals = pairs.ToLookup(p => p.Train);
        var rivalsOfKnown = pairs.ToLookup(p => p.Known);
        foreach (var train in trains)
        {
            var (known, ambiguous) = ((Known?)null, train.Ambiguous);
            if (chosen.TryGetValue(train, out var match))
            {
                known = match.Known;
                // Two that claim the same stop are rivals. Pieces of one train, cut where a stop is left out, share none and are not.
                var stops = train.Rows.Select(r => r.StopId).Where(id => known.Now.Ahead.Any(a => a.StopId == id)).ToHashSet();
                ambiguous |= rivals[train].Any(p => p.Known != known && TrainLinker.TooClose(match.Off, p.Off) && p.Known.Now.Ahead.Any(a => stops.Contains(a.StopId)))
                    || rivalsOfKnown[known].Any(p => p.Train != train && TrainLinker.TooClose(match.Off, p.Off) && p.Train.Rows.Any(r => stops.Contains(r.StopId)));
            }
            Take(known, new(null, train.Rows, finder.Find(train.Rows[0].LineId, train.Rows, known?.Fit), ambiguous ? LinkQuality.Ambiguous : LinkQuality.Linked),
                $"{train.Rows[0].LineId}~{(known is null ? unnumbered++ : 0)}", seen, now);
        }
    }

    /// <summary>
    /// A stop far ahead can list a train before the stops between do, so one train comes as two pieces that later join, or as one that is cut.
    /// The train is where its first stops are: when each has the other's first stop, the pair is matched as if it fitted this much better.
    /// </summary>
    const double FrontWorthSec = 60;

    static bool SameFront(LinkedTrain train, Known known) =>
        known.Now.Ahead.Any(a => a.StopId == train.Rows[0].StopId) && known.Now.Ahead.Take(2).Any(a => train.Rows.Any(r => r.StopId == a.StopId));

    void Take(Known? known, Seen seen, string wantedKey, HashSet<string> seenKeys, DateTimeOffset now)
    {
        var key = known?.Key ?? wantedKey;
        for (var n = 2; known is null && vehicles.ContainsKey(key); n++) key = $"{wantedKey}#{n}";
        var before = known?.Fit;
        var fit = seen.Fit;
        known ??= new(key, seen.Number) { Now = null! };
        var asOf = seen.Rows.Max(r => r.AsOf);
        var tripId = seen.Rows[0].TripId;
        if (before is not null && fit is not null && before.Route.Id == fit.Route.Id) fit = WithLeftOut(before, fit, asOf);
        if (before is not null && fit is not null)
        {
            var turned = fit.Route.Direction != before.Route.Direction || fit.Route.LineId != before.Route.LineId;
            var startedAgain = fit.Route.Id == before.Route.Id && fit.Calls[0] < before.Calls[0]
                && ((known.TripId is not null && known.TripId != tripId) || (before.Calls[0] >= before.Route.Stops.Count - 2 && fit.Calls[0] < before.Route.Stops.Count / 2));
            if (turned || startedAgain) known.LastSaid = [];
            else Pass(known, before, fit, now);
            if (startedAgain || fit.Route.Id != before.Route.Id) known.Trip++;
        }
        if (fit is not null) known.Fit = fit;
        known.TripId = tripId;
        var ahead = fit?.Ahead ?? seen.Rows;
        var (text, textAsOf) = TextOf(seen.Fit?.Ahead ?? seen.Rows);
        var saidBefore = known.Now is { } last && text is not null && last.Text == text ? last.SaidBefore + (textAsOf > last.AsOf ? 1 : 0) : 0;
        known.Now = new(key, known.Trip, fit?.Route, ahead, fit?.Calls ?? [], new Dictionary<string, DateTimeOffset>(known.LastSaid), seen.Link, asOf, text, saidBefore, seen.NextTrips, seen.Mixed);
        vehicles[key] = known;
        seenKeys.Add(key);
    }

    /// <summary>
    /// TfL renews each station's answer on its own, so the rows of one train can be a minute apart in age: only the newest says where it is now.
    /// "At Platform" names no stop. It is the stop of that row, unless the train is still some way off.
    /// Only the rows of its trip are asked: one that fits no route with the others may be of another train with the same number.
    /// </summary>
    (string? Text, DateTimeOffset AsOf) TextOf(IReadOnlyList<Prediction> rows)
    {
        var asOf = rows.Max(r => r.AsOf);
        var newest = rows.Where(r => r.AsOf == asOf).MinBy(r => r.Expected)!;
        if (newest.LocationText != "At Platform") return (newest.LocationText, asOf);
        return (newest.Expected - asOf <= NearlyDue ? $"At {nameOf(newest.StopId)}" : null, asOf);
    }

    /// <summary>Puts back the stops before the first one listed that are not due yet: the feed left them out, or the vehicle would leap a stop forward.</summary>
    static RouteFit WithLeftOut(RouteFit before, RouteFit fit, DateTimeOffset asOf)
    {
        var count = 0;
        while (count < before.Calls.Count && before.Calls[count] < fit.Calls[0]) count++;
        var from = 0;
        while (from < count && before.Ahead[from].Expected <= asOf + NearlyDue) from++;
        if (from == count || before.Ahead[count - 1].Expected >= fit.Ahead[0].Expected) return fit;
        var text = fit.Ahead[0].LocationText;
        return fit with
        {
            Ahead = [.. before.Ahead.Skip(from).Take(count - from).Select(a => a with { LocationText = text }), .. fit.Ahead],
            Calls = [.. before.Calls.Skip(from).Take(count - from), .. fit.Calls],
        };
    }

    /// <summary>Notes the stops passed since the last poll, and learns the run times between them.</summary>
    void Pass(Known known, RouteFit before, RouteFit fit, DateTimeOffset now)
    {
        var hour = RunTimes.HourOf(now);
        var stops = fit.Route.Stops;
        var places = Enumerable.Range(0, fit.Calls[0]).ToLookup(i => stops[i].StopId);
        var passed = before.Ahead.Where(a => places.Contains(a.StopId) && !fit.Ahead.Any(f => f.StopId == a.StopId && (f.Expected - a.Expected).Duration() < StillNews)).ToList();
        foreach (var stop in fit.Ahead) if (!places.Contains(stop.StopId)) known.LastSaid.Remove(stop.StopId);
        foreach (var stop in passed) known.LastSaid[stop.StopId] = stop.ExpectedDeparture ?? stop.Expected;
        foreach (var stop in passed)
        {
            var place = places[stop.StopId].Last();
            var following = stops[place + 1].StopId;
            var at = place + 1 == fit.Calls[0] ? fit.Ahead[0].Expected : known.LastSaid.TryGetValue(following, out var said) ? said : (DateTimeOffset?)null;
            if (passed.FirstOrDefault(p => p.StopId == following) is { } came && place + 1 != fit.Calls[0]) at = came.Expected;
            if (at is { } arrival) runTimes.Learn(fit.Route.LineId, stop.StopId, following, hour, arrival - stop.Expected);
        }
    }

    double Metres(string a, string b) => places.TryGetValue(a, out var from) && places.TryGetValue(b, out var to) ? Geo.Metres(from, to) : double.PositiveInfinity;

    /// <summary>How far apart the vehicle was and the train is, at least: each is somewhere between the stop behind it and the next.</summary>
    double Gap(Known known, List<Prediction> train)
    {
        var fit = finder.Find(train[0].LineId, train, known.Fit);
        return Ends(known.Fit, known.Now.Ahead).SelectMany(a => Ends(fit, train), Metres).DefaultIfEmpty(double.PositiveInfinity).Min();

        static IEnumerable<string> Ends(RouteFit? fit, IReadOnlyList<Prediction> rows) =>
            fit is null ? [rows[0].StopId] : [fit.Route.Stops[fit.Calls[0]].StopId, fit.Route.Stops[Math.Max(0, fit.Calls[0] - 1)].StopId];
    }
}
