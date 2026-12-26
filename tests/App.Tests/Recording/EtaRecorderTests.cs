using Microsoft.Extensions.Logging.Abstractions;
using Transport.App.Polling;
using Transport.App.Recording;
using Transport.Core;
using Transport.Core.Feeds;
using Transport.Core.Recording;
using Transport.App.Tests.Polling;
using static Transport.App.Tests.Polling.Stub;

namespace Transport.App.Tests.Recording;

public sealed class EtaRecorderTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory("eta-").FullName;
    string Db => System.IO.Path.Combine(folder, "accuracy.db");
    public void Dispose() => Directory.Delete(folder, true);

    static EtaVisit Visit(int errorSec = -30) => new(Mode.Bus, "9", EtaOutcome.Measured, [new(Mode.Bus, "9", "b", 5, 300, errorSec, 30, ArrivalEvidence.PredictionRanOut)]);

    [Fact]
    public void What_is_saved_is_added_to_what_is_there_also_after_a_restart()
    {
        using (var store = new EtaStore(Db)) { store.Save([Visit(), Visit()], Noon); store.Save([new(Mode.Bus, "9", EtaOutcome.Vanished, [])], Noon); }
        using (var store = new EtaStore(Db)) store.Save([Visit()], Noon.AddDays(1));

        var errors = EtaStore.Load(Db);
        Assert.Equal(new EtaBucket(Mode.Bus, "9", 5, 5, ArrivalEvidence.PredictionRanOut, -30, -30), Assert.Single(errors.Buckets).Key);
        Assert.Equal(new EtaTally(3, 90), errors.Buckets.Values.Single());
        Assert.Equal((3, 1), (errors.Outcomes[(Mode.Bus, "9", EtaOutcome.Measured)], errors.Outcomes[(Mode.Bus, "9", EtaOutcome.Vanished)]));
    }

    [Fact]
    public void Days_are_kept_for_90_days()
    {
        using (var store = new EtaStore(Db))
        {
            store.Save([Visit()], Noon);
            store.Save([Visit()], Noon.AddDays(1));
            store.Save([Visit()], Noon.AddDays(91));
        }
        var errors = EtaStore.Load(Db);
        Assert.Equal((2, 2), (errors.Buckets.Values.Single().Samples, errors.Outcomes.Values.Single()));
    }

    [Fact]
    public void Only_the_days_asked_for_are_read()
    {
        using (var store = new EtaStore(Db)) for (var day = 0; day < 4; day++) store.Save([Visit()], Noon.AddDays(day)); // from 5 January
        var (from, to) = (new DateOnly(2027, 1, 6), new DateOnly(2027, 1, 7));
        Assert.Equal((2, 2), (EtaStore.Load(Db, from, to).Buckets.Values.Single().Samples, EtaStore.Load(Db, from, to).Outcomes.Values.Single()));
        Assert.Equal([(from, 1L), (to, 1L)], EtaStore.Days(Db, from, to));
    }

    [Fact]
    public void Someone_reading_the_file_does_not_hold_up_a_save()
    {
        using var store = new EtaStore(Db);
        store.Save([Visit()], Noon);
        using var reader = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Db};Pooling=False");
        reader.Open();
        using var reading = reader.BeginTransaction(deferred: true);
        using var command = reader.CreateCommand();
        (command.CommandText, command.Transaction) = ("SELECT samples FROM eta_errors", reading);
        command.ExecuteScalar();
        store.Save([Visit()], Noon);
        Assert.Equal(2, EtaStore.Load(Db).Outcomes.Values.Single());
    }

    [Fact]
    public void What_could_not_be_saved_is_saved_the_next_time()
    {
        var picture = new LivePicture(MadeNetwork());
        using var store = new EtaStore(Db);
        store.Save([Visit()], Noon);
        var recorder = new EtaRecorder(MadeNetwork(), picture, store, NullLogger<EtaRecorder>.Instance);
        using (var other = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Db};Pooling=False"))
        {
            other.Open();
            using var writing = other.BeginTransaction();
            for (var sec = 0; sec <= 450; sec += 30) Step(picture, recorder, sec);
            Assert.Equal((0, true), (recorder.Arrivals, recorder.Failures > 0));
        }
        Step(picture, recorder, 480);
        Assert.Equal(1, recorder.Arrivals);
        Assert.Equal(2, EtaStore.Load(Db).Outcomes.Values.Sum());
    }

    static void Step(LivePicture picture, EtaRecorder recorder, int sec)
    {
        var now = Noon.AddSeconds(sec);
        using var body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Countdown(now, [.. new[] { ("b", 330.0), ("d", 2000) }.Where(c => c.Item2 >= sec).Select(c => (c.Item1, c.Item2 - sec))])));
        picture.Replace("countdown", CountdownParser.Parse(body).Rows);
        picture.Step(now);
        recorder.Take(now);
    }

    [Fact]
    public void Arrivals_of_the_live_picture_are_measured_and_saved()
    {
        var picture = new LivePicture(MadeNetwork());
        using (var store = new EtaStore(Db))
        {
            var recorder = new EtaRecorder(MadeNetwork(), picture, store, NullLogger<EtaRecorder>.Instance);
            for (var sec = 0; sec <= 540; sec += 30)
            {
                var now = Noon.AddSeconds(sec);
                using var body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Countdown(now, [.. new[] { ("b", 330.0), ("c", 450), ("d", 900) }.Where(c => c.Item2 >= sec).Select(c => (c.Item1, c.Item2 - sec))])));
                picture.Replace("countdown", CountdownParser.Parse(body).Rows);
                picture.Step(now);
                recorder.Take(now);
            }
            Assert.Equal(1, recorder.Arrivals); // b; c came less than 90 s after the last answer it could be missed in
        }
        Assert.Equal([(2, 20), (5, 20)], EtaStore.Load(Db).Buckets.Keys.Select(b => (b.MinutesOut, b.ErrorSec)).Order());
    }

    [Fact]
    public void A_bus_with_positions_is_measured_by_them()
    {
        var picture = new LivePicture(MadeNetwork());
        using var store = new EtaStore(Db);
        var recorder = new EtaRecorder(MadeNetwork(), picture, store, NullLogger<EtaRecorder>.Instance);
        for (var sec = 0; sec <= 540; sec += 30)
        {
            // Three quarters of the way to b, 0.0144 degrees along, at 330 when the list drops it, and there at 440.
            picture.SetPositions([new("BUS1", "9", 51.5, 0.0144 * sec / 440, Noon.AddSeconds(sec), "outbound")]);
            Step(picture, recorder, sec);
        }
        var errors = EtaStore.Load(Db);
        Assert.Equal([(2, 110, ArrivalEvidence.Gps), (5, 110, ArrivalEvidence.Gps)], errors.Buckets.Keys.Select(b => (b.MinutesOut, b.ErrorSec, b.Evidence)).Order());
    }

    [Fact]
    public void The_report_says_how_many_were_measured_by_position()
    {
        var errors = new EtaErrors();
        errors.Add(Visit());
        errors.Add(new EtaBucket(Mode.Bus, "9", 5, 5, ArrivalEvidence.Gps, 0, 0), new(3, 90));
        var to = new StringWriter();
        AccuracyReport.Write(errors, to);
        Assert.Contains("by GPS", to.ToString());
        Assert.Contains(to.ToString().Split('\n'), l => l.StartsWith("Bus") && l.TrimEnd().EndsWith(" 0%     75%"));
    }

    [Fact]
    public void A_store_that_fails_does_not_stop_the_map()
    {
        var store = new EtaStore(Db);
        store.Dispose();
        var picture = new LivePicture(MadeNetwork());
        var recorder = new EtaRecorder(MadeNetwork(), picture, store, NullLogger<EtaRecorder>.Instance);
        for (var sec = 0; sec <= 450; sec += 30) Step(picture, recorder, sec);
        Assert.Equal((0, 1), (recorder.Arrivals, recorder.Failures));
    }

    [Theory]
    [InlineData(Mode.Tube, "victoria", true)]
    [InlineData(Mode.Dlr, "dlr", true)]
    [InlineData(Mode.Bus, "159", true)]
    [InlineData(Mode.Bus, "160", false)]
    public void Measures_all_rail_and_30_bus_routes(Mode mode, string line, bool measured)
    {
        Assert.Equal(measured, MeasuredLines.Has(mode, line));
        Assert.Equal(30, MeasuredLines.BusRoutes.Count);
    }
}
