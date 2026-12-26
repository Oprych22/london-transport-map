using System.Globalization;
using Microsoft.Data.Sqlite;
using Transport.Core;
using Transport.Core.Recording;

namespace Transport.App.Recording;

/// <summary>Keeps the counts of ETA errors by day (UTC), for 90 days. Only one program may save to a file, or arrivals count twice.</summary>
public sealed class EtaStore(string path) : IDisposable
{
    const int KeptDays = 90, LongestWaitSec = 1;
    SqliteConnection? db;
    string? cleaned;
    bool disposed;

    /// <summary>Opened at the first save, so that a full or broken disk does not stop the map from starting.</summary>
    SqliteConnection Open()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (db is not null) return db;
        var opening = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = LongestWaitSec }.ToString());
        try
        {
            opening.Open();
            Run(opening, null, """
                PRAGMA journal_mode = WAL;
                CREATE TABLE IF NOT EXISTS eta_errors (day TEXT, mode TEXT, line TEXT, minutes_out INTEGER, lead_min INTEGER, evidence TEXT, error_sec INTEGER, spare_sec INTEGER,
                    samples INTEGER NOT NULL, uncertainty_sec INTEGER NOT NULL, PRIMARY KEY (day, mode, line, minutes_out, lead_min, evidence, error_sec, spare_sec)) WITHOUT ROWID;
                CREATE TABLE IF NOT EXISTS eta_outcomes (day TEXT, mode TEXT, line TEXT, outcome TEXT, visits INTEGER NOT NULL, PRIMARY KEY (day, mode, line, outcome)) WITHOUT ROWID;
                """);
        }
        catch { opening.Dispose(); throw; }
        return db = opening;
    }

    public void Save(IReadOnlyList<EtaVisit> visits, DateTimeOffset now)
    {
        var connection = Open();
        var added = new EtaErrors();
        foreach (var visit in visits) added.Add(visit);
        var day = Day(now);
        using var all = connection.BeginTransaction();
        foreach (var (b, tally) in added.Buckets)
            Run(connection, all, """
                INSERT INTO eta_errors VALUES ($day, $mode, $line, $out, $lead, $evidence, $error, $spare, $samples, $uncertainty)
                ON CONFLICT DO UPDATE SET samples = samples + excluded.samples, uncertainty_sec = uncertainty_sec + excluded.uncertainty_sec
                """, ("$day", day), ("$mode", b.Mode.ToString()), ("$line", b.LineId), ("$out", b.MinutesOut), ("$lead", b.LeadMin), ("$evidence", b.Evidence.ToString()), ("$error", b.ErrorSec), ("$spare", b.SpareSec),
                ("$samples", tally.Samples), ("$uncertainty", tally.UncertaintySec));
        foreach (var ((mode, line, outcome), count) in added.Outcomes)
            Run(connection, all, "INSERT INTO eta_outcomes VALUES ($day, $mode, $line, $outcome, $visits) ON CONFLICT DO UPDATE SET visits = visits + excluded.visits",
                ("$day", day), ("$mode", mode.ToString()), ("$line", line), ("$outcome", outcome.ToString()), ("$visits", count));
        if (cleaned != day)
            Run(connection, all, "DELETE FROM eta_errors WHERE day < $old; DELETE FROM eta_outcomes WHERE day < $old", ("$old", Day(now.AddDays(-KeptDays))));
        all.Commit();
        cleaned = day;
    }

    const string Within = " WHERE day BETWEEN $from AND $to ";

    /// <summary>How many visits ended on each day.</summary>
    public static IReadOnlyList<(DateOnly Day, long Visits)> Days(string path, DateOnly? from = null, DateOnly? to = null) =>
        Read(path, "SELECT day, SUM(visits) FROM eta_outcomes" + Within + "GROUP BY day ORDER BY day", from, to, r => (DateOnly.ParseExact(r.GetString(0), "yyyy-MM-dd", CultureInfo.InvariantCulture), r.GetInt64(1)));

    /// <summary>The counts of these days together; both are included.</summary>
    public static EtaErrors Load(string path, DateOnly? from = null, DateOnly? to = null)
    {
        var errors = new EtaErrors();
        foreach (var (bucket, tally) in Read(path, "SELECT mode, line, minutes_out, lead_min, evidence, error_sec, spare_sec, SUM(samples), SUM(uncertainty_sec) FROM eta_errors" + Within + "GROUP BY 1, 2, 3, 4, 5, 6, 7", from, to,
            r => (new EtaBucket(Enum.Parse<Mode>(r.GetString(0)), r.GetString(1), r.GetInt32(2), r.GetInt32(3), Enum.Parse<ArrivalEvidence>(r.GetString(4)), r.GetInt32(5), r.GetInt32(6)), new EtaTally(r.GetInt64(7), r.GetInt64(8)))))
            errors.Add(bucket, tally);
        foreach (var (mode, line, outcome, visits) in Read(path, "SELECT mode, line, outcome, SUM(visits) FROM eta_outcomes" + Within + "GROUP BY 1, 2, 3", from, to,
            r => (Enum.Parse<Mode>(r.GetString(0)), r.GetString(1), Enum.Parse<EtaOutcome>(r.GetString(2)), r.GetInt64(3))))
            errors.Add(mode, line, outcome, visits);
        return errors;
    }

    static List<T> Read<T>(string path, string sql, DateOnly? from, DateOnly? to, Func<SqliteDataReader, T> row)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$from", (from ?? DateOnly.MinValue).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$to", (to ?? DateOnly.MaxValue).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(row(reader));
        return rows;
    }

    static string Day(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    static void Run(SqliteConnection db, SqliteTransaction? within, string sql, params (string Name, object Value)[] values)
    {
        using var command = db.CreateCommand();
        (command.CommandText, command.Transaction) = (sql, within);
        foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value);
        command.ExecuteNonQuery();
    }

    public void Dispose()
    {
        disposed = true;
        db?.Dispose();
    }
}
