using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Transport.Core.Network;

/// <summary>One direction of a line: its stops, its routes (a line with branches has several), and TfL's shapes, in no promised order.</summary>
public record RouteSequence(string LineId, Mode Mode, string Direction, IReadOnlyList<SequenceStop> Stops,
    IReadOnlyList<SequenceRoute> Routes, IReadOnlyList<IReadOnlyList<LatLon>> Shapes);
public record SequenceStop(string Id, string Name, string? Letter, double Lat, double Lon, string? ParentId, string? IcsId);
public record SequenceRoute(string Name, IReadOnlyList<string> StopIds);

/// <summary>Reads TfL's /Line/{id}/Route/Sequence/{direction}.</summary>
public static partial class RouteSequenceParser
{
    static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>Null when the line does not run in this direction.</summary>
    public static RouteSequence? Parse(Stream json, Mode mode)
    {
        var body = JsonSerializer.Deserialize<Body>(json, Web) ?? throw new JsonException("Empty route sequence");
        if (body.OrderedLineRoutes is not { Length: > 0 }) return null;
        var stops = (body.StopPointSequences ?? []).SelectMany(s => s.StopPoint ?? [])
            .Where(s => s.Id is not null).DistinctBy(s => s.Id)
            .Select(s => new SequenceStop(s.Id!, s.Name ?? s.Id!, Filled(s.StopLetter), s.Lat, s.Lon, Filled(s.TopMostParentId), Filled(s.IcsId)))
            .ToList();
        return new(body.LineId!, mode, body.Direction!, stops,
            body.OrderedLineRoutes.Select(r => new SequenceRoute(RouteName(r.Name ?? ""), r.NaptanIds ?? [])).ToList(),
            (body.LineStrings ?? []).SelectMany(Shapes).ToList());
    }

    static string? Filled(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    static string RouteName(string name) => Spaces().Replace(WebUtility.HtmlDecode(name).Replace("↔", " to "), " ").Trim();

    static IEnumerable<IReadOnlyList<LatLon>> Shapes(string lineString) =>
        (JsonSerializer.Deserialize<double[][][]>(lineString) ?? []).Select(line => line.Select(p => new LatLon(p[1], p[0])).ToList());

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    sealed record Body(string? LineId, string? Direction, string[]? LineStrings, Sequence[]? StopPointSequences, Ordered[]? OrderedLineRoutes);
    sealed record Sequence(StopPoint[]? StopPoint);
    sealed record StopPoint(string? Id, string? Name, string? StopLetter, double Lat, double Lon, string? TopMostParentId, [property: JsonPropertyName("icsId")] string? IcsId);
    sealed record Ordered(string? Name, string[]? NaptanIds);
}
