using Transport.Core.Estimating;
using Transport.Core.Recording;

namespace Transport.Core.Tests.Recording;

public class PassErrorsTests
{
    static readonly DateTimeOffset Start = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    /// <summary>A bus that really does 5 m/s and is drawn some seconds early, or late when under 0. It is measured every 45 s.</summary>
    static PassErrors Watch(double earlySec, double metresPerSecond = 5, int everySec = 45)
    {
        var errors = new PassErrors();
        for (var sec = 0; sec < 900; sec += 15)
        {
            var now = Start.AddSeconds(sec);
            var points = Enumerable.Range(0, Motion.Steps + 1).Select(i => new PathPoint(i * Motion.StepSec, 1000 + (sec + i * Motion.StepSec + earlySec) * metresPerSecond)).ToList();
            var measured = sec / everySec * everySec;
            errors.Observe("BUS1", "r", new("BUS1", 0, now, points, false, false), now, (Start.AddSeconds(measured), 1000 + measured * metresPerSecond));
        }
        return errors;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(40)]
    [InlineData(-40)]
    public void Says_how_many_seconds_early_the_map_showed_it_passing(double early)
    {
        var errors = Watch(early).Errors;
        Assert.NotEmpty(errors);
        Assert.All(errors, e => Assert.InRange(e.EarlySec, early - 1.5, early + 1.5));
        Assert.All(errors, e => Assert.InRange(e.AheadM, early * 5 - 8, early * 5 + 8));
    }

    [Fact]
    public void Spots_count_also_when_reports_come_soon_after_each_other() => Assert.NotEmpty(Watch(0, everySec: 15).Errors);

    [Fact]
    public void A_standing_bus_passes_nothing() => Assert.Empty(Watch(0, metresPerSecond: 0).Errors);
}
