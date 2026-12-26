using Transport.Core.Feeds;
using Transport.Core.Network;
using Transport.Core.Tracking;

namespace Transport.Core.Recording;

/// <summary>How an arrival was seen. PassedEarly: the stop went from the list over a minute before its time while the later ones stayed; a skipped stop looks the same. Gps: a bus was measured before the stop and then at or past it.</summary>
public enum ArrivalEvidence { Gps, AtPlatform, PredictionRanOut, PassedEarly }

/// <summary>Vanished: the whole vehicle was gone while still well away from the stop. Unsure: it came while no answers did, its link was ambiguous, or it was measured short of the stop after the list had dropped it.</summary>
public enum EtaOutcome { Measured, Vanished, Unsure }

/// <summary>
/// What was last said about one arrival before it was less than 10, 5 or 2 minutes away. LeadSec: how far away it was said to be. ErrorSec is above 0 when it came later than said.
/// UncertaintySec: the time between the two answers, or measured positions, around the arrival; it came somewhere in between. The middle is taken, or with positions the moment it was there at a steady speed.
/// </summary>
public record EtaSample(Mode Mode, string LineId, string StopId, int MinutesOut, int LeadSec, int ErrorSec, int UncertaintySec, ArrivalEvidence Evidence)
{
    /// <summary>
    /// Whether who left when "leave in N min" ran out got there after it came. Null when even someone at the entrance would not be told "leave in".
    /// It leaves a little after it comes, so this counts slightly too many.
    /// </summary>
    public bool? Missed(int marginMin) => Missed(Mode, LeadSec / 60, SpareSec, marginMin);

    /// <summary>The time to spare without any margin. The verdict rounds the minutes down, which gives some.</summary>
    public int SpareSec => ErrorSec + LeadSec % 60;

    internal static bool? Missed(Mode mode, int leadMin, int spareSec, int marginMin) => leadMin - AccessMin(mode) - marginMin < 1 ? null : spareSec + marginMin * 60 < 0;

    /// <summary>Minutes from the street to where it leaves. The same as ACCESS_MIN in web/src/verdict.ts.</summary>
    static int AccessMin(Mode mode) => mode switch { Mode.Bus => 0, Mode.Tram or Mode.RiverBus => 1, _ => 3 };
}

/// <summary>One vehicle that was expected at one stop. Samples only when Measured.</summary>
public record EtaVisit(Mode Mode, string LineId, EtaOutcome Outcome, IReadOnlyList<EtaSample> Samples);

/// <summary>
/// Compares predicted arrivals with when the vehicles came. measures says which lines to follow; nameOf gives the name of a stop.
/// The first stops of a bus's next trip are seen late, as the vehicle tracker holds that trip back until this one ends. Not safe for use from two threads at once.
/// </summary>
public sealed class EtaErrorTracker(Func<Mode, string, bool> measures, Func<string, string>? nameOf = null)
{
    static readonly int[] MinutesOut = [10, 5, 2];
    /// <summary>OneAnswer: how far apart the times on the rows of one answer can be, where each row has its own. Settled: a row left out for this long does not come back.</summary>
    static readonly TimeSpan OneAnswer = TimeSpan.FromSeconds(20), Settled = TimeSpan.FromSeconds(90), NearlyDue = TimeSpan.FromSeconds(60), LongestGap = TimeSpan.FromMinutes(2),
        AtPlatformWithin = TimeSpan.FromSeconds(30), GivenUp = TimeSpan.FromMinutes(30),
        Farthest = TimeSpan.FromMinutes(12), PositionLasts = LongestGap + TimeSpan.FromSeconds(40), KeptSaid = TimeSpan.FromMinutes(5);
    /// <summary>AtStopM: a bus this near before a stop is at it. GoesBackM: more than this back is another trip. FastestMps, with LeapM for how exact a position is: farther on than that is another part of the route.</summary>
    const double AtStopM = 30, GoesBackM = 100, FastestMps = 30, LeapM = 200;

    /// <summary>The newest measured position of a bus, and the one before it on the same trip.</summary>
    sealed record Trail(Route Route, GpsPlace Newest, GpsPlace? Before);

    sealed class Visit(Prediction row)
    {
        public Prediction Last = row;
        /// <summary>For each distance what was said before it came within that, the newest last. Several, as positions tell later that it had come already.</summary>
        public readonly List<Prediction>[] Said = [.. MinutesOut.Select(_ => new List<Prediction>())];
        /// <summary>Which distances it has come within since: what was said before that stands.</summary>
        public readonly bool[] Within = new bool[MinutesOut.Length];
        public DateTimeOffset? GoneAt;
        /// <summary>When it was last measured with the stop still ahead.</summary>
        public DateTimeOffset? ShortAt;
        /// <summary>The stops listed after this one.</summary>
        public IReadOnlyList<string> Later = [];
        /// <summary>Done: measured at the platform already, and waiting for it to leave.</summary>
        public bool Ambiguous, Done;
        /// <summary>Gone from the list while the vehicle goes on to a later stop.</summary>
        public bool Passed;
    }

    readonly Func<string, string> nameOf = nameOf ?? (id => id);
    readonly Dictionary<(string Key, string Line, string? Direction, string Stop), Visit> visits = [];
    readonly Dictionary<string, Trail> trails = [];

    /// <summary>Takes the vehicles of each step, also when nothing is new, and in measured those with a position. Returns the visits that ended.</summary>
    public IReadOnlyList<EtaVisit> Observe(IReadOnlyList<TrackedVehicle> vehicles, DateTimeOffset now, IReadOnlyList<TrackedVehicle>? measured = null)
    {
        var ended = new List<EtaVisit>();
        var newest = new Dictionary<(Mode, string), DateTimeOffset>();
        var ahead = new Dictionary<(string, string, string?), HashSet<string>>();
        foreach (var vehicle in vehicles)
        {
            var feed = FeedOf(vehicle.Ahead[0]);
            if (!newest.TryGetValue(feed, out var at) || vehicle.AsOf > at) newest[feed] = vehicle.AsOf;
            if (measures(vehicle.Ahead[0].Mode, vehicle.Ahead[0].LineId)) ahead[(vehicle.Key, vehicle.Ahead[0].LineId, DirectionOf(vehicle))] = See(vehicle, ended);
        }

        Follow(measured ?? [], now);
        foreach (var (key, visit) in visits.ToList())
        {
            var trail = visit.Done ? null : trails.GetValueOrDefault(key.Key);
            var stopM = trail is not null && trail.Route.LineId == key.Line && trail.Route.Direction == key.Direction ? PlaceOf(trail.Route, key.Stop) : null;
            if (stopM is { } metres && CameBy(trail!, metres) is { } came && visit.Said.Any(s => s.Any(r => r.AsOf <= came)))
            {
                End(key, visit, came, ArrivalEvidence.Gps, ended, trail!.Newest.At - trail.Before!.At);
                visits.Add(key, visit);
                visit.Done = true;
            }
            var isShort = !visit.Done && stopM is { } stop && trail!.Newest.DistanceM < stop - AtStopM;
            if (isShort) visit.ShortAt = trail!.Newest.At;

            if (newest.TryGetValue(FeedOf(visit.Last), out var at) && at - visit.Last.AsOf > OneAnswerOf(visit.Last))
            {
                visit.GoneAt ??= at;
                visit.Passed |= ahead.TryGetValue((key.Key, key.Line, key.Direction), out var stops) && visit.Later.Any(stops.Contains);
                // Dropped by the list, but still on its way. Positions reach us up to some 40 s late.
                if (isShort && now - trail!.Newest.At < PositionLasts && now - visit.Last.AsOf <= GivenUp) continue;
                if (at - visit.GoneAt >= Settled) End(key, visit, visit.GoneAt.Value, ArrivalEvidence.PredictionRanOut, ended);
            }
            else if (now - visit.Last.AsOf > GivenUp) End(key, visit, now, ArrivalEvidence.PredictionRanOut, ended);
        }
        return ended;
    }

    void Follow(IReadOnlyList<TrackedVehicle> measured, DateTimeOffset now)
    {
        foreach (var vehicle in measured)
        {
            if (vehicle is not { Gps: { } gps, Route: { } route } || !measures(route.Mode, route.LineId)) continue;
            // Off its route it may miss stops.
            if (gps.OffRoute is not null) { trails.Remove(vehicle.Key); continue; }
            var last = trails.GetValueOrDefault(vehicle.Key);
            if (last is not null && gps.At <= last.Newest.At) continue;
            var gained = gps.DistanceM - last?.Newest.DistanceM;
            var goesOn = last is not null && last.Route.Id == route.Id && gained >= -GoesBackM && gained <= FastestMps * (gps.At - last.Newest.At).TotalSeconds + LeapM;
            trails[vehicle.Key] = new(route, gps, goesOn ? last!.Newest : null);
        }
        foreach (var old in trails.Where(t => now - t.Value.Newest.At > GivenUp).Select(t => t.Key).ToList()) trails.Remove(old);
    }

    /// <summary>Null when the route does not stop there, or does twice.</summary>
    static double? PlaceOf(Route route, string stopId) => route.Stops.Where(s => s.StopId == stopId).Take(2).ToList() is [var only] ? only.DistanceM : null;

    /// <summary>When it got to the stop, if that was between its last two positions.</summary>
    static DateTimeOffset? CameBy(Trail trail, double stopM)
    {
        if (trail.Before is not { } from || trail.Newest is not { } to || from.DistanceM >= stopM - AtStopM || to.DistanceM < stopM - AtStopM || to.At - from.At > LongestGap) return null;
        return from.At + (to.At - from.At) * ((Math.Min(stopM, to.DistanceM) - from.DistanceM) / (to.DistanceM - from.DistanceM));
    }

    /// <summary>Buses come in one answer. The lines of a rail answer can differ in age.</summary>
    static (Mode, string) FeedOf(Prediction row) => (row.Mode, row.Mode == Mode.Bus ? "" : row.LineId);

    /// <summary>
    /// How much newer an answer must be to be another one. Countdown gives one time for the whole answer, so any newer time is the next answer: asked
    /// every 15 s, the first without a row was passed over while this was 20 s for all, and the arrival noted 7 s late and known to 30 s.
    /// </summary>
    static TimeSpan OneAnswerOf(Prediction row) => row.Source == "countdown" ? TimeSpan.Zero : OneAnswer;

    static string? DirectionOf(TrackedVehicle vehicle) => vehicle.Route?.Direction ?? vehicle.Ahead[0].Direction;

    /// <summary>Returns the stops in its latest answer.</summary>
    HashSet<string> See(TrackedVehicle vehicle, List<EtaVisit> ended)
    {
        // The tracker puts back rows that the feed left out: those are older.
        var fresh = vehicle.Ahead.Where(r => vehicle.AsOf - r.AsOf <= OneAnswerOf(r)).ToList();
        var direction = DirectionOf(vehicle);
        var last = vehicle.Route is { } route && vehicle.Calls.Count > 0 && vehicle.Calls[^1] == route.Stops.Count - 1 ? vehicle.Ahead[^1] : null;
        foreach (var calls in fresh.GroupBy(r => r.StopId))
        {
            var row = calls.First();
            if (row == last || row.DestinationId == row.StopId) continue; // nobody gets on there
            var key = (vehicle.Key, row.LineId, direction, row.StopId);
            // Listed twice, on a loop: which call is which cannot be told once one is gone.
            if (calls.Count() > 1) { visits.Remove(key); continue; }
            if (!visits.TryGetValue(key, out var visit)) visits.Add(key, visit = new(row));
            else if (row.AsOf <= visit.Last.AsOf) continue;

            visit.Ambiguous |= vehicle.Link == LinkQuality.Ambiguous;
            if (!visit.Done && AtPlatform(row, isNext: row == fresh[0]))
            {
                End(key, visit, row.AsOf, ArrivalEvidence.AtPlatform, ended);
                visits.Add(key, visit);
                visit.Done = true;
            }
            var before = visit.Last;
            (visit.Last, visit.GoneAt, visit.Passed) = (row, null, false);
            visit.Later = fresh.SkipWhile(r => r != row).Skip(1).Select(r => r.StopId).ToList();
            for (var i = 0; i < MinutesOut.Length; i++)
            {
                if (visit.Within[i]) continue;
                var lead = row.Expected - row.AsOf;
                if (lead > Farthest) visit.Said[i].Clear();
                else if (lead >= TimeSpan.FromMinutes(MinutesOut[i]))
                {
                    visit.Said[i].RemoveAll(s => row.AsOf - s.AsOf > KeptSaid);
                    visit.Said[i].Add(row);
                }
                else
                {
                    visit.Within[i] = true;
                    if (row.AsOf - before.AsOf > LongestGap) visit.Said[i].Clear(); // by then the verdict was "not sure"
                }
            }
        }
        return fresh.Select(r => r.StopId).ToHashSet();
    }

    /// <summary>"At Platform" names no stop. It is the next one, unless that is still some way off.</summary>
    bool AtPlatform(Prediction row, bool isNext) => row.LocationText is { } text && LocationText.Parse(text, _ => false) is LocationText.At at
        && (at.Stop is null ? isNext && row.Expected - row.AsOf <= AtPlatformWithin : PlaceName.Plain(at.Stop) == PlaceName.Plain(nameOf(row.StopId)));

    void End((string, string, string?, string) key, Visit visit, DateTimeOffset seenAt, ArrivalEvidence evidence, List<EtaVisit> ended, TimeSpan? betweenPositions = null)
    {
        visits.Remove(key);
        // With positions seenAt is when it came, which may be before the last answer.
        var before = visit.Said.Select(s => s.LastOrDefault(r => betweenPositions is null || r.AsOf <= seenAt)).ToList();
        if (visit.Done || before.All(s => s is null)) return;
        var last = visit.Last;
        // A bus may be measured at the stop long after the list dropped it: then only the answers up to there count.
        var silence = (betweenPositions is not null && visit.GoneAt is { } gone && gone < seenAt ? gone : seenAt) - last.AsOf;
        var gap = betweenPositions ?? silence;
        var early = evidence == ArrivalEvidence.PredictionRanOut && last.Expected > seenAt + NearlyDue;
        if (early && visit.Passed) evidence = ArrivalEvidence.PassedEarly;
        var vanished = early && !visit.Passed;
        var notYet = evidence is ArrivalEvidence.PredictionRanOut or ArrivalEvidence.PassedEarly && visit.ShortAt > visit.GoneAt;
        var outcome = visit.Ambiguous || silence > LongestGap ? EtaOutcome.Unsure : vanished ? EtaOutcome.Vanished : notYet ? EtaOutcome.Unsure : EtaOutcome.Measured;
        var came = betweenPositions is null ? last.AsOf + gap / 2 : seenAt;
        // When it leapt over two distances at once, the same words count once, for the farther.
        var said = MinutesOut.Zip(before).Where(s => s.Second is not null).DistinctBy(s => s.Second);
        ended.Add(new(last.Mode, last.LineId, outcome, outcome != EtaOutcome.Measured ? [] : said.Select(s =>
            new EtaSample(last.Mode, last.LineId, last.StopId, s.First, Sec(s.Second!.Expected - s.Second.AsOf), Sec(came - s.Second.Expected), Sec(gap), evidence)).ToList()));

        static int Sec(TimeSpan time) => (int)Math.Round(time.TotalSeconds);
    }
}
