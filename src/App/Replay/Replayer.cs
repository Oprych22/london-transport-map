using System.IO.Compression;
using System.Text.Json;
using Transport.App.Network;
using Transport.App.Polling;
using Transport.App.Recording;
using Transport.Core;
using Transport.Core.Estimating;
using Transport.Core.Feeds;
using Transport.Core.Recording;
using Transport.Core.Tracking;
using Transport.Core.Trips;
using Path = System.IO.Path;

namespace Transport.App.Replay;

public sealed class ModeReport
{
    internal long Total;
    /// <summary>The most at one time. WithoutRoute are known but cannot be drawn.</summary>
    public int Most { get; internal set; }
    /// <summary>The most on the map at one time. Fewer than Most where trains are listed long before they run.</summary>
    public int MostDrawn { get; internal set; }
    public int WithoutRoute { get; internal set; }
    public int Jumps { get; internal set; }
    /// <summary>Must be 0.</summary>
    public int Reversals { get; internal set; }
    public int NewTrips { get; internal set; }
    /// <summary>
    /// For each new answer that says where a vehicle is: how many metres from there it was drawn at that moment. Fewer jumps are only better if this
    /// does not grow. A vehicle that had begun another trip is left out.
    /// </summary>
    public List<double> OffM { get; } = [];
}

/// <summary>
/// Trains without an ID that ended during the recording; those followed to their destination without a broken or ambiguous link; and those
/// with an ambiguous link. The rest were lost on the way.
/// A train first seen in the middle of its route is the second half of a lost one, and is not counted again.
/// </summary>
public readonly record struct LinkReport(int Trains, int Followed, int Ambiguous);

public sealed class ReplayReport
{
    public TimeSpan Length { get; internal set; }
    public int Ticks { get; internal set; }
    public Dictionary<Mode, ModeReport> Modes { get; } = [];
    public Dictionary<string, LinkReport> Lines { get; } = [];
    public Dictionary<string, int> Texts { get; } = [];
    public int Unreadable { get; internal set; }
    public SortedSet<string> NotUsed { get; } = [];
    public TimeSpan SlowestTick { get; internal set; }
    /// <summary>Trips of vehicles on a known route, and those whose destination is a stop of it. The others are offered only as far as they are predicted.</summary>
    public Dictionary<Mode, (int Trips, int Known)> Ends { get; } = [];
    /// <summary>Tube trips left out of direct trips, as their rows may be of two trains with one number.</summary>
    public int Mixed { get; internal set; }
    /// <summary>"9 End": the line and the destination nobody could place, with how many trips had it.</summary>
    public Dictionary<string, int> EndsUnknown { get; } = [];
    /// <summary>How wrong the predicted arrivals were.</summary>
    public EtaErrors Eta { get; } = new();
    /// <summary>How early or late buses were shown passing spots on their way.</summary>
    public PassErrors Passes { get; } = new();
    public double Mean(Mode mode) => (double)Modes[mode].Total / Ticks;
}

/// <summary>
/// Runs a recording through tracking, placing and moving, on the clock of the recording. Without usePositions the measured positions of buses only
/// judge where they are drawn, which shows what the estimate by times is worth.
/// </summary>
public static class Replayer
{
    static readonly TimeSpan Tick = TimeSpan.FromSeconds(5), WithoutNews = TimeSpan.FromSeconds(15), HalfWayAfter = TimeSpan.FromMinutes(1), AllHeard = TimeSpan.FromMinutes(3);
    /// <summary>These say again what "countdown" or "tube" says.</summary>
    static readonly HashSet<string> Doubles = ["unified-bus", "tram", "river-bus", "tube-by-line"];
    static readonly HashSet<string> KeptWords = ["At", "Between", "Approaching", "Left", "Leaving", "Departed", "Near", "North", "South", "East", "West", "Platform", "Sidings", "Depot"];

    sealed record Fetch(DateTimeOffset At, string Source, string? File);
    sealed class Train { public required TrackedVehicle Last; public bool Ambiguous, HalfWay, SetOff; }

    public static ReplayReport Run(string folder, NetworkStore network, bool railOnly = false, bool usePositions = true, TimeSpan? from = null, TimeSpan? length = null)
    {
        var all = (File.ReadLines(Path.Combine(folder, "index.jsonl")).Where(l => l.Length > 0)
            .Select(l => JsonSerializer.Deserialize<Fetch>(l, JsonSerializerOptions.Web)!).OrderBy(f => f.At)).ToList();
        var first = (all.Count > 0 ? all[0].At : default) + (from ?? TimeSpan.Zero);
        var fetches = new Queue<Fetch>(all.Where(f => f.At >= first && (length is null || f.At <= first + length)));
        var report = new ReplayReport();
        if (fetches.Count == 0) return report;
        var (start, end) = (fetches.Peek().At, fetches.Last().At);
        report.Length = end - start;

        string Name(string id) => network.Find(id)?.Name ?? id;
        var (runTimes, roads) = (new RunTimes(), new RoadSpeeds());
        var tracker = new VehicleTracker(network.Routes, runTimes, id => network.Find(id)?.Id ?? id, Name);
        var estimator = new Estimator(runTimes, Name, roads);
        var follower = new GpsFollower(network.Routes, estimator, roads);
        IReadOnlyList<GpsFix> fixes = [];
        var trips = new TripFinder(network.Routes, runTimes, Name);
        var ended = new HashSet<(string, int, string)>();
        var etas = new EtaErrorTracker(MeasuredLines.Has, Name);
        var latest = new Dictionary<string, IReadOnlyList<Prediction>>();
        IReadOnlyDictionary<string, LineStatus> statuses = new Dictionary<string, LineStatus>();
        var shown = new Dictionary<string, Core.Estimating.Path>();
        var routes = new Dictionary<string, string>(); // the one each is shown on
        var drawn = new Dictionary<string, List<Core.Estimating.Path>>(); // the last two minutes, longer than an answer is old
        var asked = new Dictionary<string, DateTimeOffset>();
        var trains = new Dictionary<string, Train>();
        List<Prediction> rows = [];

        // As the live map does: it looks every 5 s, and steps when something new has come, and else every 15 s.
        var (stepped, changed) = (DateTimeOffset.MinValue, false);
        for (var now = start; ; now += Tick)
        {
            var news = false;
            while (fetches.TryPeek(out var fetch) && fetch.At <= now) news |= Read(fetches.Dequeue());
            if (news) rows = latest.Values.SelectMany(r => r).ToList();

            if (!news && !changed && now - stepped < WithoutNews && now < end) continue;
            (stepped, changed) = (now, false);
            var began = System.Diagnostics.Stopwatch.GetTimestamp();
            Step(now);
            var took = System.Diagnostics.Stopwatch.GetElapsedTime(began);
            if (took > report.SlowestTick) report.SlowestTick = took;
            report.Ticks++;
            if (now >= end) return report;
        }

        bool Read(Fetch fetch)
        {
            if (Doubles.Contains(fetch.Source) || (railOnly && fetch.Source is "countdown" or "bods")) return false;
            // "arrdep-mildmay-910GHGHI": one line at one station.
            var station = fetch.Source.Split('-') is ["arrdep", var line, var stop] && network.RoutesOf(line).Any(r => r.Stops.Any(s => s.StopId == stop)) ? line : null;
            if (station is null && fetch.Source is not ("countdown" or "tube" or "dlr" or "status" or "bods")) { report.NotUsed.Add(fetch.Source); return false; }
            if (fetch.File is null) { report.Unreadable++; return false; }
            try
            {
                using var body = new GZipStream(File.OpenRead(Path.Combine(folder, fetch.File)), CompressionMode.Decompress);
                if (fetch.Source == "status") { statuses = LineStatusParser.Parse(body); return false; }
                if (fetch.Source == "bods") { fixes = BodsParser.Parse(body).Fixes; changed = true; return false; }
                var result = station is not null ? ArrivalDeparturesParser.Parse(body, station, fetch.At) : fetch.Source == "countdown" ? CountdownParser.Parse(body) : UnifiedArrivalsParser.Parse(body);
                if (result is { Rows.Count: 0, Skipped: > 0 }) { report.Unreadable++; return false; }
                foreach (var text in result.Rows.Select(r => r.LocationText).OfType<string>()) report.Texts[Form(text)] = report.Texts.GetValueOrDefault(Form(text)) + 1;
                latest[fetch.Source] = station is null ? result.Rows : StationRows.Tidy(result.Rows, network);
                return true;
            }
            // A broken answer, or a file that made room for newer ones.
            catch (Exception e) when (e is JsonException or FormatException or InvalidDataException or IOException or System.Xml.XmlException) { report.Unreadable++; return false; }
        }

        void Step(DateTimeOffset now)
        {
            var vehicles = tracker.Update(rows, statuses, now);
            foreach (var mode in vehicles.GroupBy(v => v.Ahead[0].Mode))
            {
                var counts = Of(mode.Key);
                var withRoute = mode.Count(v => v.Route is not null);
                counts.Total += withRoute;
                counts.Most = Math.Max(counts.Most, withRoute);
                counts.WithoutRoute = Math.Max(counts.WithoutRoute, mode.Count() - withRoute);
            }
            foreach (var vehicle in vehicles)
            {
                var last = vehicle.Ahead[^1];
                if ((vehicle.Route is null && !vehicle.Mixed) || !ended.Add((vehicle.Key, vehicle.Trip, last.DestinationId ?? last.DestinationName))) continue;
                var (known, counted) = (trips.EndIsKnown(vehicle), report.Ends.GetValueOrDefault(last.Mode));
                report.Ends[last.Mode] = (counted.Trips + 1, counted.Known + (known ? 1 : 0));
                var name = $"{last.LineName} {last.DestinationName}";
                if (vehicle.Mixed) report.Mixed++;
                if (!known) report.EndsUnknown[name] = report.EndsUnknown.GetValueOrDefault(name) + 1;
            }
            var measured = follower.Follow(vehicles, fixes, now);
            foreach (var visit in etas.Observe(vehicles, now, measured)) report.Eta.Add(visit);
            foreach (var vehicle in measured)
                if (usePositions) Move(vehicle, vehicle.Gps, now);
                else if (vehicle.Ahead.Count > 0) Move(vehicle with { Gps = null }, vehicle.Gps, now);
            foreach (var mode in measured.Where(v => v.Route is not null && shown.ContainsKey(v.Key)).CountBy(v => v.Route!.Mode)) Of(mode.Key).MostDrawn = Math.Max(Of(mode.Key).MostDrawn, mode.Value);

            var keys = measured.Select(v => v.Key).ToHashSet();
            foreach (var gone in shown.Keys.Where(k => !keys.Contains(k)).ToList()) { routes.Remove(gone); shown.Remove(gone); drawn.Remove(gone); asked.Remove(gone); }
            foreach (var vehicle in vehicles.Where(v => v.Link != LinkQuality.ById))
            {
                if (!trains.TryGetValue(vehicle.Key, out var train)) trains.Add(vehicle.Key, train = new() { Last = vehicle, HalfWay = now - start >= HalfWayAfter && vehicle.Calls is [> 1, ..] });
                train.Last = vehicle;
                train.Ambiguous |= vehicle.Link == LinkQuality.Ambiguous;
                train.SetOff |= vehicle.Ahead.Count > 1 || vehicle.Calls is not [0, ..];
            }
            foreach (var (key, train) in trains.Where(t => !keys.Contains(t.Key)).ToList())
            {
                trains.Remove(key);
                // A row at the first stop alone that goes again was never a train on its way: Tower Gateway's platform 1 says "1 min" all day.
                if (train.HalfWay || !train.SetOff) continue;
                // Stations that are asked one by one take a minute to have all answered, and until then one train is several pieces.
                if (now - start < AllHeard && train.Last.Ahead[0].Mode is Mode.Overground or Mode.Elizabeth) continue;
                var last = train.Last.Ahead;
                // The DLR lists no arrival at most of its ends, so the stop before the end is as far as a train can be followed.
                var arrived = last.Count == 1 && (last[0].DestinationId == last[0].StopId || train.Last is { Route: { } route } && train.Last.Calls[0] >= route.Stops.Count - (last[0].Mode == Mode.Dlr ? 2 : 1));
                var line = report.Lines.GetValueOrDefault(last[0].LineId);
                report.Lines[last[0].LineId] = new(line.Trains + 1, line.Followed + (arrived && !train.Ambiguous ? 1 : 0), line.Ambiguous + (train.Ambiguous ? 1 : 0));
            }
        }

        void Move(TrackedVehicle vehicle, GpsPlace? gps, DateTimeOffset now)
        {
            if (estimator.PlanOf(vehicle) is not { } plan) return;
            var before = routes.GetValueOrDefault(vehicle.Key) == vehicle.Route!.Id ? shown.GetValueOrDefault(vehicle.Key) : null;
            if (!shown.ContainsKey(vehicle.Key) && Estimator.NotOutYet(vehicle, plan, now)) return;
            var next = Motion.Next(before, vehicle.Key, vehicle.Trip, plan.Place(now), plan.At, now, vehicle.Route.Mode);
            if (next is null) { shown.Remove(vehicle.Key); drawn.Remove(vehicle.Key); return; }
            if (before is null && shown.ContainsKey(vehicle.Key)) Of(vehicle.Route.Mode).NewTrips++;
            (shown[vehicle.Key], routes[vehicle.Key]) = (next, vehicle.Route.Id);
            if (vehicle.Route.Mode == Mode.Bus) report.Passes.Observe(vehicle.Key, vehicle.Route.Id, next, now, gps is { OffRoute: null } ? (gps.At, gps.DistanceM) : null);
            var counts = Of(vehicle.Route.Mode);
            // Where the newest answer or position says it was, and when.
            (DateTimeOffset At, double DistanceM)? said = gps is { OffRoute: null } ? (gps.At, gps.DistanceM) : plan.Method == Method.LocationText ? (vehicle.AsOf, plan.At(vehicle.AsOf)) : null;
            if (said is { } there)
            {
                if (!drawn.TryGetValue(vehicle.Key, out var paths)) drawn.Add(vehicle.Key, paths = []);
                if (asked.GetValueOrDefault(vehicle.Key) < there.At && paths.FindLast(p => p.From <= there.At) is { } then && then.Trip == next.Trip) counts.OffM.Add(Math.Abs(then.At(there.At) - there.DistanceM));
                asked[vehicle.Key] = there.At;
                paths.RemoveAll(p => p.From < now - TimeSpan.FromMinutes(2));
                paths.Add(next);
            }
            if (next.Jumped) counts.Jumps++;
            if (before is not null && before.Trip != next.Trip) counts.NewTrips++;
            else if (before is not null && !next.Jumped && next.Points[0].DistanceM < before.At(now) - 0.1) counts.Reversals++;
            for (var i = 1; i < next.Points.Count; i++) if (next.Points[i].DistanceM < next.Points[i - 1].DistanceM - 0.1) { counts.Reversals++; break; }
        }

        ModeReport Of(Mode mode) => report.Modes.TryGetValue(mode, out var counts) ? counts : report.Modes[mode] = new();
    }

    /// <summary>"Between Brixton and Stockwell" is of the form "Between * and *".</summary>
    static string Form(string text)
    {
        var form = new List<string>();
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var kept = KeptWords.Contains(word) || word.All(char.IsAsciiLetterLower) ? word : "*";
            if (kept != "*" || form is not [.., "*"]) form.Add(kept);
        }
        return string.Join(' ', form);
    }
}
