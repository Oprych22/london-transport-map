using System.Globalization;
using Transport.App.Map;
using Transport.App.Network;
using Transport.App.Polling;
using Transport.Core;
using Transport.Core.Feeds;
using Transport.Core.Network;

namespace Transport.App.Api;

/// <summary>How stops, lines and departures are written for the phone, the same on a board and in a trip.</summary>
static class StopText
{
    /// <summary>Minutes to spare below which the app says "go now". B5 sets it from the measured error.</summary>
    public const int MarginMin = 2;
    static readonly StringComparer Numeric = StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.NumericOrdering);

    public static Dictionary<string, Mode> ModesOfLines(NetworkStore network) => network.Routes.DistinctBy(r => r.LineId).ToDictionary(r => r.LineId, r => r.Mode);

    /// <summary>Rail first, then buses by number.</summary>
    public static List<string> InOrder(IEnumerable<string> lines, IReadOnlyDictionary<string, Mode> modes) => lines.OrderBy(l => modes.GetValueOrDefault(l) == Mode.Bus).ThenBy(l => l, Numeric).ToList();

    /// <summary>The stop's own name where the feed gives its id: feeds shorten names. Null when the feed does not say.</summary>
    public static string? DestinationOf(NetworkStore network, Prediction row) => row.DestinationId is { } id && network.Find(id) is { } stop ? NameIn(network.StopsInGroup(stop.GroupId), stop)
            : row.DestinationName.Length > 0 ? MapServer.ShortName(row.DestinationName) : null;

    /// <summary>Without a known feed nothing is young enough, and the verdict is "not sure".</summary>
    public static int MaxAgeSec(SourceHealth health, Mode mode) => (int)(LiveMap.FeedsOf(mode).Select(health.MaxAge).FirstOrDefault(a => a is not null) ?? TimeSpan.Zero).TotalSeconds;

    public static DateTimeOffset LeavesAt(Prediction row) => row.ExpectedDeparture ?? row.Expected;

    /// <summary>Where a stop has no letter TfL gives the way it faces, as "->S", and nobody finds that on the pole.</summary>
    public static string? Letter(Stop s) => s.Letter?.Contains('>') == true ? null : s.Letter;

    public static object Shown(Stop s, IReadOnlyList<string>? lines = null) => new { s.Id, Name = MapServer.ShortName(s.Name), Letter = Letter(s), Mode = s.Mode.ToString(), s.Lat, s.Lon, Group = s.GroupId, Lines = lines };

    /// <summary>The stop a station is named after: rail before bus, and among bus stops the commonest name.</summary>
    public static Stop NamedAfter(IReadOnlyList<Stop> group) =>
        group.OrderBy(s => s.Mode == Mode.Bus).ThenBy(s => s.Mode).ThenByDescending(s => group.Count(o => o.Name == s.Name)).ThenBy(s => s.Id, StringComparer.Ordinal).First();

    /// <summary>"Hammersmith (H&amp;C Line)" is "Hammersmith" when the other Hammersmith is in the same group; bus stops do not count, so "Edgware Road (Circle Line)" keeps its brackets. So does "Kensington (Olympia)", where every stop has the same ones.</summary>
    public static string NameIn(IReadOnlyList<Stop> group, Stop stop)
    {
        var name = MapServer.ShortName(stop.Name);
        var bracket = name.IndexOf(" (", StringComparison.Ordinal);
        return bracket > 0 && group.Any(o => o.Mode != Mode.Bus && MapServer.ShortName(o.Name) != name && PlaceName.Plain(o.Name) == PlaceName.Plain(stop.Name)) ? name[..bracket] : name;
    }
}
