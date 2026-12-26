using Transport.Core.Estimating;
using static Transport.Core.Tests.Made;
using Path = Transport.Core.Estimating.Path;

namespace Transport.Core.Tests.Estimating;

public class MotionTests
{
    const double Speed = 10;
    static readonly DateTimeOffset Later = Noon.AddSeconds(30);

    /// <summary>A vehicle that by plan is at start at 12:00:30 and goes 10 m/s.</summary>
    static Func<DateTimeOffset, double> Plan(double start, double speed = Speed) => t => start + (t - Later).TotalSeconds * speed;
    static Placement At(double metres, double ageSec = 5) => new(metres, Method.Predicted, Later.AddSeconds(-ageSec), null);
    /// <summary>Shown at 1300 m at 12:00:30.</summary>
    static Path Shown(int trip = 0) => new("X", trip, Noon, Enumerable.Range(0, 13).Select(i => new PathPoint(i * 5, 1000 + i * 50)).ToList(), false, false);
    static Path? Next(Path? shown, double plannedAt, double speed = Speed, double ageSec = 5, int trip = 0, Mode? mode = null) =>
        Motion.Next(shown, "X", trip, At(plannedAt, ageSec), Plan(plannedAt, speed), Later, mode);
    static double[] Metres(Path? path) => path!.Points.Select(p => p.DistanceM).ToArray();

    [Fact]
    public void A_new_vehicle_follows_its_plan_for_60_s_in_steps_of_5()
    {
        var path = Next(null, 700)!;
        Assert.Equal(Enumerable.Range(0, 13).Select(i => new PathPoint(i * 5, 700 + i * 50.0)), path.Points);
        Assert.Equal(("X", 0, Later, false, false), (path.Key, path.Trip, path.From, path.Jumped, path.Dimmed));
    }

    [Fact]
    public void It_starts_where_it_is_shown_and_not_where_the_plan_is() => Assert.Equal(1300, Metres(Next(Shown(), 1320))[0], 0.001);

    [Fact]
    public void An_estimate_200_m_behind_slows_it_and_never_reverses_it()
    {
        var metres = Metres(Next(Shown(), 1100));
        Assert.Equal(1300, metres[0], 0.001);
        Assert.All(metres.Zip(metres.Skip(1)).Take(7), s => Assert.InRange(s.Second - s.First, 0, Speed * 5 * 0.6));
        Assert.Equal(1100 + 600, metres[^1], 0.001); // the plan has caught up, and it goes on at its speed
    }

    [Fact]
    public void An_estimate_200_m_ahead_speeds_it_up_to_at_most_one_and_a_half_times_the_plan()
    {
        var metres = Metres(Next(Shown(), 1500));
        Assert.All(metres.Zip(metres.Skip(1)), s => Assert.InRange(s.Second - s.First, Speed * 5, Speed * 5 * 1.5 + 0.001));
        Assert.Equal(1500 + 600, metres[^1], 0.001);
    }

    [Fact]
    public void Behind_a_vehicle_that_should_stand_at_a_stop_it_still_gets_there() => Assert.Equal(1400, Metres(Next(Shown(), 1400, speed: 0))[^1], 0.001);

    [Theory]
    [InlineData(1801, true), InlineData(1799, false), InlineData(799, true), InlineData(801, false)]
    public void Over_500_m_out_it_jumps(double plannedAt, bool jumps)
    {
        var path = Next(Shown(), plannedAt)!;
        Assert.Equal(jumps, path.Jumped);
        Assert.Equal(jumps ? plannedAt : 1300, path.Points[0].DistanceM, 0.001);
    }

    [Theory]
    [InlineData(Mode.Tube, 510, false), InlineData(Mode.Tube, 490, true), InlineData(Mode.Tube, 1810, true), InlineData(Mode.Bus, 790, true), InlineData(Mode.Dlr, 790, true)]
    public void A_Tube_train_up_to_800_m_too_far_ahead_waits_and_does_not_jump_back(Mode mode, double plannedAt, bool jumps)
    {
        var path = Motion.Next(Shown(), "X", 0, At(plannedAt), Plan(plannedAt), Later, mode)!;
        Assert.Equal(jumps, path.Jumped);
        Assert.Equal(jumps ? plannedAt : 1300, path.Points[0].DistanceM, 0.001);
        if (!jumps) Assert.All(Metres(path), m => Assert.Equal(1300, m, 0.001)); // over a minute ahead: it stands
    }

    [Fact]
    public void A_new_trip_may_start_anywhere_without_a_jump()
    {
        var path = Next(Shown(), 0, trip: 1)!;
        Assert.Equal((false, 0.0, 1), (path.Jumped, path.Points[0].DistanceM, path.Trip));
    }

    [Theory]
    [InlineData(119, false), InlineData(120, true), InlineData(599, true)]
    public void Two_minutes_without_data_dims_it(double ageSec, bool dimmed) => Assert.Equal(dimmed, Next(Shown(), 1300, ageSec: ageSec)!.Dimmed);

    /// <summary>Each station is asked once a minute and TfL's answer can be 90 s old by then: at two minutes nothing is wrong yet.</summary>
    [Theory]
    [InlineData(Mode.Overground, 179, false), InlineData(Mode.Elizabeth, 150, false), InlineData(Mode.Overground, 180, true)]
    [InlineData(Mode.Tube, 120, true)]
    public void The_Overground_and_the_Elizabeth_line_dim_after_three_minutes(Mode mode, double ageSec, bool dimmed) =>
        Assert.Equal(dimmed, Next(Shown(), 1300, ageSec: ageSec, mode: mode)!.Dimmed);

    [Fact]
    public void Ten_minutes_without_data_gives_no_path() => Assert.Null(Next(Shown(), 1300, ageSec: 600));

    [Fact]
    public void After_the_end_of_the_shown_path_it_is_where_that_ended() => Assert.Equal(1600, Shown().At(Noon.AddSeconds(90)));

    [Fact]
    public void In_1000_random_series_of_estimates_no_path_ever_goes_back()
    {
        for (var seed = 0; seed < 1000; seed++)
        {
            var random = new Random(seed);
            Path? shown = null;
            var (now, truth) = (Noon, 0.0);
            for (var poll = 0; poll < 20; poll++)
            {
                var (from, speed, off) = (now, random.NextDouble() * 20, (random.NextDouble() - 0.5) * 1200);
                var start = truth + off;
                double Going(DateTimeOffset t) => start + Math.Max(0, (t - from).TotalSeconds) * speed;
                var next = Motion.Next(shown, "X", 0, new(start, Method.Predicted, now, null), Going, now)!;
                if (shown is not null && !next.Jumped) Assert.True(next.Points[0].DistanceM >= shown.At(now) - 1e-6, $"seed {seed}, poll {poll}");
                Assert.All(next.Points.Zip(next.Points.Skip(1)), s => Assert.True(s.Second.DistanceM >= s.First.DistanceM, $"seed {seed}, poll {poll}"));
                shown = next;
                var wait = 5 + random.NextDouble() * 60;
                (now, truth) = (now.AddSeconds(wait), truth + wait * speed);
            }
        }
    }

    static Path Meets(double shownAt, double plannedAt, double speed, Method method)
    {
        var shown = new Path("a", 1, Noon, [.. Enumerable.Range(0, 13).Select(i => new PathPoint(i * 5, shownAt))], false, false);
        return Motion.Next(shown, "a", 1, new(plannedAt, method, Noon, null), t => plannedAt + speed * (t - Noon).TotalSeconds, Noon, Mode.Bus)!;
    }

    [Fact]
    public void Behind_its_measured_place_it_catches_up_at_a_fair_speed_even_when_the_plan_is_slow()
    {
        Assert.Equal(1125, Meets(1000, 1200, 1, Method.Gps).Points[1].DistanceM, 0.1);
        Assert.Equal(1020, Meets(1000, 1200, 1, Method.Predicted).Points[1].DistanceM, 0.1);
    }

    [Fact]
    public void Ahead_of_its_measured_place_it_stands_until_that_has_caught_up()
    {
        var path = Meets(1000, 900, 5, Method.Gps);
        Assert.Equal(1000, path.Points[4].DistanceM, 0.1); // the plan is there after 20 s
        Assert.Equal(1025, path.Points[5].DistanceM, 0.1);
        Assert.True(Meets(1000, 900, 5, Method.Predicted).Points[1].DistanceM > 1000);
    }
}
