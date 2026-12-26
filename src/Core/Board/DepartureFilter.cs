using Transport.Core.Feeds;
using Transport.Core.Network;
using Transport.Core.Tracking;

namespace Transport.Core.Board;

public enum NoteKind { LineClosed, StatusUnknown, NoLiveDeparturesFromTerminus, NothingInLiveData, NotFollowed }

/// <summary>Why something is missing, and of which line. NothingInLiveData is about the whole group. NotFollowed is about a mode that no feed gives; the caller adds it.</summary>
public record BoardNote(NoteKind Kind, Mode? Mode = null, string? LineId = null);

/// <summary>Rows are what may be offered, in the order they leave.</summary>
public record StopBoard(IReadOnlyList<Prediction> Rows, IReadOnlyList<BoardNote> Notes);

/// <summary>Which of the predictions at a stop or station are departures someone could catch. In doubt it leaves one out.</summary>
public static class DepartureFilter
{
    /// <summary>
    /// group: every stop of one station; predictions elsewhere are ignored. Stop and destination ids must be written as the group writes them.
    /// lines: the ids of the lines that call here, so that a closed one is named although it sends nothing. isLastStop(line, direction, stop).
    /// </summary>
    public static StopBoard For(IReadOnlyList<Stop> group, IReadOnlySet<string> lines, IEnumerable<Prediction> predictions, IReadOnlyDictionary<string, LineStatus> statuses,
        Func<string, string, string, bool> isLastStop, DateTimeOffset now)
    {
        var here = group.Select(s => s.Id).ToHashSet();
        var names = group.Select(s => PlaceName.Plain(s.Name)).Where(n => n.Length > 0).ToHashSet();
        var atStop = predictions.Where(p => here.Contains(p.StopId)).ToList();
        var closed = atStop.Select(p => p.LineId).Concat(lines).Distinct().Select(l => statuses.GetValueOrDefault(l)).OfType<LineStatus>().Where(LineClosure.IsClosed).ToList();
        var closedIds = closed.Select(s => s.LineId).ToHashSet();
        // As on the map: a closed line still sends trains, so without a status nobody knows whether they are real. Bus status is not asked for.
        var known = atStop.Where(p => !closedIds.Contains(p.LineId)).ToLookup(p => p.Mode == Mode.Bus || statuses.ContainsKey(p.LineId));
        var ends = Newest(known[true]).Where(p => p.Expires >= now && !p.Cancelled && !VehicleTracker.OffTheLine(p.LocationText)).ToLookup(EndsHere);
        var offered = ends[false].OrderBy(p => p.ExpectedDeparture ?? p.Expected).ToList();
        var leaving = offered.Select(p => p.LineId).ToHashSet();

        var notes = closed.Select(s => new BoardNote(NoteKind.LineClosed, s.Mode, s.LineId))
            .Concat(known[false].Select(p => new BoardNote(NoteKind.StatusUnknown, p.Mode, p.LineId)))
            .Concat(ends[true].Where(p => !leaving.Contains(p.LineId) && AtLastStop(p)).Select(p => new BoardNote(NoteKind.NoLiveDeparturesFromTerminus, p.Mode, p.LineId)))
            .Distinct().ToList();
        if (offered.Count == 0 && notes.Count == 0) notes.Add(new(NoteKind.NothingInLiveData));
        return new(offered, notes);

        // A vehicle turned short ends where its line does not. Countdown gives the destination only as text.
        bool EndsHere(Prediction p) => p.DestinationId is { } to ? here.Contains(to) : names.Contains(PlaceName.Plain(p.DestinationName)) || AtLastStop(p);

        bool AtLastStop(Prediction p) => p.Direction is { } direction ? isLastStop(p.LineId, direction, p.StopId)
            : isLastStop(p.LineId, "inbound", p.StopId) || isLastStop(p.LineId, "outbound", p.StopId);
    }

    /// <summary>
    /// The newest word on each call of a vehicle. This comes before any row is dropped, or an old row would bring back a train that was cancelled since.
    /// Two destinations in one answer are two calls: a train that ends here and its way back.
    /// </summary>
    static IEnumerable<Prediction> Newest(IEnumerable<Prediction> rows) =>
        rows.GroupBy(p => p.VehicleId is null ? (object)new() : (p.LineId, p.VehicleId, p.StopId, p.Direction, p.TripId))
            .SelectMany(same => same.GroupBy(p => p.AsOf).MaxBy(g => g.Key)!.OrderBy(p => p.Expected).DistinctBy(p => p.DestinationId ?? p.DestinationName));
}
