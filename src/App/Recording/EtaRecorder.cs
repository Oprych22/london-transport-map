using Transport.App.Network;
using Transport.App.Polling;
using Transport.Core;
using Transport.Core.Recording;

namespace Transport.App.Recording;

/// <summary>
/// What accuracy is measured on: rail, and 30 bus routes, as every bus would be too much to keep. Not the Overground and Elizabeth line: an arrival is
/// seen by comparing the rows of one answer, and there each station answers at its own time, up to a minute and a half apart.
/// </summary>
public static class MeasuredLines
{
    /// <summary>Ten inner, ten outer, five night, and five express or long ones.</summary>
    public static IReadOnlySet<string> BusRoutes { get; } = new HashSet<string>
    {
        "9", "11", "24", "25", "38", "55", "73", "88", "159", "453",
        "65", "119", "174", "183", "207", "232", "281", "358", "406", "e1",
        "n8", "n9", "n15", "n29", "n207",
        "sl1", "sl2", "sl7", "sl8", "sl9",
    };

    public static bool Has(Mode mode, string lineId) => mode switch { Mode.Bus => BusRoutes.Contains(lineId), Mode.Overground or Mode.Elizabeth => false, _ => true };
}

/// <summary>Measures how wrong the predicted arrivals are, step by step, and saves it. Whatever goes wrong here, the map goes on.</summary>
public sealed class EtaRecorder(NetworkStore network, LivePicture picture, EtaStore store, ILogger<EtaRecorder> log)
{
    /// <summary>About ten minutes of a busy day.</summary>
    const int MostUnsaved = 20_000;
    readonly List<EtaVisit> unsaved = [];
    EtaErrorTracker tracker = New(network);
    int resets;
    long arrivals;
    int failures;

    static EtaErrorTracker New(NetworkStore network) => new(MeasuredLines.Has, id => network.Find(id)?.Name ?? id);

    /// <summary>Since the start.</summary>
    public long Arrivals => Interlocked.Read(ref arrivals);
    public int Failures => Volatile.Read(ref failures);

    public void Take(DateTimeOffset now)
    {
        try
        {
            // A picture that started afresh gives the keys of trains without a number out again, to other trains.
            if (picture.Resets != resets) (tracker, resets) = (New(network), picture.Resets);
            unsaved.AddRange(tracker.Observe(picture.Vehicles, now, picture.Measured));
            if (unsaved.Count == 0) return;
            store.Save(unsaved, now);
            Interlocked.Add(ref arrivals, unsaved.Count(v => v.Outcome == EtaOutcome.Measured));
            unsaved.Clear();
        }
        catch (Exception e)
        {
            Interlocked.Increment(ref failures);
            if (unsaved.Count > MostUnsaved) unsaved.RemoveRange(0, unsaved.Count - MostUnsaved);
            log.LogError(e, "{Visits} measured arrivals could not be saved yet", unsaved.Count);
        }
    }
}
