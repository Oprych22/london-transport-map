using System.Text.Json;

namespace Transport.Core.Feeds;

/// <summary>
/// Reads TfL's Countdown feed: buses, trams and river buses. Each line is a JSON array, and its fields come in this order whatever order was asked for:
/// type, StopID, StopCode2, LineID, LineName, DirectionID, DestinationText, VehicleID, TripID, RegistrationNumber, EstimatedTime, ExpireTime.
/// </summary>
public static class CountdownParser
{
    const int PredictionRow = 1, HeaderRow = 4, Fields = 12;

    /// <summary>Throws FormatException when the header is missing: the age of the rows is then unknown.</summary>
    public static ParseResult Parse(Stream body)
    {
        var rows = new List<Prediction>();
        var skipped = 0;
        DateTimeOffset? asOf = null;
        using var reader = new StreamReader(body);
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                using var json = JsonDocument.Parse(line);
                var row = json.RootElement;
                var type = Whole(row[0]);
                if (type == HeaderRow) asOf = Time(row[2]);
                else if (type == PredictionRow) rows.Add(Read(row, asOf ?? throw new FormatException("Countdown sent no header, so the age of its rows is unknown")));
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or IndexOutOfRangeException or ArgumentOutOfRangeException or InvalidDataException)
            {
                skipped++;
            }
        }
        return new(rows, skipped);
    }

    static Prediction Read(JsonElement row, DateTimeOffset asOf)
    {
        if (row.GetArrayLength() != Fields) throw new InvalidDataException();
        var stop = Text(row[2]) ?? throw new InvalidDataException();
        var lineName = Text(row[4]) ?? Text(row[3]) ?? throw new InvalidDataException();
        var mode = stop.StartsWith("9400ZZCR") ? Mode.Tram : stop.StartsWith("930") ? Mode.RiverBus : Mode.Bus;
        var registration = Text(row[9]);
        return new("countdown", mode, mode == Mode.Tram ? "tram" : lineName.ToLowerInvariant(), lineName, registration, registration,
            stop, Whole(row[5]) switch { 1 => "outbound", 2 => "inbound", _ => null }, null, Text(row[6]) ?? "", null, null,
            Time(row[10]), null, null, Time(row[11]), asOf, IsLive: true, Cancelled: false,
            TripId: row[8].ValueKind == JsonValueKind.Number ? row[8].GetRawText() : null);
    }

    static string? Text(JsonElement field) => field.GetString() is { } text && !string.IsNullOrWhiteSpace(text) ? text : null;

    static int Whole(JsonElement field) => field.TryGetInt32(out var number) ? number : throw new InvalidDataException();

    static DateTimeOffset Time(JsonElement field) =>
        field.TryGetInt64(out var ms) ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : throw new InvalidDataException();
}
