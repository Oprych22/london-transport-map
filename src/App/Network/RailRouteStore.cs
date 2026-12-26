using System.Text.Json;
using Microsoft.Data.Sqlite;
using Transport.Core;
using Transport.Core.Network;

namespace Transport.App.Network;

/// <summary>
/// The lines found for National Rail's trains, by their list of places (RailWays.KeyOf), and the lists that still wait for one. The map asks and reads,
/// the program rail-routes finds and saves; both may do so at once.
/// </summary>
public sealed class RailRouteStore
{
    const int LongestWaitSec = 5;
    readonly string connection;

    public RailRouteStore(string path)
    {
        connection = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = LongestWaitSec }.ToString();
        Run("PRAGMA journal_mode = WAL; CREATE TABLE IF NOT EXISTS ways (places TEXT PRIMARY KEY, id TEXT, shape TEXT, stops TEXT, ignored TEXT, why TEXT, waits INTEGER NOT NULL) WITHOUT ROWID;");
    }

    /// <summary>Those not known yet wait to be found.</summary>
    public void Ask(IEnumerable<string> keys)
    {
        using var db = Open();
        using var all = db.BeginTransaction();
        foreach (var key in keys) Command(db, "INSERT INTO ways (places, waits) VALUES ($1, 1) ON CONFLICT DO NOTHING", key).ExecuteNonQuery();
        all.Commit();
    }

    public IReadOnlyList<string> Waiting() => Read("SELECT places FROM ways WHERE waits ORDER BY places", r => r.GetString(0));

    public void Save(string key, RailWay way) => Run("INSERT OR REPLACE INTO ways VALUES ($1, $2, $3, $4, $5, $6, 0)", key, way.Route?.Id,
        way.Route is null ? null : JsonSerializer.Serialize(way.Route.Shape), way.Route is null ? null : JsonSerializer.Serialize(way.Route.Stops), string.Join(' ', way.Ignored), way.Route is null ? way.Why ?? "no reason given" : null);

    /// <summary>Null when nothing is known of it yet.</summary>
    public RailWay? Find(string key) =>
        Read("SELECT id, shape, stops, why, ignored FROM ways WHERE places = $1 AND (id IS NOT NULL OR why IS NOT NULL)", 
            r => new RailWay(r.IsDBNull(0) ? null : Made(r), r.GetString(4).Split(' ', StringSplitOptions.RemoveEmptyEntries), r.IsDBNull(3) ? null : r.GetString(3)), key).SingleOrDefault();

    public IReadOnlyList<Route> Routes() => Read("SELECT id, shape, stops FROM ways WHERE id IS NOT NULL ORDER BY places", Made);

    public IReadOnlyList<(string Key, string Why)> Misses() => Read("SELECT places, why FROM ways WHERE why IS NOT NULL ORDER BY places", r => (r.GetString(0), r.GetString(1)));

    /// <summary>All wait again, for new tracks or places. What is known stays until it is found anew.</summary>
    public void Again() => Run("UPDATE ways SET waits = 1");

    static Route Made(SqliteDataReader row) => new(row.GetString(0), "national-rail", Mode.NationalRail, "", JsonSerializer.Deserialize<LatLon[]>(row.GetString(1))!, JsonSerializer.Deserialize<RouteStop[]>(row.GetString(2))!, ShapeSource.Osm);

    SqliteConnection Open()
    {
        var db = new SqliteConnection(connection);
        try { db.Open(); }
        catch { db.Dispose(); throw; }
        return db;
    }

    static SqliteCommand Command(SqliteConnection db, string sql, params object?[] values)
    {
        var command = db.CreateCommand();
        command.CommandText = sql;
        for (var i = 0; i < values.Length; i++) command.Parameters.AddWithValue($"${i + 1}", values[i] ?? DBNull.Value);
        return command;
    }

    void Run(string sql, params object?[] values)
    {
        using var db = Open();
        using var command = Command(db, sql, values);
        command.ExecuteNonQuery();
    }

    List<T> Read<T>(string sql, Func<SqliteDataReader, T> row, params object?[] values)
    {
        using var db = Open();
        using var command = Command(db, sql, values);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(row(reader));
        return rows;
    }
}
