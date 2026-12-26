using Transport.Core.Estimating;

namespace Transport.Core.Tests.Estimating;

public class RunTimesTests
{
    static RunTimes Learned(params int[] seconds)
    {
        var times = new RunTimes();
        foreach (var s in seconds) times.Learn("dlr", "a", "b", 8, TimeSpan.FromSeconds(s));
        return times;
    }

    [Fact]
    public void Five_samples_give_their_median() => Assert.Equal(TimeSpan.FromSeconds(100), Learned(90, 100, 400, 95, 110).Between("dlr", "a", "b", 8));

    [Fact]
    public void Four_samples_are_too_few() => Assert.Null(Learned(90, 100, 95, 110).Between("dlr", "a", "b", 8));

    [Fact]
    public void Hours_and_pairs_are_kept_apart()
    {
        var times = Learned(90, 90, 90, 90, 90);
        Assert.Null(times.Between("dlr", "a", "b", 9));
        Assert.Null(times.Between("dlr", "b", "a", 8));
    }

    [Fact]
    public void Old_samples_make_room_for_new_ones() =>
        Assert.Equal(TimeSpan.FromSeconds(200), Learned([.. Enumerable.Repeat(90, 100), .. Enumerable.Repeat(200, 15)]).Between("dlr", "a", "b", 8));

    [Fact]
    public void Impossible_times_are_not_learned() => Assert.Null(Learned(0, -5, 1, 4000, 90, 90, 90, 90).Between("dlr", "a", "b", 8));

    [Theory]
    [InlineData(Mode.Bus, 257), InlineData(Mode.Tram, 257), InlineData(Mode.Dlr, 109), InlineData(Mode.RiverBus, 180)]
    public void Without_samples_the_distance_gives_a_guess(Mode mode, int seconds) => Assert.Equal(seconds, RunTimes.Guess(mode, 1000).TotalSeconds, 0.5);

    [Theory]
    [InlineData("2027-01-05T08:30:00Z", 8), InlineData("2027-07-05T08:30:00Z", 9)]
    public void The_hour_is_the_hour_in_London(string time, int hour) => Assert.Equal(hour, RunTimes.HourOf(DateTimeOffset.Parse(time, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void Along_a_route_what_is_known_is_added_to_guesses()
    {
        var route = Made.Route("dlr/outbound/0", Mode.Dlr, "a0 b1 c2 d3");
        var eight = new DateTimeOffset(2027, 1, 5, 8, 59, 0, TimeSpan.Zero);
        var times = Learned(90, 90, 90, 90, 90);
        Assert.Equal(90 + 109, times.Along(route, 0, 2, eight).TotalSeconds, 0.5);
        Assert.Equal(109 * 2, times.Along(route, 0, 2, eight.AddMinutes(1)).TotalSeconds, 0.5); // another hour, nothing known
        Assert.Equal(TimeSpan.Zero, times.Along(route, 2, 2, eight));
    }

    /// <summary>London has 55,000 pairs of stops and all of them fill up within days, so a pair may cost little in each hour.</summary>
    [Fact]
    public void A_pair_costs_little_memory_in_each_hour()
    {
        const int pairs = 1000, hours = 24;
        var ids = Enumerable.Range(0, pairs).Select(i => $"s{i}").ToArray();
        var times = Learned(90, 90, 90, 90, 90);
        var before = GC.GetAllocatedBytesForCurrentThread();
        foreach (var id in ids)
            for (var hour = 0; hour < hours; hour++)
                for (var i = 0; i < 20; i++) times.Learn("24", id, "b", hour, TimeSpan.FromSeconds(90));
        Assert.InRange((GC.GetAllocatedBytesForCurrentThread() - before) / (pairs * hours), 1, 100);
        Assert.Equal(TimeSpan.FromSeconds(90), times.Between("24", "s999", "b", 23));
    }

    [Fact]
    public async Task One_may_read_while_another_learns()
    {
        var times = Learned(90, 90, 90, 90, 90);
        var learning = Task.Run(() => { for (var i = 0; i < 200_000; i++) { times.Learn("dlr", "a", "b", 8, TimeSpan.FromSeconds(90)); times.Learn("dlr", $"s{i}", "b", 8, TimeSpan.FromSeconds(90)); } });
        while (!learning.IsCompleted) Assert.Equal(90, times.Between("dlr", "a", "b", 8)!.Value.TotalSeconds);
        await learning;
    }
}
