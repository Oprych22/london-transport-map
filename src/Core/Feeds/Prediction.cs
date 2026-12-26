namespace Transport.Core.Feeds;

/// <summary>One vehicle expected at one stop, whichever feed said so. AsOf is when the feed said it, not when we fetched it.
/// TripId tells one trip of a vehicle from its next; its value means nothing else.
/// Starts: the trip begins at this stop, and Expected is when it leaves.</summary>
public record Prediction(string Source, Mode Mode, string LineId, string LineName, string? VehicleId, string? Registration,
    string StopId, string? Direction, string? DestinationId, string DestinationName, string? Platform, string? LocationText,
    DateTimeOffset Expected, DateTimeOffset? ExpectedDeparture, DateTimeOffset? Scheduled,
    DateTimeOffset Expires, DateTimeOffset AsOf, bool IsLive, bool Cancelled, string? TripId = null, bool Starts = false);

/// <summary>Skipped counts the rows that could not be read.</summary>
public record ParseResult(IReadOnlyList<Prediction> Rows, int Skipped);
