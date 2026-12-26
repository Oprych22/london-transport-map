using System.Globalization;
using System.Text;
using System.Text.Json;
using Transport.Core.Feeds;
using Transport.Core.Tracking;

namespace Transport.Core.Recording;

/// <summary>One line of a recording's index. Status 0: no answer.</summary>
public record Fetch(DateTimeOffset At, string Source, int Status, long? CompressedBytes, long? Bytes, long Ms, string? File);

/// <summary>Passed is null when the recording cannot settle it: Measured is then empty (no data) or says what there was. Otherwise says what follows from a fail.</summary>
public record Check(int Number, string Name, bool? Passed, string Measured, string Otherwise);

public readonly record struct Overlap(int Pairs, int Both, int OnlyFirst, int OnlySecond);

public sealed class SourceReport
{
    DateTimeOffset? answered;
    public int Fetches { get; private set; }
    public int Failed { get; private set; }
    /// <summary>Between two answers.</summary>
    public TimeSpan LongestGap { get; private set; }
    /// <summary>The same, and a feed that has died is counted up to the end.</summary>
    public TimeSpan LongestGapUntil(DateTimeOffset end) => answered is { } last && end - last > LongestGap ? end - last : LongestGap;
    public Spread Ms { get; } = new();
    /// <summary>Compressed.</summary>
    public Spread Kb { get; } = new();

    internal void Add(Fetch fetch)
    {
        Fetches++;
        Ms.Add(fetch.Ms);
        if (fetch.File is null) { Failed++; return; }
        if (fetch.CompressedBytes is { } bytes) Kb.Add(bytes / 1000);
        if (answered is { } last && fetch.At - last > LongestGap) LongestGap = fetch.At - last;
        answered = fetch.At;
    }
}

public sealed class TextReport
{
    public long Rows { get; internal set; }
    public long WithText { get; internal set; }
    public long Understood { get; internal set; }
    /// <summary>In a siding or depot. Not in Rows: the map does not draw them.</summary>
    public long OffTheLine { get; internal set; }
    public Dictionary<string, int> NotUnderstood { get; } = [];
}

/// <summary>
/// Measures a recording against the six checks of the plan (A2). Give it the fetches in order of time, and the answers read.
/// Stations are the station ids of each mode; stationOf turns a platform's id into its station's.
/// </summary>
public sealed class FeedReport(IReadOnlyDictionary<Mode, IReadOnlySet<string>> stations, Func<string, string> stationOf, Func<string, bool> isStation, Func<string, string>? nameOf = null)
{
    static readonly TimeZoneInfo London = TimeZoneInfo.FindSystemTimeZoneById("Europe/London");
    /// <summary>The sources the map is drawn from. Trams and river buses are in countdown.</summary>
    static readonly string[] MapSources = ["countdown", "tube", "dlr"];
    static readonly TimeSpan Soon = TimeSpan.FromMinutes(15), LateBy = TimeSpan.FromMinutes(30);
    const long NoAnswerMs = 60_000;

    readonly Spread peakMs = new(), peakKb = new();
    readonly Dictionary<(string Source, Mode Mode), Dictionary<string, int>> missing = [];
    readonly SortedDictionary<(string Line, string Status), int> disrupted = [];
    int peakFailed, statusAnswers, gpsPairs, tubeAnswers;
    double lowestTubePair = double.PositiveInfinity;
    DateTimeOffset? first, last;

    public SortedDictionary<string, SourceReport> Sources { get; } = new(StringComparer.Ordinal);
    /// <summary>Seconds from when the feed said it to when we asked, one for each row.</summary>
    public SortedDictionary<string, Spread> Ages { get; } = new(StringComparer.Ordinal);
    public Dictionary<(string Source, Mode Mode), (long Rows, long Without)> WithoutVehicle { get; } = [];
    /// <summary>Of each answer by day (07:00 to 19:00), the percentage of the mode's stations that have a row.</summary>
    public Dictionary<(string Source, Mode Mode), Spread> Stations { get; } = [];
    public TextReport Texts { get; } = new();
    /// <summary>By Tube train number: the answers it is in, and those in which it is more than one train of a line.</summary>
    public Dictionary<string, (int Seen, int Shared)> Numbers { get; } = [];
    public Overlap BusFeeds { get; private set; }
    public int TubePairs { get; private set; }
    public long TubeByMode { get; private set; }
    public long TubeByLine { get; private set; }
    public int GpsPlates { get; private set; }
    public int GpsMatched { get; private set; }
    /// <summary>Of the matched plates only: BODS also keeps parked buses.</summary>
    public Spread GpsAges { get; } = new();
    public Spread TimingSourceAges { get; } = new();
    /// <summary>Trains due within 15 minutes, and those of them with a live time.</summary>
    public SortedDictionary<string, (int Due, int Live)> LiveTimes { get; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, int> Statuses { get; } = new(StringComparer.Ordinal);
    /// <summary>Trains whose times have all passed, not Delayed ones without a live time: those are still due.</summary>
    public int LeftOutAsPast { get; private set; }
    public int Skipped { get; private set; }
    public SortedDictionary<string, int> Unreadable { get; } = new(StringComparer.Ordinal);

    /// <summary>"arrdep-mildmay-910GHGHI" is one of the many stations of a line. By itself it has a few trains only, so a line's stations count as one source.</summary>
    public static string ByLine(string source) => source.Split('-') is ["arrdep", var line, ['9', ..]] ? $"arrdep-{line}" : source;

    public void Fetched(Fetch fetch)
    {
        fetch = fetch with { Source = ByLine(fetch.Source) };
        if (!Sources.TryGetValue(fetch.Source, out var source)) Sources.Add(fetch.Source, source = new());
        source.Add(fetch);
        (first, last) = (first ?? fetch.At, fetch.At);
        if (fetch.Source.StartsWith("arrdep-", StringComparison.Ordinal)) LiveTimes.TryAdd(fetch.Source, default);
        var local = TimeZoneInfo.ConvertTime(fetch.At, London);
        if (fetch.Source != "countdown" || local.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || local.Hour is not ((>= 7 and < 10) or (>= 16 and < 19))) return;
        // A quick refusal is no answer either.
        if (fetch.File is null) peakFailed++;
        peakMs.Add(fetch.File is null ? Math.Max(fetch.Ms, NoAnswerMs) : fetch.Ms);
        if (fetch.CompressedBytes is { } bytes) peakKb.Add(bytes / 1000);
    }

    /// <summary>One answer with predictions, of any source.</summary>
    public void Arrivals(string source, DateTimeOffset at, ParseResult answer)
    {
        Skipped += answer.Skipped;
        if (!Ages.TryGetValue(source, out var ages)) Ages.Add(source, ages = new());
        foreach (var said in answer.Rows.CountBy(r => (long)(at - r.AsOf).TotalSeconds)) ages.Add(said.Key, said.Value);
        foreach (var mode in answer.Rows.GroupBy(r => r.Mode))
        {
            var (rows, without) = WithoutVehicle.GetValueOrDefault((source, mode.Key));
            WithoutVehicle[(source, mode.Key)] = (rows + mode.Count(), without + mode.Count(r => r.VehicleId is null));
        }
        if (TimeZoneInfo.ConvertTime(at, London).Hour is >= 7 and < 19)
            foreach (var mode in ModesOf(source))
                if (stations.GetValueOrDefault(mode) is { Count: > 0 } all)
                {
                    if (!Stations.TryGetValue((source, mode), out var share)) Stations.Add((source, mode), share = new());
                    var served = answer.Rows.Where(r => r.Mode == mode).Select(r => stationOf(r.StopId)).ToHashSet();
                    share.Add(100L * all.Count(served.Contains) / all.Count);
                    if (!missing.TryGetValue((source, mode), out var absent)) missing.Add((source, mode), absent = []);
                    foreach (var station in all.Where(id => !served.Contains(id))) absent[station] = absent.GetValueOrDefault(station) + 1;
                }
        if (source == "tube") Tube(answer.Rows);
    }

    static Mode[] ModesOf(string source) => source switch
    {
        "countdown" => [Mode.Tram, Mode.RiverBus],
        "tube" => [Mode.Tube],
        "dlr" => [Mode.Dlr],
        "tram" => [Mode.Tram],
        "river-bus" => [Mode.RiverBus],
        _ => [],
    };

    void Tube(IReadOnlyList<Prediction> rows)
    {
        tubeAnswers++;
        foreach (var row in rows)
        {
            if (VehicleTracker.OffTheLine(row.LocationText)) { Texts.OffTheLine++; continue; }
            Texts.Rows++;
            if (row.LocationText is not { } text) continue;
            Texts.WithText++;
            if (Understood(text)) Texts.Understood++;
            else Texts.NotUnderstood[text] = Texts.NotUnderstood.GetValueOrDefault(text) + 1;
        }
        foreach (var number in rows.Where(r => r.VehicleId is not null).GroupBy(r => r.VehicleId!))
        {
            var shared = number.GroupBy(r => r.LineId).Any(line =>
                line.Where(r => r.Platform is not null).GroupBy(r => (r.StopId, r.Platform)).Any(g => g.Count() > 1)
                || line.Select(r => r.DestinationId).OfType<string>().Distinct().Count() > 1);
            var (seen, times) = Numbers.GetValueOrDefault(number.Key);
            Numbers[number.Key] = (seen + 1, times + (shared ? 1 : 0));
        }
    }

    bool Understood(string text) => LocationText.Parse(text, isStation) switch
    {
        LocationText.At at => at.Stop is null || isStation(at.Stop),
        LocationText.Between => true,
        LocationText.Approaching next => isStation(next.Stop),
        LocationText.Left left => isStation(left.Stop),
        _ => false,
    };

    /// <summary>Countdown and TfL's Unified API, asked at about the same time.</summary>
    public void Buses(ParseResult countdown, ParseResult unified)
    {
        var (first, second) = (Plates(countdown), Plates(unified));
        var both = first.Count(second.Contains);
        BusFeeds = new(BusFeeds.Pairs + 1, BusFeeds.Both + both, BusFeeds.OnlyFirst + first.Count - both, BusFeeds.OnlySecond + second.Count - both);
    }

    /// <summary>Countdown and BODS, asked at about the same time. At is when BODS was asked.</summary>
    public void Gps(DateTimeOffset at, ParseResult countdown, IReadOnlyList<GpsFix> fixes)
    {
        gpsPairs++;
        var newest = fixes.Where(f => f.Plate is not null).GroupBy(f => f.Plate!).ToDictionary(g => g.Key, g => g.Max(f => f.RecordedAt));
        foreach (var plate in Plates(countdown))
        {
            GpsPlates++;
            if (!newest.TryGetValue(plate, out var recorded)) continue;
            GpsMatched++;
            GpsAges.Add((long)(at - recorded).TotalSeconds);
        }
    }

    static HashSet<string> Plates(ParseResult answer) => answer.Rows.Where(r => r.Mode == Mode.Bus && r.Registration is not null).Select(r => GpsFix.PlainPlate(r.Registration!)).ToHashSet();

    /// <summary>The Tube asked by mode and by line at about the same time.</summary>
    public void TubeTwice(ParseResult byMode, ParseResult byLine)
    {
        TubePairs++;
        TubeByMode += byMode.Rows.Count;
        TubeByLine += byLine.Rows.Count;
        if (Share(byMode.Rows.Count, byLine.Rows.Count) is { } share) lowestTubePair = Math.Min(lowestTubePair, share);
    }

    /// <summary>One answer with the status of the lines. A closed line has no trains, and that is not the feed's fault.</summary>
    public void LineStatuses(IReadOnlyDictionary<string, LineStatus> lines)
    {
        statusAnswers++;
        foreach (var line in lines.Values.Where(l => l.Severities.Any(s => s != 10)))
            disrupted[(line.LineId, line.Description)] = disrupted.GetValueOrDefault((line.LineId, line.Description)) + 1;
    }

    /// <summary>One answer of TfL's ArrivalDepartures.</summary>
    public void Departures(string source, DateTimeOffset at, Stream body)
    {
        source = ByLine(source);
        using var json = JsonDocument.Parse(body);
        var (due, live) = LiveTimes.GetValueOrDefault(source);
        foreach (var row in json.RootElement.EnumerateArray())
        {
            var status = row.TryGetProperty("departureStatus", out var said) && said.ValueKind == JsonValueKind.String ? said.GetString()! : "(none)";
            Statuses[status] = Statuses.GetValueOrDefault(status) + 1;
            if (status is "Cancelled" or "NotStoppingAtStation") continue;
            (DateTimeOffset? Live, DateTimeOffset? Planned) arrival = (Time(row, "estimatedTimeOfArrival"), Time(row, "scheduledTimeOfArrival")),
                departure = (Time(row, "estimatedTimeOfDeparture"), Time(row, "scheduledTimeOfDeparture"));
            // A train that has arrived is still one to catch until it leaves.
            var next = (arrival.Live ?? arrival.Planned) >= at ? arrival : departure;
            if ((next.Live ?? next.Planned) is not { } time || time < at)
            {
                var planned = departure.Planned ?? arrival.Planned;
                var late = status == "Delayed" && arrival.Live is null && departure.Live is null && planned >= at - LateBy;
                if (late) due++;
                else if ((arrival.Live ?? planned ?? departure.Live) is not null) LeftOutAsPast++;
                continue;
            }
            if (time > at + Soon) continue;
            due++;
            if (next.Live is not null) live++;
        }
        LiveTimes[source] = (due, live);
    }

    /// <summary>The bus rows of TfL's Unified API have a field timing.source. These are the ages it gives, to see whether it is the age of the row.</summary>
    public static Spread TimingSource(DateTimeOffset at, Stream body)
    {
        var ages = new Spread();
        foreach (var row in JsonSerializer.DeserializeAsyncEnumerable<JsonElement>(body).ToBlockingEnumerable())
            if (row.TryGetProperty("timing", out var timing) && Time(timing, "source") is { } source) ages.Add((long)(at - source).TotalSeconds);
        return ages;
    }

    /// <summary>TfL writes year 1 for "not known".</summary>
    static DateTimeOffset? Time(JsonElement row, string field) =>
        row.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String && value.TryGetDateTimeOffset(out var time) && time.Year > 1 ? time : null;

    public IReadOnlyList<Check> Checks()
    {
        var matched = Share(GpsMatched, GpsPlates);
        var ages = MapSources.Select(s => (Source: s, Age: Ages.GetValueOrDefault(s)?.At(0.99))).ToList();
        var oldest = ages.Max(a => a.Age);
        var understood = Share(Texts.Understood, Texts.Rows);
        var live = LiveTimes.Select(s => (s.Key, Share: Share(s.Value.Live, s.Value.Due))).ToList();
        return
        [
            new(1, "Bus GPS in BODS", matched is null ? null : Settled(matched >= 80 && GpsAges.At(0.95) < 120, "countdown", "bods"),
                matched is null ? "" : $"{Percent(matched)} of {GpsPlates} plates in {gpsPairs} answers, position age p95 {GpsAges.At(0.95)} s", "Buses use method C, no error figure; A12 is dropped, and A14 has no bus figures"),
            StationCheck("DLR arrivals", "dlr", Mode.Dlr),
            StationCheck("Tram arrivals", "countdown", Mode.Tram),
            new(3, "Bus response at peak", peakMs.Count == 0 ? null : peakMs.At(0.95) < 10_000 && peakKb.At(0.95) < 10_000,
                peakMs.Count == 0 ? "" : $"p95 {peakMs.At(0.95)} ms and {peakKb.At(0.95)?.ToString(CultureInfo.InvariantCulture) ?? "-"} KB; {peakFailed} of {peakMs.Count} failed (each counted as {NoAnswerMs} ms)", "Poll once a minute"),
            new(4, "Tube location text", understood is null ? null : Settled(understood >= 80, "tube"),
                understood is null ? "" : $"{Percent(understood)} of rows present and understood, {Percent(Share(Texts.WithText, Texts.Rows))} present, in {tubeAnswers} answers", "Method C where missing"),
            new(5, "ArrivalDepartures", live.Any(s => s.Share < 80) ? false : live.Count == 0 || live.Any(s => s.Share is null) ? null : Settled(true, [.. live.Select(s => s.Key)]),
                live.All(s => s.Share is null) ? "" : string.Join("; ", live.Select(s => $"{s.Key} {Percent(s.Share)}")), "Show \"scheduled\" where there is only that"),
            // Countdown gives one time for the whole answer, so its age says nothing about the predictions in it.
            new(6, "Prediction age", oldest >= 120 ? false : ages.Any(a => a.Age is null) ? null : Settled(true, MapSources),
                oldest is null ? "" : $"p99 {string.Join(", ", ages.Select(a => $"{a.Source} {a.Age?.ToString(CultureInfo.InvariantCulture) ?? "-"} s"))} (countdown: of the answer, not of each prediction)",
                $"Set the \"not sure\" limit to {(oldest + 29) / 30 * 30} s"),
        ];

        Check StationCheck(string name, string source, Mode mode)
        {
            var share = Stations.GetValueOrDefault((source, mode));
            var good = share?.AtLeast(90) ?? 0;
            // Half of the answers are enough for a fail to be avoided, and nearly all are needed for a pass.
            bool? passed = share is null ? null : share.At(0.5) < 90 ? false : good < 0.9 * share.Count ? null : Settled(true, source);
            return new(2, name, passed, share is null ? "" : $"{share.At(0.5)}% of {stations.GetValueOrDefault(mode)?.Count} stations (median); 90% or more in {good} of {share.Count} answers",
                "The mode moves to stage 3 and the app says it is missing");
        }

        // No pass on the few answers of a feed that mostly failed.
        bool? Settled(bool passed, params string[] sources) => passed && sources.Any(s => Sources.GetValueOrDefault(s) is { } source && source.Failed * 2 > source.Fetches) ? null : passed;
    }

    static double? Share(long part, long all) => all == 0 ? null : 100.0 * part / all;
    static string Percent(double? share) => share is null ? "-" : string.Create(CultureInfo.InvariantCulture, $"{share:0.0}%");

    public string ToMarkdown()
    {
        var text = new StringBuilder();
        void Line(FormattableString line) => text.Append(line.ToString(CultureInfo.InvariantCulture)).Append('\n');

        if (first is not null) Line($"From {first:yyyy-MM-dd HH:mm} to {last:yyyy-MM-dd HH:mm} UTC. \"Unclear\": the recording cannot settle it, read the parts below.\n");
        Line($"### The six checks\n\n| Check | Result | Measured | What follows |\n|---|---|---|---|");
        foreach (var c in Checks())
            Line($"| {c.Number}. {c.Name} | {c.Passed switch { true => "pass", false => "FAIL", null => c.Measured.Length == 0 ? "no data" : "unclear" }} | {(c.Measured.Length == 0 ? "-" : c.Measured)} | {(c.Passed == false ? c.Otherwise : "-")} |");

        Line($"\n### Fetches\n\nTimes in ms, sizes in KB compressed; p50 / p95 / most.\n\n| Source | Fetches | Failed | Longest gap | Time | Size |\n|---|---|---|---|---|---|");
        foreach (var (name, s) in Sources)
            Line($"| {name} | {s.Fetches} | {s.Failed} | {s.LongestGapUntil(last!.Value).TotalSeconds:0} s | {Three(s.Ms, 1)} | {Three(s.Kb, 1)} |");
        Line($"\nAnswers that could not be read: {(Unreadable.Count == 0 ? "none" : string.Join(", ", Unreadable.Select(u => $"{u.Key} {u.Value}")))}. Rows that could not, in the others: {Skipped}.");

        Line($"\n### Age of the rows\n\nSeconds; p50 / p95 / p99.\n\n| Source | Rows | Age |\n|---|---|---|");
        foreach (var (name, ages) in Ages) Line($"| {name} | {ages.Count} | {Three(ages, 0.99)} |");
        Line($"\nBus `timing.source` in the Unified API: {Three(TimingSourceAges, 0.99)} s old. It is the age of the row only if that is close to unified-bus above.");

        Line($"\n### Rows without a vehicle ID\n\n| Source | Mode | Rows | Without |\n|---|---|---|---|");
        foreach (var (key, count) in WithoutVehicle.OrderBy(w => w.Key.Source, StringComparer.Ordinal).ThenBy(w => w.Key.Mode))
            Line($"| {key.Source} | {key.Mode} | {count.Rows} | {Percent(Share(count.Without, count.Rows))} |");

        Line($"\n### Stations with a row, 07:00 to 19:00\n\n| Source | Mode | Answers | Half of them have at least | Lowest |\n|---|---|---|---|---|");
        foreach (var (key, share) in Stations.OrderBy(s => s.Key.Source, StringComparer.Ordinal).ThenBy(s => s.Key.Mode))
            Line($"| {key.Source} | {key.Mode} | {share.Count} | {share.At(0.5)}% | {share.At(0)}% |");

        Line($"\nMissing in more than one answer in ten:\n");
        foreach (var (key, absent) in missing.OrderBy(m => m.Key.Source, StringComparer.Ordinal).ThenBy(m => m.Key.Mode))
        {
            var answers = Stations[key].Count;
            var often = absent.Where(a => a.Value * 10 > answers).OrderByDescending(a => a.Value).ThenBy(a => a.Key, StringComparer.Ordinal).ToList();
            if (often.Count > 0) Line($"- {key.Source}, {key.Mode}: {string.Join(", ", often.Take(20).Select(a => $"{nameOf?.Invoke(a.Key) ?? a.Key} ({a.Value} of {answers})"))}{(often.Count > 20 ? $" and {often.Count - 20} more" : "")}");
        }

        Line($"\n### Lines without a good service\n");
        foreach (var (key, times) in disrupted) Line($"- {key.Line}: {key.Status}, in {times} of {statusAnswers} answers");

        Line($"\n### Two feeds side by side\n");
        Line($"- Buses, Countdown and Unified API, {BusFeeds.Pairs} times: {BusFeeds.Both} in both, {BusFeeds.OnlyFirst} only in Countdown, {BusFeeds.OnlySecond} only in the Unified API.");
        Line($"- Bus GPS: {GpsMatched} of {GpsPlates} Countdown plates are in BODS; position age {Three(GpsAges, 0.99)} s (p50 / p95 / p99); under 2 minutes for {Percent(Share(GpsAges.Count - GpsAges.AtLeast(120), GpsAges.Count))}.");
        var tube = Share(TubeByMode, TubeByLine);
        Line($"- Tube, {TubePairs} times: {TubeByMode} rows by mode and {TubeByLine} by line, {Percent(tube)}, lowest {Percent(double.IsFinite(lowestTubePair) ? lowestTubePair : null)}{(tube < 95 ? ": use the line URL" : "")}.");

        Line($"\n### Tube train numbers used by more than one train of a line\n");
        var shared = Numbers.Where(n => n.Value.Shared > 0).OrderByDescending(n => n.Value.Shared).ThenBy(n => n.Key, StringComparer.Ordinal).ToList();
        Line($"{shared.Count} of {Numbers.Count} numbers were shared at some time. Number 000: {Of(Numbers.GetValueOrDefault("000"))}.");
        foreach (var (number, count) in shared.Take(10)) Line($"- {number}: {Of(count)}");

        Line($"\n### Tube location texts not understood\n\n{Texts.OffTheLine} rows of trains in a siding or depot are not counted.\n");
        foreach (var (words, count) in Texts.NotUnderstood.OrderByDescending(t => t.Value).ThenBy(t => t.Key, StringComparer.Ordinal).Take(20)) Line($"- {count} x `{words}`");

        Line($"\n### ArrivalDepartures\n\n| Station | Due within 15 min | With a live time |\n|---|---|---|");
        foreach (var (name, count) in LiveTimes) Line($"| {name} | {count.Due} | {Percent(Share(count.Live, count.Due))} |");
        Line($"\n`departureStatus`: {(Statuses.Count == 0 ? "none seen" : string.Join(", ", Statuses.Select(s => $"{s.Key} {s.Value}")))}. {LeftOutAsPast} trains were left out as gone.");
        return text.ToString();

        static string Three(Spread spread, double last) => spread.Count == 0 ? "-" : $"{spread.At(0.5)} / {spread.At(0.95)} / {spread.At(last)}";
        static string Of((int Seen, int Shared) count) => $"shared in {count.Shared} of {count.Seen} answers";
    }
}
