using Transport.Core.Feeds;
using Transport.Core.Network;

namespace Transport.Core.Tests;

/// <summary>Made-up routes and predictions. Stops lie on one straight west to east line, at the kilometre given.</summary>
static class Made
{
    public static readonly DateTimeOffset Noon = new(2027, 1, 5, 12, 0, 0, TimeSpan.Zero);

    /// <summary>"a0 b1 c2.5": stop a at 0 km, b at 1 km, c at 2.5 km. A stop's name is one letter or more.</summary>
    public static Route Route(string id, Mode mode, string stops)
    {
        var parts = stops.Split(' ').Select(s => (Name: s.TrimEnd([.. "0123456789."]), Km: double.Parse(s.TrimStart([.. "abcdefghijklmnopqrstuvwxyz"]), System.Globalization.CultureInfo.InvariantCulture))).ToList();
        var shape = parts.Select(p => new LatLon(0, p.Km * 1000 / 111_195)).ToList();
        var at = new double[parts.Count];
        for (var i = 1; i < at.Length; i++) at[i] = at[i - 1] + Geo.Metres(shape[i - 1], shape[i]);
        var name = id.Split('/');
        return new(id, name[0], mode, name[1], shape, parts.Select((p, i) => new RouteStop(p.Name, i, at[i])).ToList(), ShapeSource.Osm);
    }

    public static Prediction Row(string line, Mode mode, string? vehicle, string stop, double inSec, string? direction = "outbound", string? to = null,
        DateTimeOffset? asOf = null, string? text = null)
    {
        var said = asOf ?? Noon;
        return new("made", mode, line, line, vehicle, mode == Mode.Bus ? vehicle : null, stop, direction, to, to ?? "", null, text,
            said.AddSeconds(inSec), null, null, said.AddSeconds(inSec + 30), said, IsLive: true, Cancelled: false);
    }

    /// <summary>"b60 c180": at stop b in 60 s and at c in 180 s.</summary>
    public static List<Prediction> Rows(string line, Mode mode, string? vehicle, string calls, string? direction = "outbound", string? to = null,
        DateTimeOffset? asOf = null, string? text = null) =>
        calls.Split(' ').Select(c => Row(line, mode, vehicle, c.TrimEnd([.. "-0123456789."]), double.Parse(c.TrimStart([.. "abcdefghijklmnopqrstuvwxyz"]), System.Globalization.CultureInfo.InvariantCulture),
            direction, to, asOf, text)).ToList();
}
