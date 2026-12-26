using System.Text.Json;

namespace Transport.Core.Feeds;

/// <summary>Reads TfL's /Mode/{mode}/Arrivals and /Line/{ids}/Arrivals, one row at a time: the bus response is very large.</summary>
public static class UnifiedArrivalsParser
{
    public static ParseResult Parse(Stream body)
    {
        var rows = new List<Prediction>();
        var skipped = 0;
        foreach (var row in JsonSerializer.DeserializeAsyncEnumerable<JsonElement>(body).ToBlockingEnumerable())
            if (Read(row) is { } prediction) rows.Add(prediction);
            else skipped++;
        return new(rows, skipped);
    }

    static Prediction? Read(JsonElement row)
    {
        if (row.ValueKind != JsonValueKind.Object) return null;
        string? Text(string field) =>
            row.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { } text && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
        DateTimeOffset? Time(string field) =>
            row.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String && value.TryGetDateTimeOffset(out var time) ? time : null;

        if (Modes.FromTfl(Text("modeName")) is not { } mode || Text("lineId") is not { } line || Text("naptanId") is not { } stop
            || Time("expectedArrival") is not { } expected || Time("timeToLive") is not { } expires || Time("timestamp") is not { } asOf) return null;

        var vehicle = Text("vehicleId");
        // A Tube set number is all digits. Others ("****", "--T3") stand for "unknown" and are shared by many trains.
        if (mode == Mode.Tube && vehicle is not null && !vehicle.All(char.IsAsciiDigit)) vehicle = null;
        return new("unified", mode, line, Text("lineName") ?? line, vehicle, mode == Mode.Bus ? vehicle : null,
            stop, Text("direction"), Text("destinationNaptanId"), Text("destinationName") ?? Text("towards") ?? "", Text("platformName"), Text("currentLocation"),
            expected, null, null, expires, asOf, IsLive: true, Cancelled: false, TripId: Text("tripId"));
    }
}
