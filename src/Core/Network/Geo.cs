namespace Transport.Core.Network;

public static class Geo
{
    const double MetresPerDegree = 111_195;

    /// <summary>Treats the ground as flat, which is right to well under 1% across London.</summary>
    public static double Metres(LatLon a, LatLon b)
    {
        var (x, y) = Offset(a, b);
        return Math.Sqrt(x * x + y * y);
    }

    public static double Length(IReadOnlyList<LatLon> line)
    {
        var total = 0.0;
        for (var i = 1; i < line.Count; i++) total += Metres(line[i - 1], line[i]);
        return total;
    }

    public static LatLon Between(LatLon a, LatLon b, double share) => new(a.Lat + (b.Lat - a.Lat) * share, a.Lon + (b.Lon - a.Lon) * share);

    /// <summary>How far along a to b the nearest point to p is, from 0 to 1.</summary>
    public static double NearestShare(LatLon a, LatLon b, LatLon p)
    {
        var (bx, by) = Offset(a, b);
        var (px, py) = Offset(a, p);
        var square = bx * bx + by * by;
        return square == 0 ? 0 : Math.Clamp((px * bx + py * by) / square, 0, 1);
    }

    /// <summary>True when going from a to b and on to c is a turn of more than a right angle.</summary>
    public static bool TurnsBack(LatLon a, LatLon b, LatLon c)
    {
        var (inX, inY) = Offset(a, b);
        var (outX, outY) = Offset(b, c);
        return inX * outX + inY * outY < -0.01 * Math.Sqrt((inX * inX + inY * inY) * (outX * outX + outY * outY));
    }

    static (double X, double Y) Offset(LatLon a, LatLon b) =>
        ((b.Lon - a.Lon) * MetresPerDegree * Math.Cos((a.Lat + b.Lat) / 2 * Math.PI / 180), (b.Lat - a.Lat) * MetresPerDegree);
}
