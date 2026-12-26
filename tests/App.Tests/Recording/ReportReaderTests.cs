using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Transport.App.Network;
using Transport.App.Recording;
using Transport.Core;
using Transport.Core.Network;
using Transport.Core.Recording;

namespace Transport.App.Tests.Recording;

public sealed class ReportReaderTests : IDisposable
{
    static readonly DateTimeOffset Noon = new(2027, 1, 5, 12, 0, 0, TimeSpan.Zero);
    readonly string folder = Directory.CreateTempSubdirectory("report-").FullName;
    public void Dispose() => Directory.Delete(folder, true);

    void Save(string source, double sec, string body, int status = 200)
    {
        var at = Noon.AddSeconds(sec);
        var file = $"{source}/{at.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)}.gz";
        if (status == 200)
        {
            Directory.CreateDirectory(System.IO.Path.Combine(folder, source));
            using var packed = new GZipStream(File.Create(System.IO.Path.Combine(folder, file)), CompressionLevel.Fastest);
            packed.Write(Encoding.UTF8.GetBytes(body));
        }
        File.AppendAllText(System.IO.Path.Combine(folder, "index.jsonl"), JsonSerializer.Serialize(new { at, source, status, compressedBytes = 5000, bytes = 9000, ms = 12, file = status == 200 ? file : null }) + "\n");
    }

    static string Countdown(double sec, params string[] plates)
    {
        long Ms(double s) => Noon.AddSeconds(s).ToUnixTimeMilliseconds();
        return $"[4,\"1.0\",{Ms(sec)}]\n" + string.Concat(plates.Select(p => $"[1,\"0\",\"s\",\"9\",\"9\",1,\"End\",1,1,\"{p}\",{Ms(sec + 60)},{Ms(sec + 90)}]\n"));
    }

    static string Unified(string mode, double sec, string stop, params string[] vehicles) => JsonSerializer.Serialize(vehicles.Select(v => new
    {
        naptanId = stop, lineId = mode == "tube" ? "victoria" : "9", modeName = mode, vehicleId = v, currentLocation = mode == "tube" ? "At Oval" : "",
        timestamp = Noon.AddSeconds(sec), expectedArrival = Noon.AddSeconds(sec + 60), timeToLive = Noon.AddSeconds(sec + 60), timing = new { source = Noon.AddSeconds(sec - 100) },
    }));

    static string Bods(double sec, string plate) =>
        $"<Siri><VehicleActivity><RecordedAtTime>{Noon.AddSeconds(sec):O}</RecordedAtTime><PublishedLineName>9</PublishedLineName><Longitude>0</Longitude><Latitude>51</Latitude><VehicleRef>{plate}</VehicleRef></VehicleActivity></Siri>";

    static NetworkStore Network() => new([new("o", "Oval Underground Station", null, Mode.Tube, 51, 0, "o"), new("p", "Pimlico Underground Station", null, Mode.Tube, 51, 0, "p")],
        new() { ["o1"] = "o" }, [new("victoria/outbound/0", "victoria", Mode.Tube, "outbound", [new(51, 0), new(51, 0.01)], [new("o", 0, 0), new("p", 1, 700)], ShapeSource.Osm)]);

    [Fact]
    public void Each_feed_is_read_and_compared_with_the_answer_nearest_in_time()
    {
        Save("countdown", 0, Countdown(0, "WRONG"));
        Save("countdown", 30, Countdown(30, "A", "B"));
        Save("unified-bus", 32, Unified("bus", 32, "s", "A", "C"));
        Save("bods", 35, Bods(25, "A"));
        Save("tube", 30, Unified("tube", 20, "o1", "1"));
        Save("tube-by-line", 31, Unified("tube", 20, "o1", "1", "2"));
        Save("arrdep-x", 30, """[{"departureStatus":"OnTime","estimatedTimeOfArrival":"2027-01-05T12:05:00Z"}]""");
        Save("status", 30, """[{"id":"dlr","modeName":"dlr","lineStatuses":[{"statusSeverity":5,"statusSeverityDescription":"Part Closure"}]}]""");

        var report = ReportReader.Read(folder, Network());

        Assert.Equal(new Overlap(1, 1, 1, 1), report.BusFeeds);
        Assert.Equal((2, 1, 10), (report.GpsPlates, report.GpsMatched, report.GpsAges.At(1)));
        Assert.Equal((1, 1, 2), (report.TubePairs, report.TubeByMode, report.TubeByLine));
        Assert.Equal(50, report.Stations[("tube", Mode.Tube)].At(1)); // the platform o1 is at Oval
        Assert.Equal((1, 1), (report.Texts.Rows, report.Texts.Understood));
        Assert.Equal((1, 1), report.LiveTimes["arrdep-x"]);
        Assert.Equal(132, report.TimingSourceAges.At(1) + 32);
        Assert.Equal((2, 5), (report.Sources["countdown"].Fetches, report.Sources["countdown"].Kb.At(1)));
        Assert.Empty(report.Unreadable);
        Assert.Contains("- dlr: Part Closure, in 1 of 1 answers", report.ToMarkdown());
    }

    [Fact]
    public void Answers_too_far_apart_in_time_are_not_compared()
    {
        Save("countdown", 0, Countdown(0, "A"));
        Save("unified-bus", 90, Unified("bus", 90, "s", "A"));
        Save("bods", 90, Bods(90, "A"));

        var report = ReportReader.Read(folder, Network());

        Assert.Equal((0, 0), (report.BusFeeds.Pairs, report.GpsPlates));
        Assert.Equal(["countdown", "unified-bus"], report.Ages.Keys); // both are still measured by themselves
    }

    [Fact]
    public void A_long_recording_is_sampled_but_every_fetch_is_counted()
    {
        for (var sec = 0; sec < 3600; sec += 30) Save("dlr", sec, "[]");
        for (var sec = 0; sec < 3600; sec += 30) Save("countdown", sec, Countdown(sec, "A"));

        var report = ReportReader.Read(folder, Network());

        Assert.Equal((120, 120), (report.Sources["dlr"].Fetches, report.Sources["countdown"].Fetches));
        Assert.Equal(6, report.Ages["countdown"].Count); // every 10 minutes
    }

    [Fact]
    public void Broken_and_missing_answers_and_a_half_written_last_line_are_passed_over()
    {
        Save("countdown", 0, "not a feed");
        Save("tube", 0, Unified("tube", 0, "o1", "1"));
        Save("dlr", 0, "[{");
        Save("arrdep-x", 0, "{}");
        Save("tram", 0, "[]");
        File.Delete(System.IO.Path.Combine(folder, "tram", "20270105T120000Z.gz"));
        Save("tube", 30, "", status: 503);
        File.AppendAllText(System.IO.Path.Combine(folder, "index.jsonl"), "{\"at\":\"2027-01-0");

        var report = ReportReader.Read(folder, Network());

        Assert.Equal(["arrdep-x", "countdown", "dlr", "tram"], report.Unreadable.Keys);
        Assert.Equal(1, report.Sources["tube"].Failed);
        Assert.Equal(1, report.Ages["tube"].Count);
    }
}
