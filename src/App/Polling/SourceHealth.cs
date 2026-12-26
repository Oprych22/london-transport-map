namespace Transport.App.Polling;

/// <summary>
/// What one good answer held. Newest is when the feed said its latest row; null when it does not say. Skipped rows could not be read.
/// Running: whether there must be vehicles now; null when nobody knows. Why: what is wrong with it all the same. AskAgain: how long to wait before the next, where the answer tells.
/// </summary>
public readonly record struct Answer(int Rows, int UnknownStops, DateTimeOffset? Newest, int Skipped = 0, bool? Running = null, string? Why = null, TimeSpan? AskAgain = null);

/// <summary>State is "ok", "degraded" or "down". Rows and UnknownStops are those of the last good answer. Why is in our own words: it never holds a URL.</summary>
public sealed record SourceState(string Name, string State, DateTimeOffset? LastGood, int Rows, int UnknownStops, string? Why,
    int Skipped = 0, DateTimeOffset? Newest = null);

/// <summary>How each source is doing. Safe for use from several threads.</summary>
public sealed class SourceHealth
{
    const int Remembered = 10, FewestToJudge = 20;
    const double DropBelow = 0.2, MostSkipped = 0.05, MostPartsFailing = 0.1;
    static readonly TimeSpan NewNormalAfter = TimeSpan.FromMinutes(30), Minute = TimeSpan.FromMinutes(1);

    /// <summary>One station of a source that is asked station by station.</summary>
    sealed class Part(string? line) { public readonly string? Line = line; public DateTimeOffset? LastGood; public Answer Last; public string? Why; }

    sealed class Source(string name, TimeSpan every)
    {
        public readonly TimeSpan Every = every;
        /// <summary>Empty for a source with one answer.</summary>
        public readonly Dictionary<string, Part> Parts = [];
        /// <summary>When the sum of the parts was last looked at.</summary>
        public DateTimeOffset? Judged;
        public readonly string Name = name;
        /// <summary>The age at which a stop panel says "not sure".</summary>
        public readonly TimeSpan TooOld = 2 * every + Minute;
        public readonly Queue<int> Usual = new();
        public DateTimeOffset? LastGood, DropSince;
        public Answer Last;
        public string? Why;
    }

    readonly Lock gate = new();
    readonly List<Source> sources = [];
    readonly Queue<DateTimeOffset> requests = new();

    /// <summary>Makes a source known, so that one that never answers shows as down. part: one of its stations, where each is asked for by itself, for one line.</summary>
    public void Expect(string name, TimeSpan every, string? part = null, string? line = null)
    {
        lock (gate)
        {
            var source = sources.Find(s => s.Name == name);
            if (source is null || part is null) sources.Add(source = new(name, every));
            if (part is not null) source.Parts.Add(part, new(line));
        }
    }

    /// <summary>Gives what is wrong with the answer all the same, or null. One station says too little by itself: they are looked at together, once a round.</summary>
    public string? Good(string name, Answer answer, DateTimeOffset now, string? part = null)
    {
        lock (gate)
        {
            var source = sources.Find(s => s.Name == name)!;
            source.LastGood = now;
            if (part is null)
            {
                source.Last = answer;
                return source.Why = Judge(source, answer, now);
            }
            var station = source.Parts[part];
            (station.Last, station.LastGood, station.Why) = (answer, now, null);
            source.Last = Sum(source, answer.Running, now);
            source.Judged ??= now;
            if (now - source.Judged < source.Every) return null;
            (source.Judged, source.Why) = (now, Judge(source, source.Last, now));
            return null;
        }
    }

    static string? Judge(Source source, Answer answer, DateTimeOffset now)
    {
        var few = TooFew(source, answer, now);
        return answer.Why ?? few
            ?? (answer.Skipped > (answer.Rows + answer.Skipped) * MostSkipped ? "many unreadable rows" : null)
            ?? (answer.Newest is { } newest && now - newest > source.TooOld ? "only old rows" : null);
    }

    static Answer Sum(Source source, bool? running, DateTimeOffset now)
    {
        var heard = source.Parts.Values.Where(p => p.LastGood is { } good && now - good <= source.TooOld).Select(p => p.Last).ToList();
        return new(heard.Sum(a => a.Rows), heard.Sum(a => a.UnknownStops), heard.Max(a => a.Newest), heard.Sum(a => a.Skipped), running);
    }

    static string? PartsFailing(Source source)
    {
        // A small line can be gone altogether and still be few of all the stations.
        if (source.Parts.Values.Where(p => p.Line is not null).GroupBy(p => p.Line).FirstOrDefault(l => l.All(p => p.Why is not null)) is { } gone) return $"no station of {gone.Key}: {gone.First().Why}";
        var failing = source.Parts.Values.Select(p => p.Why).OfType<string>().ToList();
        return failing.Count > source.Parts.Count * MostPartsFailing ? $"{failing.Count} of {source.Parts.Count} stations: {failing.CountBy(w => w).MaxBy(w => w.Value).Key}" : null;
    }

    /// <summary>
    /// An answer with too few rows is kept out of what is usual, or an empty feed would soon count as normal. When the lines are closed it is normal
    /// at once; when they run, never; when nobody knows, after half an hour.
    /// </summary>
    static string? TooFew(Source source, Answer answer, DateTimeOffset now)
    {
        if (answer is { Running: true, Rows: 0 }) return "no rows, though its lines run";
        if (answer.Running == false) source.Usual.Clear();
        if (IsDrop(source, answer.Rows))
        {
            source.DropSince ??= now;
            if (answer.Running == true || now - source.DropSince < NewNormalAfter) return "far fewer rows than usual";
            source.Usual.Clear();
        }
        source.DropSince = null;
        source.Usual.Enqueue(answer.Rows);
        if (source.Usual.Count > Remembered) source.Usual.Dequeue();
        return null;
    }

    /// <summary>How old a row of this source may be before nobody should count on it. Null when the source is not asked.</summary>
    public TimeSpan? MaxAge(string name)
    {
        lock (gate) return sources.Find(s => s.Name == name)?.TooOld;
    }

    public void Failed(string name, string why, string? part = null)
    {
        lock (gate)
        {
            var source = sources.Find(s => s.Name == name)!;
            if (part is not null) { source.Parts[part].Why = why; return; }
            (source.Why, source.DropSince) = (why, null);
        }
    }

    public IReadOnlyList<SourceState> All(DateTimeOffset now)
    {
        lock (gate)
            return sources.Select(s => (S: s, Why: PartsFailing(s) ?? s.Why)).Select(x => new SourceState(x.S.Name, x.S.LastGood is not { } good || now - good > x.S.TooOld ? "down" : x.Why is null ? "ok" : "degraded",
                x.S.LastGood, x.S.Last.Rows, x.S.Last.UnknownStops, x.Why, x.S.Last.Skipped, x.S.Last.Newest)).ToList();
    }

    public void Asked(DateTimeOffset now)
    {
        lock (gate)
        {
            requests.Enqueue(now);
            Forget(now);
        }
    }

    public int RequestsLastMinute(DateTimeOffset now)
    {
        lock (gate)
        {
            Forget(now);
            return requests.Count;
        }
    }

    void Forget(DateTimeOffset now)
    {
        while (requests.TryPeek(out var oldest) && now - oldest >= Minute) requests.Dequeue();
    }

    static bool IsDrop(Source source, int rows)
    {
        if (source.Usual.Count == 0) return false;
        var median = source.Usual.Order().ElementAt(source.Usual.Count / 2);
        return median >= FewestToJudge && rows < median * DropBelow;
    }
}
