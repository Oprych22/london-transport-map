namespace Transport.Core.Recording;

/// <summary>Samples that are the same to 10 s are counted together: a busy day may have two million. ErrorSec is rounded to the nearest 10, SpareSec down, so that no miss is hidden.</summary>
public readonly record struct EtaBucket(Mode Mode, string LineId, int MinutesOut, int LeadMin, ArrivalEvidence Evidence, int ErrorSec, int SpareSec);

public readonly record struct EtaTally(long Samples, long UncertaintySec);

/// <summary>The middle error, and the errors that 1 in 10 are below and above. Above 0 is later than said. AtPlatform and ByGps are the shares seen that way.</summary>
public readonly record struct EtaSpread(long Samples, int LowSec, int MedianSec, int HighSec, double UncertaintySec, double AtPlatform, double ByGps);

/// <summary>How wrong predicted arrivals were, counted over many visits.</summary>
public sealed class EtaErrors
{
    const int LargestMargin = 9, Farthest = 10, Nearer = 5;
    readonly Dictionary<EtaBucket, EtaTally> buckets = [];
    readonly Dictionary<(Mode Mode, string LineId, EtaOutcome Outcome), long> outcomes = [];

    public IReadOnlyDictionary<EtaBucket, EtaTally> Buckets => buckets;
    public IReadOnlyDictionary<(Mode Mode, string LineId, EtaOutcome Outcome), long> Outcomes => outcomes;

    public void Add(EtaVisit visit)
    {
        Add(visit.Mode, visit.LineId, visit.Outcome, 1);
        foreach (var s in visit.Samples)
            Add(new(s.Mode, s.LineId, s.MinutesOut, s.LeadSec / 60, s.Evidence, (int)Math.Round(s.ErrorSec / 10.0, MidpointRounding.AwayFromZero) * 10, (int)Math.Floor(s.SpareSec / 10.0) * 10), new(1, s.UncertaintySec));
    }

    public void Add(EtaBucket bucket, EtaTally tally)
    {
        var before = buckets.GetValueOrDefault(bucket);
        buckets[bucket] = new(before.Samples + tally.Samples, before.UncertaintySec + tally.UncertaintySec);
    }

    public void Add(Mode mode, string lineId, EtaOutcome outcome, long visits) => outcomes[(mode, lineId, outcome)] = outcomes.GetValueOrDefault((mode, lineId, outcome)) + visits;

    public EtaSpread? Spread(Mode mode, int minutesOut)
    {
        var some = buckets.Where(b => b.Key.Mode == mode && b.Key.MinutesOut == minutesOut).OrderBy(b => b.Key.ErrorSec).ToList();
        var total = some.Sum(b => b.Value.Samples);
        if (total == 0) return null;
        return new(total, At(0.1), At(0.5), At(0.9), (double)some.Sum(b => b.Value.UncertaintySec) / total,
            Seen(ArrivalEvidence.AtPlatform), Seen(ArrivalEvidence.Gps));

        double Seen(ArrivalEvidence evidence) => (double)some.Where(b => b.Key.Evidence == evidence).Sum(b => b.Value.Samples) / total;

        int At(double share)
        {
            var before = 0L;
            return some.First(b => (before += b.Value.Samples) >= share * total).Key.ErrorSec;
        }
    }

    /// <summary>
    /// The share of "leave in N min" verdicts, given at this distance, that would have missed the vehicle. Null when that verdict was never given.
    /// vanishedToo counts every vehicle that vanished as missed, which is the worst it can be: some of them came early and some never ran.
    /// </summary>
    public double? Missed(Mode mode, int minutesOut, int marginMin, bool vanishedToo = false)
    {
        var (all, missed) = (0L, 0L);
        foreach (var (bucket, tally) in buckets)
        {
            if (bucket.Mode != mode || bucket.MinutesOut != minutesOut || EtaSample.Missed(mode, bucket.LeadMin, bucket.SpareSec, marginMin) is not { } miss) continue;
            all += tally.Samples;
            if (miss) missed += tally.Samples;
        }
        if (all == 0) return null;
        var vanished = vanishedToo ? Visits(mode, EtaOutcome.Vanished) : 0;
        return (double)(missed + vanished) / (all + vanished);
    }

    public long Visits(Mode mode, EtaOutcome outcome) => outcomes.Where(o => o.Key.Mode == mode && o.Key.Outcome == outcome).Sum(o => o.Value);

    /// <summary>The fewest whole minutes to spare that keep the misses under this share at every distance, each by itself. Null when none does, or when it was not measured from 10 minutes out.</summary>
    public int? MarginFor(Mode mode, double most, bool vanishedToo = false)
    {
        for (var margin = 0; margin <= LargestMargin; margin++)
        {
            if (Missed(mode, Farthest, margin, vanishedToo) is not { } far) return null;
            if (far < most && !(Missed(mode, Nearer, margin, vanishedToo) >= most)) return margin;
        }
        return null;
    }
}
