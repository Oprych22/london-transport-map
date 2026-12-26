using Transport.App.Network;
using Transport.Core.Feeds;

namespace Transport.App.Polling;

/// <summary>
/// Puts right what TfL's ArrivalDepartures says of a station with two ids. Clapham Junction has one where the Mildmay line comes in and one where it
/// leaves; every train is listed under both, sometimes twice, and the destination is always the same one of them.
/// </summary>
public static class StationRows
{
    public static IReadOnlyList<Prediction> Tidy(IEnumerable<Prediction> rows, NetworkStore network) => rows.Where(r => !IsDouble(r, network)).Select(r => r with { DestinationId = Destination(r, network) })
        .DistinctBy(r => (r.LineId, r.StopId, r.DestinationId, r.DestinationName, r.Scheduled ?? r.Expected)).ToList();

    static bool IsDouble(Prediction row, NetworkStore network)
    {
        var stop = network.Find(row.StopId)?.Id ?? row.StopId;
        return (row.Starts && !Leaves(row.LineId, stop, network) && Others(stop, network).Any(o => Leaves(row.LineId, o, network)))
            || (row.ExpectedDeparture is null && !ComesIn(row.LineId, stop, network) && Others(stop, network).Any(o => ComesIn(row.LineId, o, network)));
    }

    static string? Destination(Prediction row, NetworkStore network)
    {
        if (row.DestinationId is not { } said) return null;
        var to = network.Find(said)?.Id ?? said;
        return ComesIn(row.LineId, to, network) ? to : Others(to, network).FirstOrDefault(o => ComesIn(row.LineId, o, network)) ?? to;
    }

    static bool Leaves(string line, string stop, NetworkStore network) => network.RoutesOf(line).Any(r => r.Stops.SkipLast(1).Any(s => s.StopId == stop));
    static bool ComesIn(string line, string stop, NetworkStore network) => network.RoutesOf(line).Any(r => r.Stops.Skip(1).Any(s => s.StopId == stop));

    /// <summary>The other stops of the same station.</summary>
    static IEnumerable<string> Others(string stop, NetworkStore network) => network.Find(stop) is { } known ? network.StopsInGroup(known.GroupId).Select(s => s.Id).Where(id => id != stop) : [];
}
