using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Transport.App.Map;
using Transport.Core;
using Transport.Core.Network;

namespace Transport.App.Network;

/// <summary>The stops and routes of the last import, held in memory. A later import does not change it: load again.</summary>
public sealed class NetworkStore
{
    readonly Dictionary<string, Stop> stops;
    readonly Dictionary<string, string> platforms;
    readonly ILookup<string, Stop> groups;
    readonly List<(string Text, string Short, Stop Stop)> names;
    readonly ILookup<string, Route> routes;
    readonly ILookup<string, string> linesAt;

    public NetworkStore(IReadOnlyList<Stop> stops, Dictionary<string, string> platforms, IReadOnlyList<Route> routes)
    {
        this.stops = stops.ToDictionary(s => s.Id);
        this.platforms = platforms;
        Routes = routes;
        this.routes = routes.ToLookup(r => r.LineId);
        linesAt = routes.SelectMany(r => r.Stops.Select(s => (s.StopId, r.LineId))).Distinct().ToLookup(c => c.StopId, c => c.LineId);
        groups = stops.ToLookup(s => s.GroupId);
        names = stops.Select(s => (Plain(s.Name), Plain(MapServer.ShortName(s.Name)), s)).ToList();
        StopCounts = stops.CountBy(s => s.Mode).ToDictionary();
    }

    public IReadOnlyDictionary<Mode, int> StopCounts { get; }
    public IReadOnlyList<Route> Routes { get; }
    public int PlatformCount => platforms.Count;

    public IReadOnlyList<Route> RoutesOf(string lineId) => routes[lineId].ToList();

    /// <summary>By stop, station or platform id.</summary>
    public Stop? Find(string id) => stops.GetValueOrDefault(platforms.GetValueOrDefault(id, id));

    public IReadOnlyList<Stop> StopsInGroup(string groupId) => groups[groupId].ToList();

    public IReadOnlyList<Stop> StopsIn(double south, double west, double north, double east) =>
        stops.Values.Where(s => s.Lat >= south && s.Lat <= north && s.Lon >= west && s.Lon <= east).ToList();

    /// <summary>One stop for each station or interchange with a matching name: rail with a word that starts with the text, then bus stops that start with it, then the rest.</summary>
    public IReadOnlyList<Stop> Search(string text, int max)
    {
        var plain = Plain(text);
        if (plain.Length == 0) return [];
        return names.Where(n => n.Text.Contains(plain, StringComparison.Ordinal))
            .OrderBy(Rank).ThenBy(n => n.Stop.Mode == Mode.Bus).ThenBy(n => n.Text, StringComparer.Ordinal).ThenBy(n => n.Stop.Id, StringComparer.Ordinal)
            .DistinctBy(n => n.Stop.GroupId).Take(max).Select(n => n.Stop).ToList();

        // By the short name: every station has a word that starts with "stat".
        int Rank((string Text, string Short, Stop Stop) n) => (n.Stop.Mode == Mode.Bus, n.Short.StartsWith(plain, StringComparison.Ordinal)) switch
        {
            (false, true) => 0,
            (false, false) when n.Short.Contains(' ' + plain, StringComparison.Ordinal) => 1,
            (true, true) => 2,
            _ => 3,
        };
    }

    /// <summary>The ids of the lines that call at any of these stops.</summary>
    public IReadOnlySet<string> LinesAt(IEnumerable<Stop> at) => at.SelectMany(s => linesAt[s.Id]).ToHashSet();

    /// <summary>The stop ids of each route of a line in one direction, in order.</summary>
    public IReadOnlyList<IReadOnlyList<string>> StopOrder(string lineId, string direction) =>
        routes[lineId].Where(r => r.Direction == direction).Select(r => (IReadOnlyList<string>)r.Stops.Select(s => s.StopId).ToList()).ToList();

    /// <summary>
    /// True when every route of the line that calls here in this direction goes on to no other station: it ends here, or at another stop of this station.
    /// A route that passes here on the way (the Circle line does) goes on.
    /// </summary>
    public bool IsLastStop(string lineId, string direction, string stopId)
    {
        var id = platforms.GetValueOrDefault(stopId, stopId);
        var calling = StopOrder(lineId, direction).Where(r => r.Contains(id)).ToList();
        var here = stops.GetValueOrDefault(id)?.GroupId;
        return calling.Count > 0 && calling.All(r => r.SkipWhile(s => s != id).All(s => s == id || (here is not null && stops.GetValueOrDefault(s)?.GroupId == here)));
    }

    public static NetworkStore Load(string path)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        db.Open();
        List<T> Read<T>(string sql, Func<SqliteDataReader, T> row)
        {
            using var command = db.CreateCommand();
            command.CommandText = sql;
            using var reader = command.ExecuteReader();
            var rows = new List<T>();
            while (reader.Read()) rows.Add(row(reader));
            return rows;
        }
        var stops = Read("SELECT id, name, letter, mode, lat, lon, group_id FROM stops",
            r => new Stop(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), Enum.Parse<Mode>(r.GetString(3)), r.GetDouble(4), r.GetDouble(5), r.GetString(6)));
        var platforms = Read("SELECT id, stop_id FROM platforms", r => (r.GetString(0), r.GetString(1))).ToDictionary();
        var calls = Read("SELECT route_id, stop_id, sequence, distance_m FROM route_stops ORDER BY route_id, sequence",
            r => (Route: r.GetString(0), Stop: new RouteStop(r.GetString(1), r.GetInt32(2), r.GetDouble(3)))).ToLookup(r => r.Route, r => r.Stop);
        var routes = Read("SELECT id, line_id, mode, direction, shape, source FROM routes",
            r => new Route(r.GetString(0), r.GetString(1), Enum.Parse<Mode>(r.GetString(2)), r.GetString(3),
                JsonSerializer.Deserialize<LatLon[]>(r.GetString(4))!, calls[r.GetString(0)].ToList(), Enum.Parse<ShapeSource>(r.GetString(5))));
        return new(stops, platforms, routes);
    }

    /// <summary>"King's Cross St. Pancras" becomes "kings cross st pancras". "and" is left out, as "&" is.</summary>
    static string Plain(string name)
    {
        var plain = new StringBuilder(name.Length);
        foreach (var c in name)
            if (char.IsLetterOrDigit(c)) plain.Append(char.ToLowerInvariant(c));
            else if (c is not ('\'' or '’' or '.') && plain.Length > 0 && plain[^1] != ' ') plain.Append(' ');
        var words = plain.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words.Length > 1 ? words.Where(w => w != "and") : words);
    }
}
