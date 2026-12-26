namespace Transport.Core.Network;

/// <summary>Straight means no shape was found and the line goes from stop to stop.</summary>
public enum ShapeSource { Tfl, Osm, Straight }

public record RouteStop(string StopId, int Sequence, double DistanceM);

/// <summary>One way a line runs in one direction. A place on it is a distance along Shape.</summary>
public sealed record Route(string Id, string LineId, Mode Mode, string Direction, IReadOnlyList<LatLon> Shape, IReadOnlyList<RouteStop> Stops, ShapeSource Source)
{
    readonly double[] along = Along(Shape);

    public double LengthM => along[^1];

    /// <summary>Distances before the start or past the end give the start or the end.</summary>
    public LatLon At(double distanceM)
    {
        if (distanceM <= 0) return Shape[0];
        if (distanceM >= LengthM) return Shape[^1];
        var after = Array.BinarySearch(along, distanceM);
        if (after >= 0) return Shape[after];
        after = ~after;
        return Geo.Between(Shape[after - 1], Shape[after], (distanceM - along[after - 1]) / (along[after] - along[after - 1]));
    }

    static double[] Along(IReadOnlyList<LatLon> shape)
    {
        var along = new double[shape.Count];
        for (var i = 1; i < along.Length; i++) along[i] = along[i - 1] + Geo.Metres(shape[i - 1], shape[i]);
        return along;
    }
}
