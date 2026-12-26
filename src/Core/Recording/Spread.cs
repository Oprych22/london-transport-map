namespace Transport.Core.Recording;

/// <summary>How whole numbers are spread. Keeps a count of each value, so millions of them take little memory.</summary>
public sealed class Spread
{
    readonly SortedDictionary<long, long> counts = [];
    public long Count { get; private set; }

    public void Add(long value, long times = 1)
    {
        counts[value] = counts.GetValueOrDefault(value) + times;
        Count += times;
    }

    public void Add(Spread other)
    {
        foreach (var (value, times) in other.counts) Add(value, times);
    }

    /// <summary>How many values are this or more.</summary>
    public long AtLeast(long value) => counts.Where(c => c.Key >= value).Sum(c => c.Value);

    /// <summary>The lowest value that this share of all values does not pass; null when there are none.</summary>
    public long? At(double share)
    {
        var left = (long)Math.Ceiling(share * Count);
        foreach (var (value, times) in counts)
            if ((left -= times) <= 0) return value;
        return null;
    }
}
