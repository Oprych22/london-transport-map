using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Transport.Core;
using Transport.Core.Network;

namespace Transport.App.Network;

/// <summary>Straight lists the routes no shape was found for, Gone the bus routes TfL no longer lists.</summary>
public record ImportResult(IReadOnlyDictionary<Mode, int> Stops, int Lines, int Routes, IReadOnlyList<string> Straight, IReadOnlyList<string> Gone);

public sealed class ImportRefusedException(string message) : Exception(message);

/// <summary>
/// Reads every line's routes and stops from TfL into a new SQLite file, and puts it in place of the old one only when it is complete.
/// </summary>
public sealed class NetworkImport(HttpClient tfl, string? key, TimeSpan backOff, OsmTracks? tracks)
{
    const double SmallestShare = 0.9;
    const int MostFailures = 3, MostWaits = 10;
    static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public async Task<ImportResult> RunAsync(string database, CancellationToken stop)
    {
        var lines = (await GetAsync($"/Line/Mode/{string.Join(',', Modes.TflNames)}", s => JsonSerializer.Deserialize<Line[]>(s, Web), stop) ?? [])
            .Where(l => Modes.FromTfl(l.ModeName) is not null).OrderBy(l => l.ModeName == "bus").ToList();
        var requests = lines.SelectMany(l => new[] { "outbound", "inbound" }.Select(d => (Line: l, Mode: Modes.FromTfl(l.ModeName)!.Value, Direction: d)));

        var sequences = new List<RouteSequence>();
        await Parallel.ForEachAsync(requests, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = stop }, async (r, token) =>
        {
            var sequence = await GetAsync($"/Line/{Uri.EscapeDataString(r.Line.Id)}/Route/Sequence/{r.Direction}", s => RouteSequenceParser.Parse(s, r.Mode), token);
            if (sequence is not null) lock (sequences) sequences.Add(sequence);
        });
        sequences.Sort((a, b) => (a.Mode, a.LineId, a.Direction).CompareTo((b.Mode, b.LineId, b.Direction)));

        // The live feeds name the platform of a tram or boat, the routes only its station.
        var platforms = new Dictionary<string, string>();
        foreach (var line in lines.Where(l => l.ModeName is "tram" or "river-bus"))
        {
            var points = await GetAsync($"/Line/{Uri.EscapeDataString(line.Id)}/StopPoints", s => JsonSerializer.Deserialize<Platform[]>(s, Web), stop)
                ?? throw new ImportRefusedException($"TfL has no platforms for {line.Id}. The old data is kept");
            foreach (var point in points)
                if (point is { NaptanId: not null, StationNaptan: not null } && point.NaptanId != point.StationNaptan)
                    platforms[point.NaptanId] = point.StationNaptan;
        }

        var groups = StopGroups.Of(sequences.SelectMany(s => s.Stops));
        var stops = sequences.SelectMany(s => s.Stops.Select(p => new Stop(p.Id, p.Name, p.Letter, s.Mode, p.Lat, p.Lon, groups[p.Id])))
            .DistinctBy(s => s.Id).ToList();
        var counts = stops.CountBy(s => s.Mode).ToDictionary();
        var names = sequences.SelectMany(s => s.Routes.Select((r, i) => (Id: $"{s.LineId}/{s.Direction}/{i}", r.Name))).ToDictionary(r => r.Id, r => r.Name);
        var routes = sequences.AsParallel().AsOrdered().SelectMany(s => RouteBuilder.Build(s, tracks)).ToList();
        var old = File.Exists(database) ? NetworkStore.Load(database) : null;
        if (counts.Count == 0) throw new ImportRefusedException("TfL returned no stops");
        var gone = old is null ? [] : RefuseIfShrunk(old, counts, platforms.Count, routes, lines.Select(l => l.Id).ToHashSet());

        var fresh = database + ".new";
        File.Delete(fresh);
        try
        {
            Write(fresh, stops, platforms, routes);
            File.Move(fresh, database, overwrite: true);
        }
        finally
        {
            File.Delete(fresh);
        }
        return new(counts, lines.Count, routes.Count, routes.Where(r => r.Source == ShapeSource.Straight).Select(r => $"{r.Id} {names[r.Id]}").ToList(), gone);
    }

    /// <summary>Returns the bus routes TfL no longer lists: those are withdrawn from time to time. Anything else that went missing is a fault.</summary>
    static List<string> RefuseIfShrunk(NetworkStore old, Dictionary<Mode, int> stops, int platforms, List<Route> routes, HashSet<string> listed)
    {
        static void Check(string what, int before, int now)
        {
            if (now < before * SmallestShare) throw new ImportRefusedException($"{what} went from {before} to {now}. The old data is kept");
        }
        var still = routes.Select(r => r.LineId).ToHashSet();
        var lost = old.Routes.Where(r => !still.Contains(r.LineId)).DistinctBy(r => r.LineId).ToList();
        if (lost.Find(r => r.Mode != Mode.Bus || listed.Contains(r.LineId)) is { } fault)
            throw new ImportRefusedException($"{fault.LineId} has no routes any more. The old data is kept");
        foreach (var (mode, before) in old.StopCounts) Check($"{mode} stops", before, stops.GetValueOrDefault(mode));
        Check("Platforms", old.PlatformCount, platforms);
        foreach (var mode in old.Routes.Select(r => r.Mode).Distinct())
        {
            Check($"{mode} routes", old.Routes.Count(r => r.Mode == mode), routes.Count(r => r.Mode == mode));
            Check($"{mode} routes with a shape", old.Routes.Count(r => r.Mode == mode && r.Source != ShapeSource.Straight),
                routes.Count(r => r.Mode == mode && r.Source != ShapeSource.Straight));
        }
        return lost.Select(r => r.LineId).ToList();
    }

    /// <summary>Null when TfL has no such thing (404). Anything else that fails three times ends the import.</summary>
    async Task<T?> GetAsync<T>(string path, Func<Stream, T?> read, CancellationToken stop) where T : class
    {
        var (failures, waits) = (0, 0);
        while (true)
        {
            string problem;
            try
            {
                using var response = await tfl.GetAsync(key is null ? path : $"{path}?app_key={Uri.EscapeDataString(key)}", stop);
                if (response.StatusCode == HttpStatusCode.NotFound) return null;
                if (response.IsSuccessStatusCode)
                {
                    await using var body = await response.Content.ReadAsStreamAsync(stop);
                    return read(body);
                }
                problem = $"{(int)response.StatusCode}";
                if (response.StatusCode == HttpStatusCode.TooManyRequests && ++waits <= MostWaits)
                {
                    await Task.Delay(response.Headers.RetryAfter?.Delta ?? backOff * 6, stop);
                    continue;
                }
            }
            catch (Exception e) when (!stop.IsCancellationRequested && e is HttpRequestException or TaskCanceledException or JsonException)
            {
                problem = e.GetType().Name; // not its message, which could hold the URL and so the key
            }
            if (++failures == MostFailures) throw new ImportRefusedException($"{path} failed ({problem}). The old data is kept");
            await Task.Delay(backOff, stop);
        }
    }

    static void Write(string path, List<Stop> stops, Dictionary<string, string> platforms, List<Route> routes)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        db.Open();
        using var all = db.BeginTransaction();
        void Run(string sql, IEnumerable<object?[]> rows)
        {
            using var command = db.CreateCommand();
            command.CommandText = sql;
            foreach (var row in rows)
            {
                command.Parameters.Clear();
                for (var i = 0; i < row.Length; i++) command.Parameters.AddWithValue($"${i + 1}", row[i] ?? DBNull.Value);
                command.ExecuteNonQuery();
            }
        }
        Run("""
            CREATE TABLE stops (id TEXT PRIMARY KEY, name TEXT NOT NULL, letter TEXT, mode TEXT NOT NULL, lat REAL NOT NULL, lon REAL NOT NULL, group_id TEXT NOT NULL);
            CREATE TABLE platforms (id TEXT PRIMARY KEY, stop_id TEXT NOT NULL);
            CREATE TABLE routes (id TEXT PRIMARY KEY, line_id TEXT NOT NULL, mode TEXT NOT NULL, direction TEXT NOT NULL, source TEXT NOT NULL, shape TEXT NOT NULL);
            CREATE TABLE route_stops (route_id TEXT NOT NULL, sequence INTEGER NOT NULL, stop_id TEXT NOT NULL, distance_m REAL NOT NULL, PRIMARY KEY (route_id, sequence)) WITHOUT ROWID;
            """, [[]]);
        Run("INSERT INTO stops VALUES ($1, $2, $3, $4, $5, $6, $7)", stops.Select(s => new object?[] { s.Id, s.Name, s.Letter, s.Mode.ToString(), s.Lat, s.Lon, s.GroupId }));
        Run("INSERT INTO platforms VALUES ($1, $2)", platforms.Select(p => new object?[] { p.Key, p.Value }));
        Run("INSERT INTO routes VALUES ($1, $2, $3, $4, $5, $6)", routes.Select(r => new object?[] { r.Id, r.LineId, r.Mode.ToString(), r.Direction, r.Source.ToString(), JsonSerializer.Serialize(r.Shape) }));
        Run("INSERT INTO route_stops VALUES ($1, $2, $3, $4)", routes.SelectMany(r => r.Stops.Select(s => new object?[] { r.Id, s.Sequence, s.StopId, s.DistanceM })));
        all.Commit();
    }

    sealed record Line(string Id, string? ModeName);
    sealed record Platform(string? NaptanId, string? StationNaptan);
}
