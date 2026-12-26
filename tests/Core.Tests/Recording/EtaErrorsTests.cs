using Transport.Core.Recording;

namespace Transport.Core.Tests.Recording;

public class EtaErrorsTests
{
    readonly EtaErrors errors = new();

    void Add(int minutesOut, int errorSec, int times = 1, Mode mode = Mode.Bus, ArrivalEvidence evidence = ArrivalEvidence.PredictionRanOut)
    {
        for (var i = 0; i < times; i++)
            errors.Add(new EtaVisit(mode, "9", EtaOutcome.Measured, [new(mode, "9", "b", minutesOut, minutesOut * 60, errorSec, 30, evidence)]));
    }

    [Fact]
    public void Gives_the_usual_error_for_each_mode_and_distance()
    {
        for (var error = -50; error <= 50; error += 10) Add(5, error);
        Add(10, 300);
        Add(5, 300, mode: Mode.Tube, evidence: ArrivalEvidence.AtPlatform);

        Assert.Equal(new EtaSpread(11, -40, 0, 40, 30, 0, 0), errors.Spread(Mode.Bus, 5));
        Assert.Equal(new EtaSpread(1, 300, 300, 300, 30, 1, 0), errors.Spread(Mode.Tube, 5));
        Assert.Null(errors.Spread(Mode.Tube, 10));
    }

    [Fact]
    public void Says_how_many_arrivals_were_measured_by_position()
    {
        Add(5, 0, evidence: ArrivalEvidence.Gps); Add(5, 0, times: 3);
        Assert.Equal((0.25, 0), (errors.Spread(Mode.Bus, 5)!.Value.ByGps, errors.Spread(Mode.Bus, 5)!.Value.AtPlatform));
    }

    [Fact]
    public void Samples_that_are_nearly_the_same_share_a_bucket_and_none_is_lost()
    {
        Add(5, -44); Add(5, -41); Add(5, -36);
        Assert.Equal([(-40, -50, 2L), (-40, -40, 1L)], errors.Buckets.Select(b => (b.Key.ErrorSec, b.Key.SpareSec, b.Value.Samples)).OrderBy(b => b.SpareSec));
    }

    [Fact]
    public void Counting_together_does_not_change_who_would_have_missed_it()
    {
        Add(5, -121); Add(5, -120); Add(5, -119);
        Assert.Equal(1 / 3.0, errors.Missed(Mode.Bus, 5, 2)!.Value, 6);
    }

    [Fact]
    public void Misses_far_out_are_not_thinned_by_the_easy_ones_near_by()
    {
        Add(10, -150, times: 8, mode: Mode.Tube); Add(10, 0, times: 92, mode: Mode.Tube);
        Add(5, 0, times: 1000, mode: Mode.Tube);
        Assert.Equal(0.08, errors.Missed(Mode.Tube, 10, 2));
        Assert.Null(errors.Missed(Mode.Tube, 5, 2)); // 3 minutes to the platform: "go now" at best
        Assert.Equal(3, errors.MarginFor(Mode.Tube, 0.05));
    }

    [Fact]
    public void The_margin_is_the_fewest_whole_minutes_that_keep_the_misses_under_the_limit()
    {
        Add(10, 0, times: 95); Add(10, -170, times: 5); // 5 in 100 come 2 min 50 s early
        Assert.Equal(3, errors.MarginFor(Mode.Bus, 0.05)); // with 2 it is exactly 1 in 20, and that is not under
        Assert.Null(errors.MarginFor(Mode.Tube, 0.05));
    }

    [Fact]
    public void No_margin_is_given_when_only_verdicts_that_never_say_leave_in_would_remain()
    {
        Add(5, -300, times: 10);
        Assert.Null(errors.MarginFor(Mode.Bus, 0.05));
    }

    [Fact]
    public void Vanished_vehicles_can_be_counted_as_missed()
    {
        Add(10, 0, times: 90);
        for (var i = 0; i < 10; i++) errors.Add(new EtaVisit(Mode.Bus, "9", EtaOutcome.Vanished, []));
        Assert.Equal((0, 0.1), (errors.Missed(Mode.Bus, 10, 2), errors.Missed(Mode.Bus, 10, 2, vanishedToo: true)));
        Assert.Equal((0, null), (errors.MarginFor(Mode.Bus, 0.05), errors.MarginFor(Mode.Bus, 0.05, vanishedToo: true)));
    }

    [Fact]
    public void Counts_how_visits_ended()
    {
        Add(5, 0, times: 2);
        errors.Add(new EtaVisit(Mode.Bus, "9", EtaOutcome.Vanished, []));
        Assert.Equal((2, 1), (errors.Outcomes[(Mode.Bus, "9", EtaOutcome.Measured)], errors.Outcomes[(Mode.Bus, "9", EtaOutcome.Vanished)]));
    }
}
