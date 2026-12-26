using System.Globalization;
using System.Text;

namespace Transport.Core.Network;

/// <summary>A station or a junction. Tiploc: the railway's own id for it. Source: whose position it is, which also says under which licence (README.md).</summary>
public sealed record RailPlace(string Tiploc, string Name, LatLon At, bool IsStation, string Source);

/// <summary>Reads the places made ready by tools/fetch-rail.sh: stations from NaPTAN, and what NaPTAN does not have from the YA Tiploc List.</summary>
public static class RailPlaces
{
    const string Naptan = "NAPTAN", NotForUs = "UK2GTFS"; // under the AGPL
    const int AreaCode = 4; // "9100BROMLYS"

    /// <summary>By TIPLOC. Throws a FormatException when a column is missing.</summary>
    public static IReadOnlyDictionary<string, RailPlace> Read(TextReader naptan, TextReader list)
    {
        var places = new Dictionary<string, RailPlace>();
        void Add(string id, string name, string lat, string lon, string source)
        {
            if (id.Length > 0 && Number(lat) is { } north && Number(lon) is { } east && (north, east) != (0, 0))
                places.TryAdd(id, new(id, name, new(north, east), source == Naptan, source));
        }
        foreach (var row in Rows(naptan, "ATCOCode", "CommonName", "Latitude", "Longitude", "Status"))
            if (row[4] == "active" && row[0].Length > AreaCode) Add(row[0][AreaCode..], row[1].Replace(" Rail Station", ""), row[2], row[3], Naptan);
        foreach (var row in Rows(list, "stop_id", "stop_name", "stop_lat", "stop_lon", "stop_url"))
            if (row[4] != NotForUs) Add(row[0], row[1], row[2], row[3], row[4]);
        return places;
    }

    static double? Number(string text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : null;

    /// <summary>These columns of each row, in this order.</summary>
    static IEnumerable<string[]> Rows(TextReader csv, params string[] columns)
    {
        var header = Fields(csv.ReadLine()?.TrimStart('\uFEFF') ?? "");
        var at = columns.Select(c => header.IndexOf(c) is >= 0 and var i ? i : throw new FormatException($"No column {c}")).ToArray();
        while (csv.ReadLine() is { } line)
        {
            var fields = Fields(line);
            if (fields.Count > at.Max()) yield return at.Select(i => fields[i].Trim()).ToArray();
        }
    }

    /// <summary>Neither file has a line break inside quotes.</summary>
    static List<string> Fields(string line)
    {
        var (fields, field, quoted) = (new List<string>(), new StringBuilder(), false);
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"' && quoted && i + 1 < line.Length && line[i + 1] == '"') { field.Append('"'); i++; }
            else if (line[i] == '"') quoted = !quoted;
            else if (line[i] == ',' && !quoted) { fields.Add(field.ToString()); field.Clear(); }
            else field.Append(line[i]);
        }
        fields.Add(field.ToString());
        return fields;
    }
}
