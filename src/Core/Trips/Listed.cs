using Transport.Core.Feeds;

namespace Transport.Core.Trips;

/// <summary>Finds the row the feed has now for a call that a followed vehicle is known to make.</summary>
public static class Listed
{
    /// <summary>
    /// rows: what the feed lists now for the same line, vehicle id and stop. Gives the one nearest in time that is the same call, or null when it has gone.
    /// A train without an ID is known by its direction and destination only, so the row of another train to the same place within sameCall can
    /// still be taken for it. Where both give the timetable, that says which train it is, however late.
    /// </summary>
    public static Prediction? Now(Prediction known, IEnumerable<Prediction> rows, TimeSpan sameCall) =>
        rows.Where(r => !r.Cancelled && Apart(known, r) <= sameCall && SameTrain(known, r)).MinBy(r => Apart(known, r));

    static TimeSpan Apart(Prediction known, Prediction row) => (known.Scheduled is { } was && row.Scheduled is { } due ? due - was : row.Expected - known.Expected).Duration();

    static bool SameTrain(Prediction known, Prediction row)
    {
        if (known.TripId is not null && row.TripId is not null && known.TripId != row.TripId) return false;
        if (known.VehicleId is not null) return true;
        // TfL leaves the direction out at the destination itself.
        return (known.Direction is null || row.Direction is null || known.Direction == row.Direction)
            && (known.DestinationId ?? known.DestinationName) == (row.DestinationId ?? row.DestinationName);
    }
}
