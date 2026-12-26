using Transport.Core.Network;

namespace Transport.Core.Estimating;

/// <summary>How long a line usually takes from one stop to the next, by hour of the day in London, learned from its vehicles. Safe for use from several threads.</summary>
public sealed class RunTimes
{
    const int FewestSamples = 5, MostSamples = 15;
    static readonly TimeSpan Shortest = TimeSpan.FromSeconds(10), Longest = TimeSpan.FromMinutes(30);
    static readonly TimeZoneInfo London = TimeZoneInfo.FindSystemTimeZoneById("Europe/London");

    /// <summary>
    /// By pair of stops, then by hour: the latest samples in tenths of a second, and at the end how many came, counted on up to twice MostSamples.
    /// London has 55,000 pairs and most fill up in every hour, so each hour is one small array: a queue for each came to 290 MB, over a third of the server's limit.
    /// </summary>
    readonly Dictionary<(string Line, string From, string To), ushort[]?[]> samples = [];

    readonly Lock gate = new();

    /// <summary>The median of the latest samples; null when there are too few.</summary>
    public TimeSpan? Between(string lineId, string fromStop, string toStop, int hour)
    {
        Span<ushort> known = stackalloc ushort[MostSamples];
        lock (gate)
        {
            if (!samples.TryGetValue((lineId, fromStop, toStop), out var hours) || hours[hour] is not { } kept || kept[MostSamples] < FewestSamples) return null;
            known = known[..Math.Min((int)kept[MostSamples], MostSamples)];
            kept.AsSpan(0, known.Length).CopyTo(known);
        }
        known.Sort();
        return TimeSpan.FromSeconds(known[known.Length / 2] / 10.0);
    }

    /// <summary>From one stop of a route to a later one: what is known, and a guess where nothing is. By the hour it starts in.</summary>
    public TimeSpan Along(Route route, int fromPlace, int toPlace, DateTimeOffset start)
    {
        var (hour, total) = (HourOf(start), TimeSpan.Zero);
        for (var place = fromPlace; place < toPlace; place++)
        {
            var (from, to) = (route.Stops[place], route.Stops[place + 1]);
            total += Between(route.LineId, from.StopId, to.StopId, hour) ?? Guess(route.Mode, to.DistanceM - from.DistanceM);
        }
        return total;
    }

    public void Learn(string lineId, string fromStop, string toStop, int hour, TimeSpan took)
    {
        if (took < Shortest || took > Longest) return;
        var key = (lineId, fromStop, toStop);
        lock (gate)
        {
            if (!samples.TryGetValue(key, out var hours)) samples.Add(key, hours = new ushort[]?[24]);
            var kept = hours[hour] ??= new ushort[MostSamples + 1];
            ref var came = ref kept[MostSamples];
            kept[came % MostSamples] = (ushort)Math.Round(took.TotalSeconds * 10);
            if (++came == 2 * MostSamples) came = MostSamples; // the same place in the array, and still full
        }
    }

    /// <summary>From the distance alone, at a starting figure for the usual speed, stops included.</summary>
    public static TimeSpan Guess(Mode mode, double metres) => TimeSpan.FromHours(metres / 1000 / mode switch { Mode.Bus or Mode.Tram => 14, Mode.RiverBus => 20, _ => 33 });

    public static int HourOf(DateTimeOffset time) => TimeZoneInfo.ConvertTime(time, London).Hour;
}
