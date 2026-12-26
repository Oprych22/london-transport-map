using Transport.App.Network;
using Transport.App.Recording;
using Transport.Core;
using Transport.Core.Feeds;
using Transport.Core.Tracking;

namespace Transport.App.Polling;

/// <summary>Take reads an answer and hands it on. It throws, or leaves everything as it was, when the answer makes no sense. Part: one station of a source that is asked station by station, for one Line.</summary>
public sealed record PolledFeed(string Name, Uri Url, TimeSpan Every, Func<Stream, Answer> Take, TimeSpan StartAfter = default, string? Part = null, string? Line = null);

public static class LiveFeeds
{
    /// <summary>A time farther from now than this is no time: "no date" is often sent as year 1 or 9999, which nothing after this can reckon with.</summary>
    static readonly TimeSpan Believable = TimeSpan.FromDays(2);

    /// <summary>
    /// The bus positions are made anew every 10 s and can be fetched about 6 s after that: 26 December 2026. So each answer says when to ask for the next;
    /// every second of waiting is a second more in which a bus can pass someone unseen. The service allows one request in 5 s.
    /// </summary>
    static readonly TimeSpan NextPositions = TimeSpan.FromSeconds(16), SoonestAgain = TimeSpan.FromSeconds(5), LatestAgain = TimeSpan.FromSeconds(15);

    /// <summary>
    /// The feeds the map lives on. busSource is "countdown", which has the trams and river buses too, or "unified", its spare.
    /// The Overground and the Elizabeth line are asked for at each station by itself, about 160 requests a minute.
    /// Without a key for the Bus Open Data Service there are no measured positions, and every bus is estimated.
    /// </summary>
    public static IReadOnlyList<PolledFeed> All(string tflKey, string busSource, NetworkStore network, LivePicture picture, TimeProvider clock, string? bodsKey = null)
    {
        string[] names = busSource switch
        {
            "countdown" => ["countdown", "tube", "dlr", "status"],
            "unified" => ["unified-bus", "tram", "river-bus", "tube", "dlr", "status"],
            _ => throw new ArgumentException($"The bus source is \"countdown\" or \"unified\", not \"{busSource}\"", nameof(busSource)),
        };
        var whole = FeedSources.All(tflKey, null).Where(s => names.Contains(s.Name)).Select(s => s.Name switch
        {
            "status" => new PolledFeed(s.Name, s.Url, s.Every, Statuses),
            "countdown" => new(s.Name, s.Url, s.Every, body => Predictions(s.Name, CountdownParser.Parse(body))),
            // Recorded every 10 minutes, to compare. It is very large, so once a minute here.
            "unified-bus" => new(s.Name, s.Url, TimeSpan.FromMinutes(1), body => Predictions(s.Name, UnifiedArrivalsParser.Parse(body))),
            _ => new(s.Name, s.Url, s.Every, body => Predictions(s.Name, UnifiedArrivalsParser.Parse(body))),
        });
        var stations = FeedSources.Stations(tflKey, network).Select(s => (s.Source, Name: s.Mode == Mode.Overground ? "overground" : "elizabeth-line", s.LineId))
            .Select(s => new PolledFeed(s.Name, s.Source.Url, s.Source.Every, body => Predictions(s.Name, Station(body, s.LineId), s.Source.Name), s.Source.StartAfter, s.Source.Name, s.LineId));
        return [.. whole, .. stations, .. FeedSources.All(null, bodsKey).Where(s => s.Name == "bods").Select(s => new PolledFeed(s.Name, s.Url, s.Every, Positions))];

        Answer Positions(Stream body)
        {
            var result = BodsParser.Parse(body);
            // It keeps the last position of parked buses, so it is never really empty.
            if (result.Fixes.Count == 0) throw new FormatException("No position could be read");
            picture.SetPositions(result.Fixes);
            return new(result.Fixes.Count, 0, result.Fixes.Max(f => f.RecordedAt), result.Skipped, Running: true, AskAgain: result.MadeAt + NextPositions - clock.GetUtcNow() is { } wait ? TimeSpan.FromTicks(Math.Clamp(wait.Ticks, SoonestAgain.Ticks, LatestAgain.Ticks)) : null);
        }

        ParseResult Station(Stream body, string lineId)
        {
            var result = ArrivalDeparturesParser.Parse(body, lineId, clock.GetUtcNow());
            return result with { Rows = StationRows.Tidy(result.Rows, network) };
        }

        Answer Predictions(string name, ParseResult result, string? part = null)
        {
            var now = clock.GetUtcNow();
            bool IsTime(DateTimeOffset time) => (time - now).Duration() < Believable;
            var rows = result.Rows.Where(r => IsTime(r.Expected) && IsTime(r.Expires) && IsTime(r.AsOf)).ToList();
            var skipped = result.Skipped + result.Rows.Count - rows.Count;
            // Some bus runs at every hour, so Countdown is never really empty: it had 78 rows on Christmas Day.
            if (rows.Count == 0 && (skipped > 0 || name == "countdown")) throw new FormatException("No row could be read");
            picture.Replace(part ?? name, rows, isNews: part is null);
            return new(rows.Count, rows.Select(r => r.StopId).Distinct().Count(id => network.Find(id) is null), rows.Count == 0 ? null : rows.Max(r => r.AsOf), skipped, Running(name));
        }

        // River buses stop for the night without being called closed, as far as we know: nobody knows about them.
        bool? Running(string name)
        {
            if (name is "countdown" or "unified-bus") return true;
            if (name == "river-bus") return null;
            var lines = picture.Statuses.Values.Where(s => s.Mode == Modes.FromTfl(name)).ToList();
            return lines.Count == 0 ? null : lines.Any(l => !LineClosure.IsClosed(l));
        }

        Answer Statuses(Stream body)
        {
            var statuses = LineStatusParser.Parse(body);
            if (statuses.Count == 0) throw new FormatException("No line in the status answer");
            picture.SetStatuses(statuses, clock.GetUtcNow());
            return new(statuses.Count, 0, null, Why: picture.Statuses.Keys.Any(l => !statuses.ContainsKey(l)) ? "lines are missing" : null);
        }
    }
}
