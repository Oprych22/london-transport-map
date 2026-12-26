using System.Globalization;
using System.Text.Json;

namespace Transport.Core.Feeds;

/// <summary>Reads TfL's /StopPoint/{station}/ArrivalDepartures, for the Overground and the Elizabeth line. It names no line, so ask for one at a time.</summary>
public static class ArrivalDeparturesParser
{
    static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public static ParseResult Parse(Stream body, string lineId, DateTimeOffset fetchedAt)
    {
        var answers = (JsonSerializer.Deserialize<JsonElement[]>(body, Web) ?? []).Select(Read).ToList();
        var asOf = SaidAt(answers.OfType<Row>(), fetchedAt);
        var rows = new List<Prediction>();
        var skipped = 0;
        foreach (var row in answers)
            if (row is { DepartureStatus: "NotStoppingAtStation" }) continue;
            else if (row is not null && Predict(row, lineId, asOf) is { } prediction) rows.Add(prediction);
            else skipped++;
        return new(rows, skipped);
    }

    static Row? Read(JsonElement json)
    {
        try { return json.Deserialize<Row>(Web); }
        catch (JsonException) { return null; }
    }

    static Prediction? Predict(Row row, string lineId, DateTimeOffset asOf)
    {
        if (string.IsNullOrWhiteSpace(row.NaptanId)) return null;
        var (arrival, departure) = (row.EstimatedTimeOfArrival ?? row.ScheduledTimeOfArrival, row.EstimatedTimeOfDeparture ?? row.ScheduledTimeOfDeparture);
        if ((arrival ?? departure) is not { } expected) return null;
        // "Delayed" or "OnTime" without any estimate is mostly a train that has just called: on 26 December 2026, 113 of 136 estimates went about when the train was
        // to be there. So such a row stands at its timetabled time, and is not kept on the board after it.
        // An estimate for one of the two says how late the other is.
        if (row is { EstimatedTimeOfArrival: null, ScheduledTimeOfArrival: { } due, EstimatedTimeOfDeparture: { } leaves, ScheduledTimeOfDeparture: { } dueOut }) expected = due + (leaves - dueOut);
        if (departure < expected) departure = expected;
        return new("arrivaldepartures", lineId == "elizabeth" ? Mode.Elizabeth : Mode.Overground, lineId, lineId, null, null, row.NaptanId, null,
            string.IsNullOrWhiteSpace(row.DestinationNaptanId) ? null : row.DestinationNaptanId, row.DestinationName?.Trim() ?? "",
            row.PlatformName is null or "" or "Platform Unknown" ? null : row.PlatformName, null,
            expected, departure, row.ScheduledTimeOfArrival ?? row.ScheduledTimeOfDeparture, departure ?? expected, asOf,
            IsLive: row.EstimatedTimeOfArrival is not null || row.EstimatedTimeOfDeparture is not null, Cancelled: row.DepartureStatus == "Cancelled", Starts: arrival is null);
    }

    /// <summary>
    /// No row says when it was said, but a train due at 12:06:00 in "5:40" was said to be at 12:00:20. TfL keeps answers for up to 90 s, so this
    /// is older than the fetch. The middle one of all rows, in case one is odd.
    /// </summary>
    static DateTimeOffset SaidAt(IEnumerable<Row> rows, DateTimeOffset fetchedAt)
    {
        var said = rows.SelectMany(r => new[]
        {
            Less(r.EstimatedTimeOfArrival ?? r.ScheduledTimeOfArrival, r.MinutesAndSecondsToArrival), Less(r.EstimatedTimeOfDeparture ?? r.ScheduledTimeOfDeparture, r.MinutesAndSecondsToDeparture),
        }).OfType<DateTimeOffset>().Where(t => t <= fetchedAt && t > fetchedAt - Oldest).Order().ToList();
        return said.Count > 0 ? said[said.Count / 2] : fetchedAt;
    }

    static readonly TimeSpan Oldest = TimeSpan.FromHours(1);

    static DateTimeOffset? Less(DateTimeOffset? time, string? countdown) =>
        time is { } at && countdown?.Split(':') is [var minutes, var seconds] && int.TryParse(minutes, NumberStyles.None, CultureInfo.InvariantCulture, out var m)
            && int.TryParse(seconds, NumberStyles.None, CultureInfo.InvariantCulture, out var s) ? at - new TimeSpan(0, m, s) : null;

    sealed record Row(string? NaptanId, string? DestinationNaptanId, string? DestinationName, string? PlatformName, string? DepartureStatus,
        DateTimeOffset? EstimatedTimeOfArrival, DateTimeOffset? ScheduledTimeOfArrival, DateTimeOffset? EstimatedTimeOfDeparture, DateTimeOffset? ScheduledTimeOfDeparture,
        string? MinutesAndSecondsToArrival, string? MinutesAndSecondsToDeparture);
}
