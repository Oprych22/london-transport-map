using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Transport.App.Network;
using Transport.App.Replay;
using Transport.Core;
using Transport.Core.Network;
using Transport.Core.Recording;

namespace Transport.App.Tests.Replay;

public sealed class ReplayTests : IDisposable
{
    static readonly DateTimeOffset Noon = new(2027, 1, 5, 12, 0, 0, TimeSpan.Zero);
    readonly string folder = Directory.CreateTempSubdirectory("replay-").FullName;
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
        File.AppendAllText(System.IO.Path.Combine(folder, "index.jsonl"), JsonSerializer.Serialize(new { at, source, status, file = status == 200 ? file : null }) + "\n");
    }

    static string Countdown(double sec, params (string Stop, double At)[] calls)
    {
        long Ms(double s) => Noon.AddSeconds(s).ToUnixTimeMilliseconds();
        return $"[4,\"1.0\",{Ms(sec)}]\n" + string.Concat(calls.Select(c => $"[1,\"0\",\"{c.Stop}\",\"9\",\"9\",1,\"End\",1,1,\"BUS1\",{Ms(c.At)},{Ms(c.At + 30)}]\n"));
    }

    static string Dlr(double sec, params (string Stop, double At)[] calls) => JsonSerializer.Serialize(calls.Select(c => new
    {
        naptanId = c.Stop, lineId = "dlr", lineName = "DLR", direction = "outbound", destinationNaptanId = "z", destinationName = "Z", modeName = "dlr",
        timestamp = Noon.AddSeconds(sec), expectedArrival = Noon.AddSeconds(c.At), timeToLive = Noon.AddSeconds(c.At),
    }));

    static NetworkStore Network()
    {
        static Route Line(string id, Mode mode, params string[] stops)
        {
            var shape = stops.Select((_, i) => new LatLon(51.5, i * 0.0144)).ToList(); // about 1 km
            var step = Geo.Metres(shape[0], shape[1]);
            return new(id, id.Split('/')[0], mode, "outbound", shape, stops.Select((s, i) => new RouteStop(s, i, i * step)).ToList(), ShapeSource.Osm);
        }
        return new([], [], [Line("9/outbound/0", Mode.Bus, "a", "b", "c", "d", "e"), Line("dlr/outbound/0", Mode.Dlr, "w", "x", "y", "z"), Line("victoria/outbound/0", Mode.Tube, "k", "l", "m", "n"), Line("mildmay/outbound/0", Mode.Overground, "p", "q", "r", "s")]);
    }

    [Fact]
    public void A_bus_and_a_train_are_followed_through_a_recording()
    {
        for (var sec = 0; sec <= 480; sec += 30)
        {
            Save("countdown", sec, Countdown(sec, [.. new[] { ("b", 100.0), ("c", 220), ("d", 340), ("e", 460) }.Where(c => c.Item2 > sec)]));
            Save("dlr", sec, Dlr(sec, [.. new[] { ("x", 90.0), ("y", 200), ("z", 310) }.Where(c => c.Item2 > sec)]));
        }

        var report = Replayer.Run(folder, Network());

        Assert.Equal((1, 1), (report.Modes[Mode.Bus].Most, report.Modes[Mode.Dlr].Most));
        Assert.All(report.Modes.Values, m => Assert.Equal((0, 0, 0), (m.Reversals, m.Jumps, m.WithoutRoute)));
        Assert.Equal((1, 1), (report.Lines["dlr"].Trains, report.Lines["dlr"].Followed));
        Assert.Equal(480, report.Length.TotalSeconds);
        Assert.Equal(1, report.Eta.Outcomes[(Mode.Dlr, "dlr", EtaOutcome.Measured)]); // y: x is first seen under 2 minutes out, and z is the end
        Assert.False(report.Lines.ContainsKey("9")); // buses have an ID, so nothing is linked
    }

    /// <summary>What one station lists for the trains that are to call there: when each arrives, and leaves half a minute later.</summary>
    static string Station(string stop, double sec, params double[] at) => JsonSerializer.Serialize(at.Where(a => a + 30 > sec).Select(a => new
    {
        naptanId = stop, destinationNaptanId = "s", destinationName = "S", departureStatus = "OnTime",
        estimatedTimeOfArrival = stop == "p" ? (DateTimeOffset?)null : Noon.AddSeconds(a), estimatedTimeOfDeparture = stop == "s" ? (DateTimeOffset?)null : Noon.AddSeconds(a + 30),
    }));

    [Fact]
    public void An_Overground_train_is_put_together_from_the_answers_of_its_stations()
    {
        for (var sec = 0; sec <= 600; sec += 60)
            foreach (var (stop, at) in new[] { ("p", 60.0), ("q", 200), ("r", 320), ("s", 440) })
                Save($"arrdep-mildmay-{stop}", sec, Station(stop, sec, at, at + 1200)); // the second train is 20 minutes behind and does not come within the recording

        var report = Replayer.Run(folder, Network());

        Assert.Empty(report.NotUsed);
        Assert.Equal((1, 0, 0, 0), (report.Modes[Mode.Overground].MostDrawn, report.Modes[Mode.Overground].Reversals, report.Modes[Mode.Overground].Jumps, report.Modes[Mode.Overground].WithoutRoute));
        Assert.Equal((1, 1), (report.Lines["mildmay"].Trains, report.Lines["mildmay"].Followed));
        Assert.Empty(report.Eta.Outcomes); // each station answers at its own time, so its arrivals cannot be measured as those of one answer
    }

    [Fact]
    public void Pieces_of_a_train_seen_before_every_station_has_answered_are_not_lost_trains()
    {
        // p and s answer first, and are two pieces until q and r come half a minute later.
        for (var sec = 0; sec <= 600; sec += 60)
            foreach (var (stop, at, after) in new[] { ("p", 60.0, 0), ("s", 440, 0), ("q", 200, 30), ("r", 320, 30) })
                Save($"arrdep-mildmay-{stop}", sec + after, Station(stop, sec + after, at));

        Assert.Equal(1, Replayer.Run(folder, Network()).Lines["mildmay"].Trains);
    }

    [Fact]
    public void A_failed_fetch_a_broken_answer_and_an_unknown_source_are_counted_and_passed_over()
    {
        Save("countdown", 0, Countdown(0, ("b", 100), ("c", 220)));
        Save("countdown", 30, "", status: 503);
        Save("countdown", 60, "not a feed");
        Save("something", 60, "<xml/>");
        Save("countdown", 90, Countdown(90, ("b", 100), ("c", 220)));

        var report = Replayer.Run(folder, Network());

        Assert.Equal(1, report.Modes[Mode.Bus].Most);
        Assert.Equal(2, report.Unreadable);
        Assert.Equal(["something"], report.NotUsed);
    }

    [Fact]
    public void A_bus_that_leaps_is_a_jump_and_a_train_that_vanishes_half_way_is_not_followed()
    {
        Save("countdown", 0, Countdown(0, ("b", 60), ("c", 180), ("d", 300), ("e", 420)));
        Save("dlr", 0, Dlr(0, ("x", 60), ("y", 170), ("z", 280)));
        Save("countdown", 30, Countdown(30, ("e", 60)));
        for (var sec = 30; sec <= 120; sec += 30) Save("dlr", sec, "[]");
        Save("dlr", 150, Dlr(150, ("x", 400), ("y", 510), ("z", 620)));
        Save("dlr", 240, Dlr(240, ("x", 400), ("y", 510), ("z", 620)));

        var report = Replayer.Run(folder, Network());

        Assert.Equal(1, report.Modes[Mode.Bus].Jumps);
        Assert.Equal((1, 0), (report.Lines["dlr"].Trains, report.Lines["dlr"].Followed)); // the second is still under way when it ends, so it does not count
    }

    [Fact]
    public void Buses_whose_destination_is_no_stop_of_their_route_are_counted_and_named()
    {
        // No stop here has a name but its id, so "End" is nowhere and "E" is the last stop.
        Save("countdown", 0, Countdown(0, ("b", 60), ("c", 180)) + Countdown(0, ("a", 60), ("b", 180)).Split('\n')[1].Replace("BUS1", "BUS2").Replace("End", "E") + "\n");
        Save("countdown", 30, Countdown(30, ("b", 60), ("c", 180)));

        var report = Replayer.Run(folder, Network());

        Assert.Equal((2, 1), (report.Ends[Mode.Bus].Trips, report.Ends[Mode.Bus].Known));
        Assert.Equal([("9 End", 1)], report.EndsUnknown.Select(e => (e.Key, e.Value)));
    }

    [Fact]
    public void Location_texts_are_listed_by_form()
    {
        var row = """{"naptanId":"a","lineId":"victoria","modeName":"tube","vehicleId":"1","expectedArrival":"2027-01-05T12:01:00Z","timeToLive":"2027-01-05T12:01:00Z","timestamp":"2027-01-05T12:00:00Z","currentLocation":"TEXT"}""";
        Save("tube", 0, $"[{row.Replace("TEXT", "Between Brixton and Stockwell")},{row.Replace("TEXT", "At Oval Platform 2")},{row.Replace("TEXT", "North of Oval")},{row.Replace("TEXT", "At Oval Platform 1")}]");

        Assert.Equal([("At * Platform *", 2), ("Between * and *", 1), ("North of *", 1)], Replayer.Run(folder, Network()).Texts.Select(t => (t.Key, t.Value)).Order());
    }

    [Fact]
    public void Trains_too_close_to_tell_apart_are_counted_as_ambiguous()
    {
        for (var sec = 0; sec <= 480; sec += 30)
            Save("dlr", sec, Dlr(sec, [.. new[] { ("x", 90.0), ("x", 120), ("y", 200), ("y", 230), ("z", 310), ("z", 340) }.Where(c => c.Item2 > sec)]));

        Assert.Equal(new LinkReport(Trains: 2, Followed: 0, Ambiguous: 2), Replayer.Run(folder, Network()).Lines["dlr"]);
    }

    [Fact]
    public void A_train_whose_link_breaks_on_the_way_is_one_lost_train_and_not_one_lost_and_one_followed()
    {
        for (var sec = 0; sec <= 720; sec += 30)
        {
            var slip = sec >= 60 ? 200 : 0;
            Save("dlr", sec, Dlr(sec, [.. new[] { ("w", 20.0), ("x", 130), ("y", 240), ("z", 350) }.Select(c => (c.Item1, c.Item2 + slip)).Where(c => c.Item2 > sec && !(c.Item1 == "w" && sec >= 60) && !(c.Item1 == "x" && sec >= 60))]));
        }
        Assert.Equal(new LinkReport(Trains: 1, Followed: 0, Ambiguous: 0), Replayer.Run(folder, Network()).Lines["dlr"]);
    }

    [Fact]
    public void A_train_followed_to_the_stop_before_the_end_has_arrived_as_the_DLR_lists_no_arrival_at_most_ends()
    {
        for (var sec = 0; sec <= 480; sec += 30)
            Save("dlr", sec, Dlr(sec, [.. new[] { ("w", 20.0), ("x", 130), ("y", 240) }.Where(c => c.Item2 > sec)]));

        Assert.Equal(new LinkReport(Trains: 1, Followed: 1, Ambiguous: 0), Replayer.Run(folder, Network()).Lines["dlr"]);
    }

    [Fact]
    public void A_row_at_the_first_stop_that_never_sets_off_is_not_a_train_lost_on_the_way()
    {
        // Tower Gateway's platform 1 says "1 min" all day.
        for (var sec = 0; sec <= 300; sec += 30) Save("dlr", sec, Dlr(sec, ("w", sec + 60)));
        for (var sec = 330; sec <= 480; sec += 30) Save("dlr", sec, "[]");

        Assert.Equal(0, Replayer.Run(folder, Network()).Lines.GetValueOrDefault("dlr").Trains);
    }

    static string Tube(double sec, string text, params (string Stop, double At)[] calls) => JsonSerializer.Serialize(calls.Select(c => new
    {
        naptanId = c.Stop, lineId = "victoria", lineName = "Victoria", vehicleId = "201", direction = "outbound", destinationNaptanId = "n", destinationName = "N", modeName = "tube",
        currentLocation = text, timestamp = Noon.AddSeconds(sec), expectedArrival = Noon.AddSeconds(c.At), timeToLive = Noon.AddSeconds(c.At + 60),
    }));

    [Fact]
    public void How_far_out_a_train_was_drawn_is_measured_by_the_next_answer()
    {
        Save("tube", 0, Tube(0, "At L", ("m", 120), ("n", 240)));
        Save("tube", 30, Tube(30, "At L", ("m", 1200), ("n", 1320))); // drawn a little past L, and it had not left
        Save("tube", 60, Tube(60, "At N", ("n", 60)));                // drawn near L, and it is 2 km on

        var off = Replayer.Run(folder, Network()).Modes[Mode.Tube].OffM;

        Assert.Equal(2, off.Count);
        Assert.InRange(off[0], 20, 500);
        Assert.InRange(off[1], 1000, 2100);
    }

    [Fact]
    public void Rail_only_leaves_the_buses_out()
    {
        Save("countdown", 0, Countdown(0, ("b", 100), ("c", 220)));
        Save("dlr", 0, Dlr(0, ("x", 90), ("y", 200)));
        Assert.Equal([Mode.Dlr], Replayer.Run(folder, Network(), railOnly: true).Modes.Keys);
    }

    static string Bods(double sec, double lon) =>
        $"<Siri><VehicleActivity><RecordedAtTime>{Noon.AddSeconds(sec):O}</RecordedAtTime><DirectionRef>1</DirectionRef><PublishedLineName>9</PublishedLineName><Longitude>{lon.ToString(CultureInfo.InvariantCulture)}</Longitude><Latitude>51.5</Latitude><VehicleRef>BUS1</VehicleRef></VehicleActivity></Siri>";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Positions_place_the_buses_or_only_judge_them(bool usePositions)
    {
        // It goes 1 km in 120 s, and its times say all along that it is 60 s later than it is.
        for (var sec = 0; sec <= 360; sec += 30)
        {
            Save("countdown", sec, Countdown(sec, [.. new[] { ("b", 180.0), ("c", 300), ("d", 420), ("e", 540) }.Where(c => c.Item2 > sec + 60)]));
            Save("bods", sec, Bods(sec, 0.0144 * sec / 120));
        }
        var bus = Replayer.Run(folder, Network(), usePositions: usePositions).Modes[Mode.Bus];
        Assert.Equal(0, bus.Reversals);
        Assert.True(bus.OffM.Count > 8);
        var middle = bus.OffM.Order().ElementAt(bus.OffM.Count / 2);
        if (usePositions) Assert.InRange(middle, 0, 250);
        else Assert.InRange(middle, 350, 1000);
    }
}
