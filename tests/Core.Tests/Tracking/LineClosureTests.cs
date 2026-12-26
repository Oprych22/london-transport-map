using Transport.Core.Feeds;
using Transport.Core.Tracking;

namespace Transport.Core.Tests.Tracking;

public class LineClosureTests
{
    static LineStatus Status(params int[] severities) => new("x", Mode.Tube, severities, "");

    [Theory]
    [InlineData(1, true), InlineData(2, true), InlineData(4, true), InlineData(16, true), InlineData(20, true)]
    [InlineData(3, false), InlineData(5, false), InlineData(11, false), InlineData(10, false), InlineData(6, false)]
    public void Whole_line_severity_1_2_4_16_20_closes_and_3_5_11_does_not(int severity, bool closed) =>
        Assert.Equal(closed, LineClosure.IsClosed(Status(severity)));

    [Fact]
    public void One_whole_line_closure_among_other_statuses_closes() => Assert.True(LineClosure.IsClosed(Status(9, 20)));

    [Fact]
    public void Reads_the_status_of_every_line()
    {
        var lines = LineStatusParser.Parse(Fixture.Open("2026-12-25-closed/line-status.json"));

        Assert.Equal(27, lines.Count);
        var bakerloo = lines["bakerloo"];
        Assert.Equal((Mode.Tube, 4, "Planned Closure"), (bakerloo.Mode, Assert.Single(bakerloo.Severities), bakerloo.Description));
        Assert.Equal([10], lines["257"].Severities);
        Assert.Equal([4, 4], lines["rb1"].Severities);
        Assert.Equal("Planned Closure", lines["rb1"].Description);
    }
}
