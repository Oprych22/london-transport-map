using System.Globalization;
using System.Xml;

namespace Transport.Core.Feeds;

/// <summary>Where a vehicle said it was. The plate is without spaces and in capitals. BODS keeps the last position of a parked bus, so look at RecordedAt.
/// Direction is "outbound" or "inbound", as the routes have it.</summary>
public record GpsFix(string? Plate, string PublishedLine, double Lat, double Lon, DateTimeOffset RecordedAt, string? Direction = null)
{
    public static string PlainPlate(string plate) => string.Concat(plate.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();
}

/// <summary>Skipped counts the vehicles without a readable place, time or route. MadeAt is when the service put the answer together.</summary>
public record GpsResult(IReadOnlyList<GpsFix> Fixes, int Skipped, DateTimeOffset? MadeAt = null);

/// <summary>Reads the Bus Open Data Service's SIRI-VM answer.</summary>
public static class BodsParser
{
    /// <summary>Throws XmlException when the answer is broken or cut off.</summary>
    public static GpsResult Parse(Stream body)
    {
        var fixes = new List<GpsFix>();
        var skipped = 0;
        using var xml = XmlReader.Create(body, new() { IgnoreWhitespace = true, IgnoreComments = true, DtdProcessing = DtdProcessing.Prohibit });
        var fields = new Dictionary<string, string>();
        string? field = null, made = null;
        while (xml.Read())
            switch (xml.NodeType)
            {
                case XmlNodeType.Element when xml.LocalName == "VehicleActivity": fields.Clear(); break;
                case XmlNodeType.Element: field = xml.LocalName; break;
                case XmlNodeType.Text when field == "ResponseTimestamp": made ??= xml.Value; break;
                case XmlNodeType.Text when field is not null: fields[field] = xml.Value; break;
                case XmlNodeType.EndElement when xml.LocalName == "VehicleActivity":
                    if (Read(fields) is { } fix) fixes.Add(fix);
                    else skipped++;
                    break;
                case XmlNodeType.EndElement: field = null; break;
            }
        return new(fixes, skipped, DateTimeOffset.TryParse(made, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null);
    }

    static GpsFix? Read(Dictionary<string, string> fields)
    {
        double? Number(string name) => double.TryParse(fields.GetValueOrDefault(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;
        if (Number("Latitude") is not { } lat || Number("Longitude") is not { } lon || fields.GetValueOrDefault("PublishedLineName") is not { } line
            || !DateTimeOffset.TryParse(fields.GetValueOrDefault("RecordedAtTime"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)) return null;
        var plate = GpsFix.PlainPlate(fields.GetValueOrDefault("VehicleRef", ""));
        return new(plate.Length > 0 ? plate : null, line, lat, lon, at, fields.GetValueOrDefault("DirectionRef")?.ToLowerInvariant() switch { "1" or "outbound" => "outbound", "2" or "inbound" => "inbound", _ => null });
    }
}
