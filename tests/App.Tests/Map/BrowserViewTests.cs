using Transport.App.Map;
using Transport.Core;

namespace Transport.App.Tests.Map;

public class BrowserViewTests
{
    static readonly DateTimeOffset Noon = new(2027, 1, 5, 12, 0, 0, TimeSpan.Zero);
    /// <summary>0.1 degrees each way: the border is 0.02 degrees.</summary>
    static readonly MapView City = new(51.45, -0.15, 51.55, -0.05, 14, null);

    /// <summary>13 points, 10 m a step.</summary>
    static Placed At(string key, double lon, int sec = 0, long trip = 1, double metres = 1000, string route = "r") =>
        new(new(key, trip, route, Noon.AddSeconds(sec).ToUnixTimeMilliseconds(), [.. Enumerable.Range(0, 13).Select(i => metres + i * 10.0)], "est", Noon.ToUnixTimeMilliseconds()),
            Mode.Tube, 51.5, lon, 51.5, lon);
    static MapPicture Picture(int sec, params Placed[] all) => new(Noon.AddSeconds(sec), all.ToDictionary(p => p.Vehicle.K));
    static string[] Keys(Changes changes) => [.. changes.Vehicles.Select(v => v.K).Order()];

    [Fact]
    public void Only_vehicles_in_view_and_a_fifth_around_it_are_sent_all_at_once_first()
    {
        var first = new BrowserView().Next(Picture(0, At("in", -0.1), At("border", -0.035), At("out", -0.025)), City, Noon)!;
        Assert.True(first.Full);
        Assert.Equal(["border", "in"], Keys(first));
    }

    [Fact]
    public void An_empty_map_is_sent_too_as_the_browser_waits_for_the_first_one()
    {
        var first = new BrowserView().Next(Picture(0), City, Noon)!;
        Assert.True(first.Full);
        Assert.Empty(first.Vehicles);
    }

    [Fact]
    public void Close_up_the_border_is_wide_enough_for_a_whole_train()
    {
        var street = new MapView(51.4995, -0.1005, 51.5005, -0.0995, 18.5, null); // 70 m wide
        Assert.Equal(["near"], Keys(new BrowserView().Next(Picture(0, At("near", -0.0965), At("far", -0.09)), street, Noon)!));
    }

    [Fact]
    public void Moving_the_map_sends_what_is_newly_in_view_and_names_what_is_not_any_more()
    {
        var browser = new BrowserView();
        var picture = Picture(0, At("west", -0.16), At("both", -0.06), At("east", 0.03));
        browser.Next(picture, City, Noon);
        var moved = browser.Next(picture, City with { West = -0.05, East = 0.05 }, Noon.AddSeconds(1))!;
        Assert.False(moved.Full);
        Assert.Equal(["east"], Keys(moved));
        Assert.Equal(["west"], moved.Gone);
        Assert.Null(browser.Next(picture, City with { West = -0.05, East = 0.05 }, Noon.AddSeconds(2)));
    }

    [Fact]
    public void A_new_report_goes_out_at_once_also_when_the_path_is_as_before()
    {
        static Placed Bus(int sec, double metres, double at) => At("a", -0.1, sec, metres: metres) is var p ? p with { Vehicle = p.Vehicle with { How = "gps", P = at } } : p;
        var browser = new BrowserView();
        browser.Next(Picture(0, Bus(0, 1000, 900)), City, Noon);
        Assert.Null(browser.Next(Picture(5, Bus(5, 1010, 900)), City, Noon.AddSeconds(5)));
        Assert.Equal(["a"], Keys(browser.Next(Picture(5, Bus(5, 1010, 960)), City, Noon.AddSeconds(6))!));
    }

    [Fact]
    public void A_path_goes_out_again_after_15_s_and_not_before()
    {
        var browser = new BrowserView();
        browser.Next(Picture(0, At("a", -0.1)), City, Noon);
        Assert.Null(browser.Next(Picture(5, At("a", -0.1, 5, metres: 1010)), City, Noon.AddSeconds(5)));
        Assert.Null(browser.Next(Picture(10, At("a", -0.1, 10, metres: 1020)), City, Noon.AddSeconds(10)));
        Assert.Equal(["a"], Keys(browser.Next(Picture(15, At("a", -0.1, 15, metres: 1030)), City, Noon.AddSeconds(15))!));
        Assert.Null(browser.Next(Picture(20, At("a", -0.1, 20, metres: 1040)), City, Noon.AddSeconds(20)));
    }

    [Theory]
    [InlineData(1, "r", 1700.0)] // jumped
    [InlineData(1, "r", 400.0)]
    [InlineData(2, "r", 1010.0)] // turned round
    [InlineData(1, "s", 1010.0)] // on another route
    public void A_jump_a_new_trip_and_another_route_do_not_wait(long trip, string route, double metres)
    {
        var browser = new BrowserView();
        browser.Next(Picture(0, At("a", -0.1)), City, Noon);
        Assert.Equal(["a"], Keys(browser.Next(Picture(5, At("a", -0.1, 5, trip, metres, route)), City, Noon.AddSeconds(5))!));
    }

    [Fact]
    public void A_vehicle_that_is_no_more_is_named_at_once_and_only_once()
    {
        var browser = new BrowserView();
        browser.Next(Picture(0, At("a", -0.1)), City, Noon);
        var next = browser.Next(Picture(5), City, Noon.AddSeconds(5))!;
        Assert.Equal((0, "a"), (next.Vehicles.Count, Assert.Single(next.Gone)));
        Assert.Null(browser.Next(Picture(10), City, Noon.AddSeconds(10)));
    }

    [Fact]
    public void The_chosen_vehicle_is_sent_wherever_it_is()
    {
        var browser = new BrowserView();
        var picture = Picture(0, At("a", -0.1), At("far", 0.5));
        browser.Next(picture, City, Noon);
        Assert.Equal(["far"], Keys(browser.Next(picture, City with { Chosen = "far" }, Noon)!));
        Assert.Equal(["far"], browser.Next(picture, City, Noon)!.Gone);
    }

    [Fact]
    public void Below_zoom_11_a_path_has_two_points_a_minute_apart_and_coming_closer_sends_them_all()
    {
        var browser = new BrowserView();
        var picture = Picture(0, At("a", -0.1));
        var far = browser.Next(picture, City with { Zoom = 10.9 }, Noon)!;
        Assert.Equal((60, 1000.0, 1120.0), (far.StepSec, far.Vehicles[0].M[0], far.Vehicles[0].M[1]));
        Assert.Equal(2, far.Vehicles[0].M.Length);
        var near = browser.Next(picture, City with { Zoom = 11 }, Noon)!;
        Assert.Equal((5, 13), (near.StepSec, near.Vehicles[0].M.Length));
        Assert.Null(browser.Next(picture, City with { Zoom = 10 }, Noon)); // what it has is better than enough
    }

    [Theory]
    [InlineData("""{"type":"view","bbox":[-0.15,51.45,-0.05,51.55],"zoom":14}""", true)]
    [InlineData("""{"type":"view","bbox":[-0.15,51.45,-0.05,51.55],"zoom":14,"chosen":"victoria/101"}""", true)]
    [InlineData("""{"type":"view","bbox":[-0.05,51.45,-0.15,51.55],"zoom":14}""", false)]
    [InlineData("""{"type":"view","bbox":[-0.15,51.55,-0.05,51.45],"zoom":14}""", false)]
    [InlineData("""{"type":"view","bbox":[-0.15,51.45,-0.05],"zoom":14}""", false)]
    [InlineData("""{"type":"view","bbox":[-0.15,51.45,-0.05,"51.55"],"zoom":14}""", false)]
    [InlineData("""{"type":"view","bbox":[-0.15,51.45,-0.05,1e999],"zoom":14}""", false)]
    [InlineData("""{"type":"view","bbox":[-0.15,51.45,-0.05,51.55]}""", false)]
    [InlineData("""{"type":"view","bbox":[-0.15,51.45,-0.05,51.55],"zoom":14,"chosen":5}""", false)]
    [InlineData("""{"type":"view","zoom":14}""", false)]
    public void A_view_is_read_only_when_it_makes_sense(string text, bool good)
    {
        var view = MapView.Read(System.Text.Json.JsonDocument.Parse(text).RootElement);
        Assert.Equal(good, view is not null);
        if (view is not null) Assert.Equal((51.45, -0.15, 51.55, -0.05, 14.0), (view.South, view.West, view.North, view.East, view.Zoom));
    }

    /// <summary>The next path starts where the server had the vehicle, so a browser that misses the turn of a plan would see it leap.</summary>
    [Theory]
    [InlineData(14.0, 10.0)]
    [InlineData(10.0, 50.0)]
    public void Each_path_starts_where_the_last_one_sent_had_the_vehicle_though_its_times_are_revised(double zoom, double within)
    {
        var random = new Random(7);
        for (var run = 0; run < 100; run++)
        {
            var (browser, plan) = (new BrowserView(), new Func<DateTimeOffset, double>(_ => 0));
            Transport.Core.Estimating.Path? path = null;
            MapVehicle? had = null;
            for (var sec = 0; sec < 600; sec += 5)
            {
                var now = Noon.AddSeconds(sec);
                if (sec == 0 || sec % 30 == 5) // not when a path goes out anyway
                {
                    // Stands for a while, then runs at 12 m/s: each answer moves the time it leaves by up to 20 s.
                    var leaves = Noon.AddSeconds(sec / 120 * 120 + 40 + random.Next(-20, 20));
                    var from = sec / 120 * 700.0;
                    plan = t => from + Math.Clamp((t - leaves).TotalSeconds * 12, 0, 700);
                }
                path = Transport.Core.Estimating.Motion.Next(path, "a", 1, new(plan(now), Transport.Core.Estimating.Method.Predicted, now, null), plan, now)!;
                var placed = new Placed(new("a", path.Jumped ? sec : 1, "r", now.ToUnixTimeMilliseconds(), [.. path.Points.Select(p => p.DistanceM)], "est", 0), Mode.Tube, 51.5, -0.1, 51.5, -0.1);
                if (browser.Next(new(now, new Dictionary<string, Placed> { ["a"] = placed }), City with { Zoom = zoom }, now) is null) continue;
                if (had is not null && !path.Jumped)
                {
                    var step = Math.Min((placed.Vehicle.T - had.T) / 5000.0, 12);
                    Assert.InRange(placed.Vehicle.M[0] - (had.M[(int)step] + (had.M[(int)Math.Ceiling(step)] - had.M[(int)step]) * (step % 1)), -within, within);
                }
                had = placed.Vehicle;
            }
        }
    }

    [Fact]
    public void A_timer_that_comes_a_moment_early_does_not_put_a_path_off_to_the_next_turn()
    {
        var browser = new BrowserView();
        browser.Next(Picture(0, At("a", -0.1)), City, Noon);
        var early = At("a", -0.1, 15, metres: 1030);
        early = early with { Vehicle = early.Vehicle with { T = early.Vehicle.T - 3 } };
        Assert.Equal(["a"], Keys(browser.Next(Picture(15, early), City, Noon.AddSeconds(15))!));
    }

    [Fact]
    public void A_vehicle_off_its_route_is_sent_again_as_soon_as_it_was_measured_somewhere_else()
    {
        var view = new BrowserView();
        var everywhere = new MapView(50, -1, 52, 1, 14, null);
        MapPicture At(double lat, long sec) => new(DateTimeOffset.UnixEpoch.AddSeconds(sec), new Dictionary<string, Placed> { ["a"] = new(new MapVehicle("a", 1, "r", sec * 1000, [.. new double[13]], "gps", 0, [0.1, lat]), Transport.Core.Mode.Bus, lat, 0.1, lat, 0.1) });
        Assert.NotNull(view.Next(At(51.5, 0), everywhere, DateTimeOffset.UnixEpoch));
        Assert.Null(view.Next(At(51.5, 5), everywhere, DateTimeOffset.UnixEpoch.AddSeconds(5)));
        Assert.Equal(51.6, Assert.Single(view.Next(At(51.6, 10), everywhere, DateTimeOffset.UnixEpoch.AddSeconds(10))!.Vehicles).Off![1]);
    }

    [Fact]
    public void A_measured_vehicle_that_is_only_estimated_from_now_on_is_sent_at_once()
    {
        var browser = new BrowserView();
        Placed How(string how, int sec) { var placed = At("a", -0.1, sec, metres: 1000 + sec * 2); return placed with { Vehicle = placed.Vehicle with { How = how } }; }
        browser.Next(Picture(0, How("gps", 0)), City, Noon);
        Assert.Null(browser.Next(Picture(5, How("gps", 5)), City, Noon.AddSeconds(5)));
        Assert.Equal(["a"], Keys(browser.Next(Picture(10, How("est", 10)), City, Noon.AddSeconds(10))!));
    }
}
