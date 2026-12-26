using System.Text;
using Transport.Core.Feeds;

namespace Transport.Core.Tests.Feeds;

public class ArrivalDeparturesParserTests
{
    static readonly DateTimeOffset Fetched = new(2027, 1, 5, 12, 1, 0, TimeSpan.Zero), Said = Fetched.AddSeconds(-40);

    static ParseResult Parse(string rows, string line = "mildmay") => ArrivalDeparturesParser.Parse(new MemoryStream(Encoding.UTF8.GetBytes($"[{rows}]")), line, Fetched);
    static DateTimeOffset At(string clock) => DateTimeOffset.Parse($"2027-01-05T{clock}Z");

    /// <summary>Times as "12:05:00"; null leaves the field out. toArrival is TfL's own countdown.</summary>
    static string Row(string? eta = null, string? sta = null, string? etd = null, string? std = null, string status = "OnTime", string toArrival = "", string toDeparture = "", string platform = "Platform 2")
    {
        string Time(string name, string? clock) => clock is null ? "" : $"\"{name}\":\"2027-01-05T{clock}Z\",";
        return $"{{{Time("estimatedTimeOfArrival", eta)}{Time("scheduledTimeOfArrival", sta)}{Time("estimatedTimeOfDeparture", etd)}{Time("scheduledTimeOfDeparture", std)}"
            + $"\"naptanId\":\"910GHGHI\",\"destinationNaptanId\":\"910GSTFD\",\"destinationName\":\"Stratford (London) Rail Station\",\"platformName\":\"{platform}\","
            + $"\"minutesAndSecondsToArrival\":\"{toArrival}\",\"minutesAndSecondsToDeparture\":\"{toDeparture}\",\"departureStatus\":\"{status}\"}}";
    }

    [Fact]
    public void Reads_every_kind_of_row_of_a_real_answer()
    {
        var result = ArrivalDeparturesParser.Parse(Fixture.Open("2026-12-26-running/arrdep-highbury.json"), "mildmay", new(2026, 12, 26, 10, 0, 0, TimeSpan.Zero));
        Assert.Equal(0, result.Skipped);
        Assert.NotEmpty(result.Rows);
        Assert.All(result.Rows, r => Assert.Equal((Mode.Overground, "mildmay", "910GHGHI", (string?)null, (string?)null), (r.Mode, r.LineId, r.StopId, r.VehicleId, r.Direction)));
        Assert.Contains(result.Rows, r => r.Cancelled);
        Assert.Contains(result.Rows, r => r.Starts);
        Assert.Contains(result.Rows, r => r.ExpectedDeparture is null);
    }

    [Fact]
    public void A_train_that_calls_has_its_estimated_times()
    {
        var row = Assert.Single(Parse(Row("12:06:00", "12:05:00", "12:07:00", "12:06:00")).Rows);
        Assert.Equal((At("12:06:00"), At("12:07:00"), At("12:05:00"), At("12:07:00")), (row.Expected, row.ExpectedDeparture!.Value, row.Scheduled!.Value, row.Expires));
        Assert.Equal((true, false, false, "Platform 2", "910GSTFD"), (row.IsLive, row.Cancelled, row.Starts, row.Platform, row.DestinationId));
    }

    [Fact]
    public void A_train_that_starts_here_is_expected_when_it_leaves()
    {
        var row = Assert.Single(Parse(Row(etd: "12:07:00", std: "12:06:00")).Rows);
        Assert.Equal((At("12:07:00"), At("12:07:00"), true, true), (row.Expected, row.ExpectedDeparture!.Value, row.Starts, row.IsLive));
    }

    [Fact]
    public void A_train_that_ends_here_does_not_leave()
    {
        var row = Assert.Single(Parse(Row("12:06:00", "12:05:00")).Rows);
        Assert.Equal((At("12:06:00"), (DateTimeOffset?)null, At("12:06:00"), false), (row.Expected, row.ExpectedDeparture, row.Expires, row.Starts));
    }

    [Theory]
    [InlineData("12:05:00", "12:06:00")]
    [InlineData(null, "12:06:00")]
    [InlineData("12:05:00", null)]
    public void Without_an_estimate_the_timetable_is_used_and_is_not_live(string? sta, string? std)
    {
        var row = Assert.Single(Parse(Row(sta: sta, std: std, status: "Delayed")).Rows);
        Assert.Equal((At(sta ?? std!), false), (row.Expected, row.IsLive));
    }

    [Fact]
    public void An_arrival_without_an_estimate_is_as_late_as_the_departure()
    {
        var row = Assert.Single(Parse(Row(sta: "12:07:00", etd: "12:08:57", std: "12:08:00", status: "Delayed")).Rows);
        Assert.Equal((At("12:07:57"), At("12:08:57"), true), (row.Expected, row.ExpectedDeparture!.Value, row.IsLive));
    }

    [Fact]
    public void A_departure_without_an_estimate_is_not_before_the_arrival()
    {
        var row = Assert.Single(Parse(Row("12:09:00", "12:05:00", std: "12:06:00")).Rows);
        Assert.Equal((At("12:09:00"), At("12:09:00")), (row.Expected, row.ExpectedDeparture!.Value));
    }

    [Fact]
    public void A_cancelled_train_says_so() => Assert.True(Assert.Single(Parse(Row(sta: "12:05:00", std: "12:06:00", status: "Cancelled")).Rows).Cancelled);

    [Fact]
    public void A_train_that_does_not_stop_here_is_left_out_and_is_not_an_unreadable_row()
    {
        var result = Parse(Row("12:06:00", "12:05:00", "12:07:00", "12:06:00", "NotStoppingAtStation"));
        Assert.Equal((0, 0), (result.Rows.Count, result.Skipped));
    }

    [Fact]
    public void The_age_of_the_answer_comes_from_its_countdown()
    {
        // Rows name no time of their own, but 12:06:00 in 5:40 was said at 12:00:20.
        var rows = Parse(string.Join(',', Row("12:06:00", "12:05:00", toArrival: "5:40"), Row(etd: "13:50:20", std: "13:50:00", toDeparture: "110:00"), Row(sta: "12:09:00", status: "Delayed"))).Rows;
        Assert.All(rows, r => Assert.Equal(Said, r.AsOf));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0:01")] // would be said in five minutes from now
    [InlineData("soon")]
    public void An_answer_without_a_countdown_that_can_be_true_is_as_old_as_the_fetch(string countdown) =>
        Assert.Equal(Fetched, Assert.Single(Parse(Row("12:06:00", "12:05:00", toArrival: countdown)).Rows).AsOf);

    [Fact]
    public void An_unknown_platform_is_none() => Assert.Null(Assert.Single(Parse(Row("12:06:00", platform: "Platform Unknown")).Rows).Platform);

    [Fact]
    public void The_Elizabeth_line_is_a_mode_of_its_own() => Assert.Equal(Mode.Elizabeth, Assert.Single(Parse(Row("12:06:00"), "elizabeth").Rows).Mode);

    [Fact]
    public void A_row_without_any_time_or_station_is_skipped_and_counted()
    {
        var result = Parse($"{Row("12:06:00")},{Row()},{Row("12:06:00").Replace("910GHGHI", "")},null,7");
        Assert.Equal((1, 4), (result.Rows.Count, result.Skipped));
    }
}
