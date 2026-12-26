using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Transport.App.Polling;
using Transport.Core;
using Transport.Core.Feeds;
using static Transport.App.Tests.Polling.Stub;

namespace Transport.App.Tests.Polling;

public sealed class LivePictureTests
{
    static readonly IReadOnlyList<Prediction> Bus = CountdownParser.Parse(Body(Countdown(Noon, ("b", 60), ("c", 180), ("d", 300)))).Rows;
    static readonly IReadOnlyList<Prediction> Train = UnifiedArrivalsParser.Parse(Body(Tube(Noon, ("w", 60), ("x", 180), ("y", 300)))).Rows;
    static IReadOnlyDictionary<string, LineStatus> Says(int severity, string line = "victoria", string mode = "tube") => LineStatusParser.Parse(Body(Status(severity, line, mode)));

    [Fact]
    public void A_running_line_gives_moving_vehicles_and_a_closed_one_none()
    {
        var picture = new LivePicture(MadeNetwork());
        picture.Replace("countdown", Bus);
        picture.Replace("tube", Train);
        picture.SetStatuses(Says(10), Noon);
        picture.Step(Noon);
        Assert.Equal(["BUS1", "victoria/101"], picture.Paths.Keys.Order());
        var (path, vehicle, _) = picture.Paths["victoria/101"];
        Assert.True(path.Points[^1].DistanceM > path.Points[0].DistanceM);
        Assert.Equal("victoria", vehicle.Route!.LineId);

        picture.SetStatuses(Says(4), Noon);
        picture.Step(Noon.AddSeconds(5));
        Assert.Equal(["BUS1"], picture.Paths.Keys);
    }

    [Fact]
    public void Christmas_Day_gives_no_tube_paths()
    {
        var network = NetworkOf("bakerloo", "central", "circle", "district", "jubilee", "metropolitan", "northern", "piccadilly", "victoria");
        using var tube = File.OpenRead("fixtures/2026-12-25-closed/arr-tube.json");
        using var status = File.OpenRead("fixtures/2026-12-25-closed/line-status.json");
        var rows = UnifiedArrivalsParser.Parse(tube).Rows;
        var picture = new LivePicture(network(rows));
        picture.Replace("tube", rows);
        var at = rows.Max(r => r.AsOf);
        picture.SetStatuses(LineStatusParser.Parse(status), at);
        picture.Step(at);
        Assert.Empty(picture.Paths);
        // The same rows on lines that run do give trains, so it is the status that hides them.
        picture.SetStatuses(rows.Select(r => r.LineId).Distinct().ToDictionary(l => l, l => new LineStatus(l, Mode.Tube, [10], "Good Service")), at);
        picture.Step(at);
        Assert.NotEmpty(picture.Paths);

        // One route for each line, through the first stop its rows name.
        static Func<IReadOnlyList<Prediction>, Transport.App.Network.NetworkStore> NetworkOf(params string[] lines) => rows => new([], [], lines.Select(line =>
        {
            var stop = rows.FirstOrDefault(r => r.LineId == line)?.StopId ?? line;
            var direction = rows.FirstOrDefault(r => r.LineId == line)?.Direction ?? "outbound";
            return new Transport.Core.Network.Route($"{line}/{direction}/0", line, Mode.Tube, direction, [new(51.5, 0), new(51.5, 0.01), new(51.5, 0.02)],
                [new($"{line}-before", 0, 0), new(stop, 1, 692), new($"{line}-after", 2, 1384)], Transport.Core.Network.ShapeSource.Osm);
        }).ToList());
    }

    [Fact]
    public void No_rail_is_drawn_before_its_own_line_has_a_status_but_buses_are()
    {
        var picture = new LivePicture(MadeNetwork());
        picture.Replace("countdown", Bus);
        picture.Replace("tube", Train);
        picture.Step(Noon);
        Assert.Equal(["BUS1"], picture.Paths.Keys);
        picture.SetStatuses(Says(10, "central"), Noon);
        picture.Step(Noon.AddSeconds(5));
        Assert.Equal(["BUS1"], picture.Paths.Keys);
        Assert.Equal(["victoria"], picture.WithoutStatus);
        picture.SetStatuses(new Dictionary<string, LineStatus> { ["victoria"] = new("victoria", Mode.Tube, [], "") }, Noon); // says nothing
        picture.Step(Noon.AddSeconds(7));
        Assert.Equal(["BUS1"], picture.Paths.Keys);
        picture.SetStatuses(Says(10), Noon);
        picture.Step(Noon.AddSeconds(10));
        Assert.Contains("victoria/101", picture.Paths.Keys);
    }

    [Fact]
    public void A_line_missing_from_a_status_answer_keeps_the_status_it_had()
    {
        var picture = new LivePicture(MadeNetwork());
        picture.Replace("tube", Train);
        picture.SetStatuses(Says(4), Noon);
        picture.SetStatuses(Says(10, "central"), Noon);
        picture.Step(Noon);
        Assert.Empty(picture.Paths);
        Assert.Equal(["central", "victoria"], picture.Statuses.Keys.Order());
    }

    [Fact]
    public void Replacing_one_source_leaves_the_others_and_old_rows_dim_and_go()
    {
        var picture = new LivePicture(MadeNetwork());
        IReadOnlyList<Prediction> slow = CountdownParser.Parse(Body(Countdown(Noon, ("b", 600), ("c", 1200)))).Rows;
        picture.Replace("countdown", slow);
        picture.Step(Noon);
        Assert.False(picture.Paths["BUS1"].Path.Dimmed);
        picture.Replace("tube", []);
        picture.Step(Noon.AddSeconds(121));
        Assert.True(picture.Paths["BUS1"].Path.Dimmed);
        picture.Step(Noon.AddSeconds(601));
        Assert.Empty(picture.Paths);
    }

    [Fact]
    public void Rows_are_found_by_stop_or_by_platform()
    {
        var picture = new LivePicture(MadeNetwork());
        picture.Replace("countdown", Bus);
        picture.Replace("tube", [Train[0] with { StopId = "w-platform" }, Train[1]]);
        Assert.Equal(["b", "w-platform"], picture.ForStops(new HashSet<string> { "b", "w" }).Select(r => r.StopId).Order());
        Assert.Equal(["w-platform"], picture.ForStops(new HashSet<string> { "w-platform" }).Select(r => r.StopId));
    }

    [Fact]
    public void Steps_5_s_after_news_and_every_15_s_without()
    {
        var picture = new LivePicture(MadeNetwork());
        Assert.True(picture.StepIfDue(Noon));
        Assert.False(picture.StepIfDue(Noon.AddSeconds(5)));
        picture.Replace("countdown", Bus);
        Assert.True(picture.StepIfDue(Noon.AddSeconds(10)));
        Assert.False(picture.StepIfDue(Noon.AddSeconds(15)));
        Assert.False(picture.StepIfDue(Noon.AddSeconds(20)));
        Assert.True(picture.StepIfDue(Noon.AddSeconds(25)));
    }

    [Fact]
    public void A_status_is_forgotten_after_an_hour()
    {
        var picture = new LivePicture(MadeNetwork());
        picture.SetStatuses(Says(10), Noon);
        IReadOnlyList<Prediction> Later(double min) => UnifiedArrivalsParser.Parse(Body(Tube(Noon.AddMinutes(min), ("w", 60), ("x", 180)))).Rows;
        picture.Replace("tube", Later(59));
        picture.Step(Noon.AddMinutes(59));
        Assert.Single(picture.Paths);
        picture.Replace("tube", Later(61));
        picture.Step(Noon.AddMinutes(61));
        Assert.Empty(picture.Paths);
        Assert.Empty(picture.Statuses);
    }

    [Fact]
    public void A_vehicle_that_cannot_be_placed_is_left_out_and_counted()
    {
        var picture = new LivePicture(MadeNetwork());
        picture.Replace("countdown", Bus);
        picture.Replace("other", [Bus[0] with { VehicleId = "BAD", Expected = DateTimeOffset.MinValue }, Bus[1] with { VehicleId = "BAD" }]);
        picture.Step(Noon);
        Assert.Contains("BUS1", picture.Paths.Keys);
        Assert.Equal(1, picture.Faults);
    }

    [Fact]
    public async Task After_a_step_that_fails_the_next_ones_work_again()
    {
        var clock = new FakeTimeProvider(Noon);
        var picture = new LivePicture(MadeNetwork());
        picture.Replace("countdown", [Bus[0] with { Expected = DateTimeOffset.MaxValue, Expires = DateTimeOffset.MaxValue }]);
        picture.Step(Noon);
        picture.Replace("countdown", []);
        Assert.ThrowsAny<Exception>(() => picture.Step(Noon.AddSeconds(5)));

        picture.Replace("countdown", [Bus[0] with { Expected = DateTimeOffset.MaxValue, Expires = DateTimeOffset.MaxValue }]);
        picture.Step(Noon.AddSeconds(6));
        picture.Replace("countdown", []);
        using var stepper = new PictureStepper(picture, clock, NullLogger<PictureStepper>.Instance);
        await stepper.StartAsync(default);
        for (var i = 0; i < 100 && picture.SteppedAt < Noon.AddSeconds(20); i++) { clock.Advance(TimeSpan.FromSeconds(1)); await Task.Delay(5); }
        await stepper.StopAsync(default);
        Assert.True(picture.SteppedAt >= Noon.AddSeconds(20));
    }

    [Fact]
    public void A_train_listed_long_before_it_leaves_is_followed_but_drawn_only_when_it_is_about_to()
    {
        var network = new Transport.App.Network.NetworkStore([], [], [new("mildmay/outbound/0", "mildmay", Mode.Overground, "outbound", [new(51.5, 0), new(51.5, 0.02)],
            [new("p", 0, 0), new("q", 1, 700), new("r", 2, 1380)], Transport.Core.Network.ShapeSource.Osm)]);
        var picture = new LivePicture(network);
        IReadOnlyList<Prediction> Listed(DateTimeOffset asOf, double late) => [.. new[] { ("p", 20.0), ("q", 22), ("r", 24) }.Select(c => new Prediction("arrivaldepartures", Mode.Overground, "mildmay", "mildmay", null, null, c.Item1, null, "r", "R", null, null,
            Noon.AddMinutes(c.Item2 + late), Noon.AddMinutes(c.Item2 + late), null, Noon.AddMinutes(c.Item2 + late), asOf, true, false, Starts: c.Item1 == "p"))];
        void Step(double min, double late = 0) { picture.Replace("x", Listed(Noon.AddMinutes(min), late)); picture.SetStatuses(Says(10, "mildmay", "overground"), Noon.AddMinutes(min)); picture.Step(Noon.AddMinutes(min)); }

        Step(0);
        Assert.Single(picture.Vehicles);
        Assert.Empty(picture.Paths);
        Step(18);
        var key = Assert.Single(picture.Paths).Key;
        Step(18.5, late: 1.4); // held up: it was there, and stays
        Step(19, late: 2.8);
        Step(19.2, late: 4.1);
        Assert.Equal(key, Assert.Single(picture.Paths).Key);
    }

    [Fact]
    public void New_positions_are_news()
    {
        var picture = new LivePicture(MadeNetwork());
        picture.StepIfDue(Noon);
        picture.SetPositions([]);
        Assert.True(picture.StepIfDue(Noon.AddSeconds(5)));
    }

    [Fact]
    public void A_call_has_its_place_on_the_route_only_when_it_is_of_the_trip_the_vehicle_is_on()
    {
        var picture = new LivePicture(MadeNetwork());
        picture.Replace("countdown", Bus);
        picture.Step(Noon);
        var (route, metres) = picture.CallOf("BUS1", Bus[1])!; // at c
        Assert.Equal("9/outbound/0", route);
        Assert.InRange(metres, 1950, 2050);
        Assert.NotNull(picture.CallOf("BUS1", Bus[1] with { Expected = Bus[1].Expected.AddSeconds(60) })); // a newer answer
        Assert.Null(picture.CallOf("BUS1", Bus[1] with { TripId = "the next one" }));
        Assert.Null(picture.CallOf("BUS1", Bus[1] with { Expected = Bus[1].Expected.AddMinutes(30) })); // round again
        Assert.Null(picture.CallOf("BUS1", Bus[1] with { Direction = "inbound" }));
        Assert.Null(picture.CallOf("BUS2", Bus[1]));
    }

    [Fact]
    public void A_call_says_when_the_bus_is_measured_waiting_to_begin_there()
    {
        var network = MadeNetwork();
        var first = network.Routes.First(r => r.Id == "9/outbound/0");
        var spot = first.At(first.Stops[0].DistanceM + 60);
        List<Prediction> rows = [Bus[1] with { StopId = first.Stops[0].StopId, Expected = Noon.AddSeconds(90) }, Bus[1] with { Expected = Noon.AddSeconds(400) }];
        bool[] Waits(double sec)
        {
            var picture = new LivePicture(network);
            picture.Replace("countdown", rows);
            picture.SetPositions([new("BUS1", "9", spot.Lat, spot.Lon, Noon, "outbound")]);
            picture.Step(Noon.AddSeconds(sec));
            return [.. rows.Select(r => picture.CallOf("BUS1", r)!.Waits)];
        }
        Assert.Equal([true, false], Waits(0));
        Assert.Equal([false, false], Waits(95)); // it should have left, and nobody knows
    }
}
