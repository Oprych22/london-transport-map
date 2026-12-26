using Transport.App.Polling;
using static Transport.App.Tests.Polling.Stub;

namespace Transport.App.Tests.Polling;

public sealed class SourceHealthTests
{
    readonly SourceHealth health = new();
    readonly TimeSpan every = TimeSpan.FromSeconds(30);

    SourceState At(double sec) => Assert.Single(health.All(Noon.AddSeconds(sec)));
    void Good(double sec, int rows, double age = 5) => health.Good("tube", new(rows, 0, Noon.AddSeconds(sec - age)), Noon.AddSeconds(sec));

    public SourceHealthTests() => health.Expect("tube", every);

    [Fact]
    public void Down_until_the_first_answer_and_again_after_two_polls_and_a_minute_without_one()
    {
        Assert.Equal(("down", null), (At(0).State, At(0).LastGood));
        Good(0, 100);
        Assert.Equal("ok", At(120).State);
        Assert.Equal("down", At(121).State);
    }

    [Fact]
    public void A_failure_is_degraded_with_its_reason_and_keeps_the_last_good_answer()
    {
        Good(0, 100);
        health.Failed("tube", "HTTP 503");
        Assert.Equal(new SourceState("tube", "degraded", Noon, 100, 0, "HTTP 503", 0, Noon.AddSeconds(-5)), At(30));
        Good(60, 100);
        Assert.Equal(("ok", null), (At(60).State, At(60).Why));
    }

    [Theory]
    [InlineData(19, "degraded")]
    [InlineData(20, "ok")]
    [InlineData(0, "degraded")]
    public void A_sudden_drop_is_degraded(int rows, string state)
    {
        for (var i = 0; i < 21; i++) Good(i * 30, i < 11 ? 400 : 100); // only the last ten count
        Good(630, rows);
        Assert.Equal((state, rows), (At(630).State, At(630).Rows));
    }

    [Fact]
    public void A_drop_stays_degraded_for_half_an_hour_and_is_then_the_new_normal()
    {
        Good(0, 1000);
        for (var sec = 30; sec < 1830; sec += 30) { Good(sec, 0); Assert.Equal("degraded", At(sec).State); }
        Good(1830, 0);
        Assert.Equal("ok", At(1830).State);
    }

    [Fact]
    public void A_handful_of_rows_that_goes_is_not_a_drop()
    {
        Good(0, 15);
        Good(30, 0);
        Assert.Equal("ok", At(30).State);
    }

    [Fact]
    public void Answers_with_only_old_rows_are_degraded()
    {
        Good(0, 100, age: 121);
        Assert.Equal("degraded", At(0).State);
    }

    [Fact]
    public void Counts_the_requests_of_the_last_minute()
    {
        for (var sec = 0; sec < 90; sec += 10) health.Asked(Noon.AddSeconds(sec));
        Assert.Equal(6, health.RequestsLastMinute(Noon.AddSeconds(80)));
    }

    void Says(double sec, int rows, bool? running, int skipped = 0) => health.Good("tube", new(rows, 0, null, skipped, running), Noon.AddSeconds(sec));

    [Fact]
    public void Nothing_from_lines_that_run_is_degraded_from_the_first_answer_and_for_as_long_as_it_lasts()
    {
        Says(0, 0, running: true);
        Assert.Equal("degraded", At(0).State);
        Says(30, 1000, running: true);
        for (var sec = 60; sec < 7200; sec += 30) { Says(sec, 50, running: true); Assert.Equal("degraded", At(sec).State); }
    }

    [Fact]
    public void Nothing_from_lines_that_are_closed_is_normal_at_once()
    {
        Says(0, 1000, running: true);
        Says(30, 0, running: false);
        Assert.Equal("ok", At(30).State);
    }

    [Fact]
    public void Time_without_answers_does_not_count_towards_a_new_normal()
    {
        Good(0, 1000);
        Good(30, 0);
        for (var sec = 60; sec < 1860; sec += 300) health.Failed("tube", "no answer");
        Good(1860, 0);
        Assert.Equal("degraded", At(1860).State);
    }

    [Theory]
    [InlineData(95, 5, "ok")]
    [InlineData(94, 6, "degraded")]
    public void Many_unreadable_rows_are_degraded(int rows, int skipped, string state)
    {
        Says(0, rows, running: true, skipped);
        Assert.Equal((state, skipped), (At(0).State, At(0).Skipped));
    }

    static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    /// <summary>Twenty stations that answer one after another, one every 3 s.</summary>
    static SourceHealth Stations()
    {
        var health = new SourceHealth();
        for (var i = 0; i < 20; i++) health.Expect("overground", Minute, $"s{i}");
        return health;
    }
    static void Round(SourceHealth health, double from, int rows, bool? running = true, int failing = 0)
    {
        for (var i = 0; i < 20; i++)
            if (i < failing) health.Failed("overground", "HTTP 500", $"s{i}");
            else health.Good("overground", new(rows, 1, Noon.AddSeconds(from + i * 3 - 40), 0, running), Noon.AddSeconds(from + i * 3), $"s{i}");
    }
    static SourceState Of(SourceHealth health, double sec) => Assert.Single(health.All(Noon.AddSeconds(sec)));

    [Fact]
    public void A_source_that_answers_by_station_is_one_row_with_the_sum()
    {
        var health = Stations();
        Assert.Equal("down", Of(health, 0).State);
        Round(health, 0, 10);
        Round(health, 60, 10);
        Assert.Equal(("overground", "ok", 200, 20, Noon.AddSeconds(117)), (Of(health, 118).Name, Of(health, 118).State, Of(health, 118).Rows, Of(health, 118).UnknownStops, Of(health, 118).LastGood));
        Assert.Equal("down", Of(health, 117 + 181).State);
    }

    [Fact]
    public void The_first_stations_without_trains_do_not_say_that_the_line_has_none()
    {
        var health = Stations();
        health.Good("overground", new(0, 0, null, 0, true), Noon, "s0");
        Assert.Equal("ok", Of(health, 1).State);
        Round(health, 0, 0);
        Round(health, 60, 0);
        Assert.Equal(("degraded", "no rows, though its lines run"), (Of(health, 118).State, Of(health, 118).Why));
    }

    [Theory]
    [InlineData(2, "ok", null)]
    [InlineData(3, "degraded", "3 of 20 stations: HTTP 500")]
    public void A_few_stations_that_fail_are_passed_over_and_many_are_named(int failing, string state, string? why)
    {
        var health = Stations();
        Round(health, 0, 10);
        Round(health, 60, 10, failing: failing);
        Assert.Equal((state, why), (Of(health, 118).State, Of(health, 118).Why));
        Round(health, 120, 10);
        Assert.Equal("ok", Of(health, 178).State);
    }

    [Fact]
    public void Stations_that_have_been_silent_too_long_are_not_counted()
    {
        var health = Stations();
        Round(health, 0, 10);
        for (var from = 60; from < 360; from += 60) Round(health, from, 10, failing: 5);
        Assert.Equal(150, Of(health, 358).Rows);
    }

    [Fact]
    public void A_small_line_without_any_answer_is_named_though_it_is_few_of_all_the_stations()
    {
        var health = new SourceHealth();
        for (var i = 0; i < 40; i++) health.Expect("overground", Minute, $"s{i}", i < 2 ? "liberty" : "mildmay");
        for (var i = 0; i < 40; i++) health.Good("overground", new(10, 0, Noon, 0, true), Noon, $"s{i}");
        health.Failed("overground", "HTTP 500", "s0");
        Assert.Equal("ok", Of(health, 1).State);
        health.Failed("overground", "HTTP 500", "s1");
        Assert.Equal(("degraded", "no station of liberty: HTTP 500"), (Of(health, 1).State, Of(health, 1).Why));
    }
}
