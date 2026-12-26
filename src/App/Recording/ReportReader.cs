using System.IO.Compression;
using System.Text.Json;
using System.Xml;
using Transport.App.Network;
using Transport.Core;
using Transport.Core.Feeds;
using Transport.Core.Network;
using Transport.Core.Recording;

namespace Transport.App.Recording;

/// <summary>Reads a recording into a FeedReport. Every fetch is counted, but only a sample of the answers is opened: a day of them takes hours to read.</summary>
public static class ReportReader
{
    static readonly TimeSpan BusEvery = TimeSpan.FromMinutes(10), RailEvery = TimeSpan.FromMinutes(5), SameMoment = TimeSpan.FromSeconds(60);
    /// <summary>The Unified API's bus answer is very large, and the map and the recorder run on the same machine.</summary>
    const int AtOnce = 2;

    public static FeedReport Read(string folder, NetworkStore network)
    {
        var fetches = File.ReadLines(Path.Combine(folder, "index.jsonl")).Select(Line).OfType<Fetch>().OrderBy(f => f.At).ToList();
        var stations = network.Routes.GroupBy(r => r.Mode).ToDictionary(g => g.Key, g => (IReadOnlySet<string>)g.SelectMany(r => r.Stops).Select(s => s.StopId).ToHashSet());
        var tubeNames = stations.GetValueOrDefault(Mode.Tube, new HashSet<string>()).Select(id => PlaceName.Plain(network.Find(id)?.Name ?? id)).ToHashSet();
        var report = new FeedReport(stations, id => network.Find(id)?.Id ?? id, name => tubeNames.Contains(PlaceName.Plain(name)), id => network.Find(id)?.Name ?? id);
        foreach (var fetch in fetches) report.Fetched(fetch);
        if (fetches.Count == 0) return report;

        var start = fetches[0].At;
        var answers = fetches.Where(f => f.File is not null).ToLookup(f => f.Source);
        var work = new List<Action>();

        foreach (var (countdown, unified) in Pairs("countdown", "unified-bus", BusEvery))
        {
            var gps = countdown is null ? null : Nearest("bods", countdown.At);
            work.Add(() =>
            {
                var first = countdown is null ? null : Open(countdown, CountdownParser.Parse);
                var second = unified is null ? null : Open(unified, UnifiedArrivalsParser.Parse);
                var fixes = gps is null ? null : Open(gps, BodsParser.Parse);
                var sources = second is null ? null : Open(unified!, body => FeedReport.TimingSource(unified!.At, body));
                lock (report)
                {
                    if (first is not null) report.Arrivals("countdown", countdown!.At, first);
                    if (second is not null) report.Arrivals("unified-bus", unified!.At, second);
                    if (sources is not null) report.TimingSourceAges.Add(sources);
                    if (first is not null && second is not null && Near(countdown!, unified!)) report.Buses(first, second);
                    if (first is not null && fixes is not null) report.Gps(gps!.At, first, fixes.Fixes);
                }
            });
        }
        foreach (var (byMode, byLine) in Pairs("tube", "tube-by-line", RailEvery))
            work.Add(() =>
            {
                var first = byMode is null ? null : Open(byMode, UnifiedArrivalsParser.Parse);
                var second = byLine is null ? null : Open(byLine, UnifiedArrivalsParser.Parse);
                lock (report)
                {
                    if (first is not null) report.Arrivals("tube", byMode!.At, first);
                    if (second is not null) report.Arrivals("tube-by-line", byLine!.At, second);
                    if (first is not null && second is not null && Near(byMode!, byLine!)) report.TubeTwice(first, second);
                }
            });
        foreach (var fetch in new[] { "dlr", "tram", "river-bus" }.SelectMany(s => Sample(s, RailEvery).Values))
            work.Add(() => { if (Open(fetch, UnifiedArrivalsParser.Parse) is { } answer) lock (report) report.Arrivals(fetch.Source, fetch.At, answer); });
        foreach (var fetch in answers.Select(a => a.Key).Where(s => s.StartsWith("arrdep-", StringComparison.Ordinal)).SelectMany(s => Sample(s, RailEvery).Values))
            work.Add(() => Open(fetch, body => { lock (report) report.Departures(fetch.Source, fetch.At, body); return ""; }));

        foreach (var fetch in Sample("status", RailEvery).Values)
            work.Add(() => { if (Open(fetch, LineStatusParser.Parse) is { } lines) lock (report) report.LineStatuses(lines); });

        Parallel.ForEach(work, new ParallelOptions { MaxDegreeOfParallelism = AtOnce }, job => job());
        return report;

        // The first answer of each stretch of time.
        Dictionary<long, Fetch> Sample(string source, TimeSpan every) =>
            answers[source].GroupBy(f => (f.At - start + TimeSpan.FromSeconds(5)).Ticks / every.Ticks).ToDictionary(g => g.Key, g => g.First());

        // For each stretch the rare source's answer, with the often one's nearest to it.
        IEnumerable<(Fetch? Often, Fetch? Rare)> Pairs(string often, string rare, TimeSpan every)
        {
            var (oftens, rares) = (Sample(often, every), Sample(rare, every));
            foreach (var stretch in oftens.Keys.Union(rares.Keys).Order())
            {
                var second = rares.GetValueOrDefault(stretch);
                yield return ((second is null ? null : Nearest(often, second.At)) ?? oftens.GetValueOrDefault(stretch), second);
            }
        }

        Fetch? Nearest(string source, DateTimeOffset at) => answers[source].Where(f => (f.At - at).Duration() <= SameMoment).MinBy(f => (f.At - at).Duration());

        T? Open<T>(Fetch fetch, Func<Stream, T> parse) where T : class
        {
            try
            {
                using var body = new GZipStream(File.OpenRead(Path.Combine(folder, fetch.File!)), CompressionMode.Decompress);
                var result = parse(body);
                if (result is not ParseResult { Rows.Count: 0, Skipped: > 0 }) return result;
            }
            // A broken answer, or a file that made room for newer ones.
            catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or InvalidDataException or IOException or XmlException) { }
            lock (report) report.Unreadable[fetch.Source] = report.Unreadable.GetValueOrDefault(fetch.Source) + 1;
            return null;
        }
    }

    static bool Near(Fetch a, Fetch b) => (a.At - b.At).Duration() <= SameMoment;

    /// <summary>Null for a line that is still being written.</summary>
    static Fetch? Line(string line)
    {
        try { return JsonSerializer.Deserialize<Fetch>(line, JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
    }
}
