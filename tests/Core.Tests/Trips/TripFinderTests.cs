using Transport.Core.Estimating;
using Transport.Core.Feeds;
using Transport.Core.Network;
using Transport.Core.Tracking;
using Transport.Core.Trips;
using static Transport.Core.Tests.Made;

namespace Transport.Core.Tests.Trips;

public class TripFinderTests
{
    const int KmByBus = 257; // seconds, guessed
    static readonly Route Out = Route("9/outbound/0", Mode.Bus, "a0 b1 c2 d3 e4");
    static readonly Route Back = Route("9/inbound/0", Mode.Bus, "e4 d3 c2 b1 a0");
    static readonly Route Dlr = Route("dlr/outbound/0", Mode.Dlr, "a0 b1 c2 d3 e4");

    static IReadOnlySet<string> From(params string[] stops) => stops.ToHashSet();
    static Dictionary<string, int> To(params string[] stops) => stops.ToDictionary(s => s.TrimEnd([.. "0123456789"]), s => s.Length > 1 ? int.Parse(s[1..], null) : 0);
    static TripFinder Finder(params Route[] routes) => new(routes, new RunTimes(), id => $"{id.ToUpperInvariant()} Street");

    /// <summary>What the finder makes of these rows, by way of the tracker as in real use.</summary>
    static IReadOnlyList<DirectTrip> Trips(Route[] routes, IEnumerable<Prediction> rows, IReadOnlySet<string> from, Dictionary<string, int> to)
    {
        var vehicles = new VehicleTracker(routes, new RunTimes()).Update(rows.ToList(), new Dictionary<string, LineStatus>(), Noon);
        Assert.NotEmpty(vehicles);
        return Finder(routes).Find(vehicles, from, to, Noon);
    }
    static double In(DateTimeOffset at) => (at - Noon).TotalSeconds;

    [Fact]
    public void Gives_the_feeds_own_time_at_the_destination()
    {
        var trip = Assert.Single(Trips([Out], Rows("9", Mode.Bus, "X", "b300 c500 d720"), From("b"), To("d")));
        Assert.Equal(("X", "b", "d", 720.0, 0, false), (trip.VehicleKey, trip.Board.StopId, trip.AlightStopId, In(trip.ArrivesAt), trip.WalkMin, trip.About));
    }

    [Fact]
    public void Destination_before_your_stop_is_not_a_trip()
    {
        Assert.Empty(Trips([Out, Back], Rows("9", Mode.Bus, "X", "b300 c500 d720"), From("d"), To("b")));
        Assert.Empty(Trips([Out, Back], Rows("9", Mode.Bus, "X", "c100 d300"), From("d"), To("a"))); // passed long ago
        Assert.Empty(Trips([Out], Rows("9", Mode.Bus, "X", "b300 c500"), From("b"), To("b")));
    }

    [Fact]
    public void Loop_that_passes_your_stop_twice_offers_only_what_comes_before_the_destination()
    {
        var loop = Made.Route("9/outbound/0", Mode.Bus, "a0 b1 c2 a3 d4");
        var rows = Rows("9", Mode.Bus, "X", "a60 b300 c600 a900 d1200");
        Assert.Equal([60.0], Trips([loop], rows, From("a"), To("c")).Select(t => In(t.Board.Expected)));
        Assert.Equal([60.0, 900.0], Trips([loop], rows, From("a"), To("d")).Select(t => In(t.Board.Expected)));
    }

    [Fact]
    public void Beyond_the_last_prediction_adds_usual_times_and_is_about()
    {
        var trip = Assert.Single(Trips([Out], Rows("9", Mode.Bus, "X", "b300 c500", to: "e"), From("b"), To("e")));
        Assert.True(trip.About);
        Assert.Equal(500 + 2 * KmByBus, In(trip.ArrivesAt), 1.0);
    }

    [Fact]
    public void Short_running_train_is_not_offered_past_its_end()
    {
        var rows = Rows("dlr", Mode.Dlr, null, "a60 b170", to: "c");
        Assert.Empty(Trips([Dlr], rows, From("a"), To("d")));
        Assert.True(Assert.Single(Trips([Dlr], rows, From("a"), To("c"))).About);
    }

    static IEnumerable<Prediction> Named(string destination, string calls) => Rows("9", Mode.Bus, "X", calls).Select(r => r with { DestinationName = destination });

    [Fact]
    public void Bus_turned_short_by_name_is_not_offered_past_its_end()
    {
        Assert.Empty(Trips([Out], Named("C Street", "a60 b300"), From("a"), To("d")));
        Assert.Single(Trips([Out], Named("C Street", "a60 b300"), From("a"), To("c")));
        Assert.Single(Trips([Out], Named("E Street", "a60 b300"), From("a"), To("e")));
    }

    [Theory]
    [InlineData("Check Front of Train"), InlineData("")]
    public void Unknown_end_is_offered_only_as_far_as_it_is_predicted(string destination)
    {
        Assert.Empty(Trips([Out], Named(destination, "a60 b300"), From("a"), To("c")));
        Assert.False(Assert.Single(Trips([Out], Named(destination, "a60 b300"), From("a"), To("b"))).About);
    }

    [Fact]
    public void Destination_that_is_on_no_stop_of_the_route_is_an_unknown_end() =>
        Assert.Empty(Trips([Out], Rows("9", Mode.Bus, "X", "a60 b300", to: "elsewhere"), From("a"), To("c")));

    [Fact]
    public void Stop_left_out_between_two_predicted_ones_is_not_offered() =>
        Assert.Empty(Trips([Out], Rows("9", Mode.Bus, "X", "a60 b300 d800 e1100", to: "e"), From("a"), To("c")));

    static TrackedVehicle Vehicle(IReadOnlyList<Prediction> ahead, Route? route = null, LinkQuality link = LinkQuality.ById) =>
        new("X", 0, route, ahead, route is null ? [] : ahead.Select(a => route.Stops.ToList().FindIndex(s => s.StopId == a.StopId)).ToList(), new Dictionary<string, DateTimeOffset>(), link, Noon);

    [Fact]
    public void Ambiguous_link_is_about()
    {
        var rows = Rows("dlr", Mode.Dlr, null, "a60 b170", to: "e");
        Assert.True(Assert.Single(Finder(Dlr).Find([Vehicle(rows, Dlr, LinkQuality.Ambiguous)], From("a"), To("b"), Noon)).About);
        Assert.False(Assert.Single(Finder(Dlr).Find([Vehicle(rows, Dlr, LinkQuality.Linked)], From("a"), To("b"), Noon)).About);
    }

    [Fact]
    public void Vehicle_without_a_route_is_offered_between_predicted_stops_only()
    {
        var lost = Vehicle(Rows("77", Mode.Bus, "X", "a60 b300", to: "c"));
        Assert.Single(Finder(Out).Find([lost], From("a"), To("b"), Noon));
        Assert.Empty(Finder(Out).Find([lost], From("a"), To("c"), Noon));
    }

    [Fact]
    public void Next_trip_of_a_bus_is_offered()
    {
        IEnumerable<Prediction> Trip(string id, IEnumerable<Prediction> rows) => rows.Select(r => r with { TripId = id });
        var trip = Assert.Single(Trips([Out, Back], [.. Trip("1", Rows("9", Mode.Bus, "X", "d60 e180")), .. Trip("2", Rows("9", Mode.Bus, "X", "e300 d500", "inbound", to: "a"))], From("d"), To("a")));
        Assert.Equal(("X", 500.0, true), (trip.VehicleKey, In(trip.Board.Expected), trip.About));
        Assert.Equal(500 + 3 * KmByBus, In(trip.ArrivesAt), 1.0);
    }

    [Fact]
    public void Gets_off_where_arrival_plus_walk_is_earliest()
    {
        var rows = Rows("9", Mode.Bus, "X", "a60 b300 c600 d900");
        Assert.Equal("b", Assert.Single(Trips([Out], rows, From("a"), To("b4", "c0", "d0"))).AlightStopId); // 9 min against 10
        Assert.Equal("c", Assert.Single(Trips([Out], rows, From("a"), To("b6", "c0", "d0"))).AlightStopId);
        Assert.Equal("c", Assert.Single(Trips([Out], rows, From("a"), To("b5", "c0"))).AlightStopId); // the same time, less to walk
    }

    [Fact]
    public void Already_left_is_not_offered()
    {
        var rows = Rows("dlr", Mode.Dlr, null, "a60 b170", to: "e");
        rows[0] = rows[0] with { Expected = Noon.AddSeconds(-30), ExpectedDeparture = Noon.AddSeconds(20) };
        Assert.Single(Finder(Dlr).Find([Vehicle(rows, Dlr)], From("a"), To("b"), Noon));
        rows[0] = rows[0] with { ExpectedDeparture = Noon.AddSeconds(-1) };
        Assert.Empty(Finder(Dlr).Find([Vehicle(rows, Dlr)], From("a"), To("b"), Noon));
    }

    [Fact]
    public void Two_tube_trains_under_one_number_are_never_one_trip()
    {
        // Two branches join at c. One train is at p on the first, one at c on the way from the second.
        Route[] line = [Route("northern/outbound/0", Mode.Tube, "p0 q1 r2 s3 f4 h5"), Route("northern/outbound/1", Mode.Tube, "c0 d1 e2 f3 h4")];
        var rows = Rows("northern", Mode.Tube, "5", "p84 c180 q216 d313 r357 e450 s475 f596 h700", to: "h");
        Assert.DoesNotContain(Trips(line, rows, From("p", "q", "c"), To("c", "d", "e")), t => t.Board.StopId is "p" or "q");
        // Here one route takes nearly all rows, and the time at f is the other train's.
        Assert.Empty(Trips(line, Rows("northern", Mode.Tube, "5", "p84 q216 r357 s475 e476 f596", to: "h"), From("p"), To("f")));
    }

    [Fact]
    public void A_tube_train_whose_route_nobody_knows_is_not_offered()
    {
        var lost = Vehicle(Rows("northern", Mode.Tube, "5", "a60 b300", to: "c"));
        Assert.Empty(Finder(Out).Find([lost], From("a"), To("b"), Noon));
    }

    [Theory]
    [InlineData("C Street", "c"), InlineData("C", "c")] // "Putney" on the way to "Putney Bridge"
    public void A_blind_that_begins_the_name_of_the_end_and_is_a_stop_on_the_way_ends_there(string blind, string end)
    {
        var finder = new TripFinder([Out], new RunTimes(), id => id switch { "c" => "C Street", "e" => "C Street Bridge", _ => id });
        var bus = Vehicle(Named(blind, "a60 b300").ToList(), Out);
        Assert.Single(finder.Find([bus], From("a"), To(end), Noon));
        Assert.Empty(finder.Find([bus], From("a"), To("e"), Noon));
    }

    [Fact]
    public void Only_what_the_feed_still_lists_is_offered_and_at_its_own_time()
    {
        var bus = Vehicle(Rows("9", Mode.Bus, "X", "a60 b300 d700"), Out);
        Assert.Empty(Finder(Out).Find([bus], From("a"), To("b"), Noon, r => r.StopId == "a" ? null : r));
        Assert.Empty(Finder(Out).Find([bus], From("a"), To("b"), Noon, r => r.StopId == "b" ? null : r));
        var trip = Assert.Single(Finder(Out).Find([bus], From("a"), To("b"), Noon, r => r with { Expected = r.Expected.AddSeconds(-20) }));
        Assert.Equal((40.0, 300.0), (In(trip.Board.Expected), In(trip.ArrivesAt))); // leaves by the feed, arrives by the later of the two
    }

    [Fact]
    public void Age_is_that_of_the_older_of_the_two_rows()
    {
        var rows = Rows("9", Mode.Bus, "X", "a60 b300");
        rows[1] = rows[1] with { AsOf = Noon.AddSeconds(-40) };
        Assert.Equal(-40, In(Assert.Single(Finder(Out).Find([Vehicle(rows, Out)], From("a"), To("b"), Noon)).AsOf));
    }

    [Fact]
    public void Lines_between_need_the_right_order()
    {
        var finder = Finder(Out, Dlr, Route("77/outbound/0", Mode.Bus, "d0 a1"));
        Assert.Equal(["9", "dlr"], finder.LinesBetween(From("a"), From("d")).Order());
        Assert.Equal(["77"], finder.LinesBetween(From("d"), From("a")));
        Assert.Empty(finder.LinesBetween(From("e"), From("e")));
    }
}
