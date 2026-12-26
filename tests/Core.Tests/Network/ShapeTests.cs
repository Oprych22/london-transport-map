using Transport.Core.Network;

namespace Transport.Core.Tests.Network;

/// <summary>On these made-up maps one unit is 100 m: x to the east, y to the north.</summary>
public class ShapeTests
{
    const double UnitLat = 100 / 111_195.0;
    static readonly double UnitLon = UnitLat / Math.Cos(51.5 * Math.PI / 180);
    static LatLon At(double x, double y) => new(51.5 + y * UnitLat, x * UnitLon);
    static List<LatLon> Line(params (double X, double Y)[] points) => points.Select(p => At(p.X, p.Y)).ToList();
    static void Near(double expected, double actual) => Assert.InRange(actual, expected - 3, expected + 3);

    [Fact]
    public void Distance_is_in_metres() => Near(500, Geo.Metres(At(0, 0), At(3, 4)));

    [Fact]
    public void Stops_are_placed_along_the_shape()
    {
        var fit = ShapeFitter.Fit(Line((0, 0), (10, 0), (10, 10)), Line((0, 0.2), (5, -0.3), (10.2, 5)))!;

        Near(0, fit.StopDistances[0]);
        Near(500, fit.StopDistances[1]);
        Near(1500, fit.StopDistances[2]);
        Near(30, fit.WorstStopM);
    }

    [Fact]
    public void Distances_only_increase_on_a_loop_that_passes_one_stop_twice()
    {
        var loop = Line((0, 0), (10, 0), (10, 10), (0, 10), (0, 0), (-10, 0));
        var fit = ShapeFitter.Fit(loop, Line((0, 0), (10, 5), (0, 0), (-5, 0)))!;

        Near(0, fit.StopDistances[0]);
        Near(1500, fit.StopDistances[1]);
        Near(4000, fit.StopDistances[2]);
        Near(4500, fit.StopDistances[3]);
    }

    [Fact]
    public void Out_and_back_along_one_road_uses_each_side_in_turn()
    {
        var fit = ShapeFitter.Fit(Line((0, 0), (10, 0), (0, 0)), Line((2, 0), (8, 0), (7, 0), (1, 0)))!;
        Assert.Equal([200, 800, 1300, 1900], fit.StopDistances.Select(d => Math.Round(d / 10) * 10));
    }

    [Fact]
    public void A_stop_more_than_100_m_from_its_shape_does_not_fit() =>
        Assert.Null(ShapeFitter.Fit(Line((0, 0), (10, 0)), Line((0, 0), (5, 1.1), (10, 0))));

    [Fact]
    public void Stops_in_the_wrong_order_do_not_fit() =>
        Assert.Null(ShapeFitter.Fit(Line((0, 0), (10, 0)), Line((8, 0), (2, 0))));

    [Fact]
    public void A_path_follows_the_tracks_through_every_stop()
    {
        // Pieces in no order and in both directions, with a branch to the south at x = 10.
        var tracks = new TrackGraph([Line((10, 0), (20, 0)), Line((10, 0), (0, 0)), Line((10, -10), (10, 0)), Line((20, 0), (20, 10))]);

        var main = tracks.Path(Line((0, 0.5), (10, 0.5), (20, 9)), withinM: 100)!;
        Near(1000, main.StopDistances[1]);
        Near(2900, main.StopDistances[2]);
        Assert.All(main.Shape, p => Assert.True(p.Lat > 51.5 - 0.0001)); // never down the branch

        var branch = tracks.Path(Line((0, 0), (10, -9)), withinM: 100)!;
        Near(1900, branch.StopDistances[1]);
    }

    [Fact]
    public void A_path_starts_and_ends_at_its_first_and_last_stop()
    {
        var path = new TrackGraph([Line((0, 0), (100, 0))]).Path(Line((30, 0), (60, 0)), withinM: 100)!;
        Near(0, path.StopDistances[0]);
        Near(3000, path.StopDistances[1]);
        Near(3000, Geo.Length(path.Shape));
    }

    [Fact]
    public void Parallel_tracks_with_no_crossing_do_not_break_a_path()
    {
        // The stop at x = 5 is nearer the upper track, which goes no further.
        var tracks = new TrackGraph([Line((0, 0), (10, 0)), Line((4, 0.2), (6, 0.2))]);
        var path = tracks.Path(Line((0, 0), (5, 0.2), (10, 0)), withinM: 100)!;
        Near(500, path.StopDistances[1]);
    }

    [Fact]
    public void A_curve_into_the_last_stop_is_followed_to_its_end()
    {
        // Three sides of a square: the track passes 350 m from the last stop long before it gets there.
        var tracks = new TrackGraph([Line((0, 0), (10, 0), (10, 3.5), (5, 3.5))]);
        var path = tracks.Path(Line((0, 0), (5, 3.5)), withinM: 400)!;
        Near(1850, path.StopDistances[1]);
        Assert.InRange(path.WorstStopM, 0, 3);
    }

    [Fact]
    public void A_nearer_track_that_leads_nowhere_does_not_hide_the_right_one()
    {
        // Like Charing Cross: another branch passes right by the station, and the platforms are 180 m away.
        var tracks = new TrackGraph([Line((0, 0), (10, 0)), Line((5, 1.8), (5, 5))]);
        var path = tracks.Path(Line((0, 0), (5, 1.8), (10, 0)), withinM: 400)!;
        Near(500, path.StopDistances[1]);
    }

    [Fact]
    public void A_train_goes_round_the_loop_and_does_not_turn_back()
    {
        // Like Heathrow Terminal 4: the only way on, without reversing, is right round. Straight back is far shorter.
        var tracks = new TrackGraph([Line((0, 0), (10, 0)), Line((10, 0), (12, -2), (10, -4), (-5, -4), (-7, -2), (-5, 0), (0, 0))]);
        var stops = Line((0, 0), (8, 0), (11, -1), (5, 0)); // the second stop fixes the way in

        var train = tracks.Path(stops, withinM: 100)!;
        Assert.InRange(train.StopDistances[3] - train.StopDistances[2], 2500, 4000);

        var boat = tracks.Path(stops, withinM: 100, mayReverse: true)!;
        Assert.InRange(boat.StopDistances[3] - boat.StopDistances[2], 500, 800);
    }

    [Fact]
    public void A_train_turns_round_only_where_it_may()
    {
        var tracks = new TrackGraph([Line((0, 0), (10, 0))]);
        var stops = Line((0, 0), (10, 0), (5, 0));

        Assert.Null(tracks.Path(stops, withinM: 40));
        var path = tracks.Path(stops, withinM: 40, turnsAt: new HashSet<int> { 1 })!;
        Assert.Equal([0, 1000, 1500], path.StopDistances.Select(d => Math.Round(d / 10) * 10));
        Near(1500, Geo.Length(path.Shape));
    }

    [Fact]
    public void It_does_not_turn_where_it_can_go_on()
    {
        // To the last stop it is 1.6 km back, and 2.5 km on by the loop.
        var tracks = new TrackGraph([Line((0, 0), (10, 0)), Line((10, 0), (12, -2), (10, -4), (-5, -4), (-7, -2), (-5, 0), (0, 0))]);
        var stops = Line((0, 0), (10, 0), (-6, -1));

        Assert.Equal(tracks.Path(stops, withinM: 40)!.StopDistances, tracks.Path(stops, withinM: 40, turnsAt: new HashSet<int> { 1 })!.StopDistances);
    }

    [Fact]
    public void A_refused_way_tries_tracks_farther_from_the_stop()
    {
        // Two tracks through a wide station, 150 m apart. From the one nearest to the given place it is 4 km to the last stop, from the other one 1 km.
        var tracks = new TrackGraph([Line((0, 0), (5, 0), (20, 0), (20, 10), (10, 10), (10, 5)), Line((0, 0), (1, 1.5), (10, 1.5), (10, 5))]);
        var stops = Line((0, 0), (5, 0), (10, 5));

        Assert.True(tracks.Path(stops, withinM: 400)!.StopDistances[^1] > 4000);
        Near(1430, tracks.Path(stops, withinM: 400, accept: way => way.StopDistances[^1] < 2000)!.StopDistances[^1]);
        Assert.Null(tracks.Path(stops, withinM: 400, accept: _ => false));
    }

    [Fact]
    public void Tracks_that_do_not_join_give_no_path()
    {
        var tracks = new TrackGraph([Line((0, 0), (4, 0)), Line((6, 0), (10, 0))]);
        Assert.Null(tracks.Path(Line((0, 0), (10, 0)), withinM: 100));
        Assert.Null(tracks.Path(Line((0, 0), (3, 5)), withinM: 100));
    }

    [Fact]
    public void A_route_knows_where_a_distance_is()
    {
        var route = new Route("r", "l", Mode.Bus, "outbound", Line((0, 0), (10, 0), (10, 10)), [new("a", 0, 0), new("b", 1, 2000)], ShapeSource.Tfl);

        void Same(LatLon expected, LatLon actual) => Assert.InRange(Geo.Metres(expected, actual), 0, 3);
        Same(At(0, 0), route.At(-50));
        Same(At(5, 0), route.At(500));
        Same(At(10, 5), route.At(1500));
        Same(At(10, 10), route.At(9999));
        Near(2000, route.LengthM);
    }
}
