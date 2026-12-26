using System.Text.Json;

namespace Transport.Core.Network;

/// <summary>Reads the file made by tools/fetch-osm.sh. Data (c) OpenStreetMap contributors, ODbL.</summary>
public sealed class OsmTracks
{
    static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    readonly Dictionary<string, TrackGraph> lines;
    readonly TrackGraph? ferries;

    OsmTracks(Dictionary<string, TrackGraph> lines, TrackGraph? ferries) => (this.lines, this.ferries) = (lines, ferries);

    /// <summary>Null when the file has no tracks for this line.</summary>
    public TrackGraph? For(string lineId, Mode mode) => mode == Mode.RiverBus ? ferries : lines.GetValueOrDefault(lineId);

    public static OsmTracks Parse(Stream json)
    {
        var elements = JsonSerializer.Deserialize<File>(json, Web)?.Elements ?? [];
        var ways = elements.Where(e => e is { Type: "way", Geometry: not null }).ToDictionary(e => e.Id);
        List<LatLon> Points(Element way) => way.Geometry!.Select(p => new LatLon(p.Lat, p.Lon)).ToList();
        var lines = elements.Where(e => e.Type == "relation")
            .GroupBy(LineId)
            .Select(g => (Line: g.Key, Ways: g.SelectMany(r => r.Members ?? []).Where(m => m is { Type: "way", Role: "" }).Select(m => m.Ref).Distinct().Where(ways.ContainsKey).ToList()))
            .Where(l => l.Ways.Count > 0)
            .ToDictionary(l => l.Line, l => new TrackGraph(l.Ways.Select(w => Points(ways[w]))));
        var ferries = ways.Values.Where(w => w.Tags?.GetValueOrDefault("route") == "ferry").Select(Points).ToList();
        return new(lines, ferries.Count > 0 ? new TrackGraph(ferries) : null);
    }

    /// <summary>The tracks of every line together, from the file made by tools/fetch-rail.sh.</summary>
    public static TrackGraph AllWays(Stream json) =>
        new((JsonSerializer.Deserialize<File>(json, Web)?.Elements ?? []).Where(e => e is { Type: "way", Geometry: not null }).Select(e => e.Geometry!.Select(p => new LatLon(p.Lat, p.Lon)).ToList()));

    /// <summary>TfL's id for the line: DLR and tram routes are numbered in OpenStreetMap, but one line at TfL.</summary>
    static string LineId(Element relation) => relation.Tags?.GetValueOrDefault("route") switch
    {
        "light_rail" => "dlr",
        "tram" => "tram",
        _ => (relation.Tags?.GetValueOrDefault("ref") ?? "").ToLowerInvariant().Replace(" & ", "-"),
    };

    sealed record File(Element[]? Elements);
    sealed record Element(string Type, long Id, Dictionary<string, string>? Tags, Member[]? Members, Point[]? Geometry);
    sealed record Member(string Type, long Ref, string Role);
    sealed record Point(double Lat, double Lon);
}
