namespace Transport.Core.Network;

public record Fit(IReadOnlyList<LatLon> Shape, IReadOnlyList<double> StopDistances, double WorstStopM);

/// <summary>Finds where each stop lies along a shape that is already in running order.</summary>
public static class ShapeFitter
{
    public const double FurthestStopM = 100;

    /// <summary>Null when the stops, in this order, are not all within 100 m of the shape.</summary>
    public static Fit? Fit(IReadOnlyList<LatLon> shape, IReadOnlyList<LatLon> stops)
    {
        // A stop can be near the shape in several places: a loop, or out and back along one road. Of all choices whose
        // distances increase, take the one with the least total squared offset.
        var choices = new List<List<(double Along, double Offset, double Cost, int Previous)>>();
        foreach (var stop in stops)
        {
            var places = Places(shape, stop);
            var here = new List<(double, double, double, int)>();
            var previous = choices.Count == 0 ? null : choices[^1];
            var (next, best) = (0, -1);
            foreach (var (along, offset) in places)
            {
                if (previous is null) { here.Add((along, offset, offset * offset, -1)); continue; }
                for (; next < previous.Count && previous[next].Along < along - 1; next++)
                    if (best < 0 || previous[next].Cost < previous[best].Cost) best = next;
                if (best >= 0) here.Add((along, offset, previous[best].Cost + offset * offset, best));
            }
            if (here.Count == 0) return null;
            choices.Add(here);
        }

        var distances = new double[stops.Count];
        var worst = 0.0;
        var at = choices[^1].IndexOf(choices[^1].MinBy(c => c.Cost));
        for (var i = stops.Count - 1; i >= 0; i--)
        {
            var choice = choices[i][at];
            (distances[i], worst, at) = (choice.Along, Math.Max(worst, choice.Offset), choice.Previous);
        }
        return new(shape, distances, worst);
    }

    /// <summary>
    /// For a shape that misses a few stops: fits the others, and goes straight from the last one on the road to each missed stop and
    /// back to the next. Null when more than two stops, and more than one in five, are missed.
    /// </summary>
    public static (Fit Fit, int Missed)? FitMost(IReadOnlyList<LatLon> shape, IReadOnlyList<LatLon> stops)
    {
        // Missing a stop costs more than any choice of places on the road can save.
        var missCost = FurthestStopM * FurthestStopM * (stops.Count + 1);
        var places = stops.Select(s => Places(shape, s)).ToList();
        var best = stops.Select((_, i) => new (double Cost, int Stop, int Place)[places[i].Count]).ToList();
        (double Cost, int Stop, int Place) end = (double.MaxValue, -1, -1);
        for (var i = 0; i < stops.Count; i++)
            for (var p = 0; p < places[i].Count; p++)
            {
                var (along, offset) = places[i][p];
                (double Cost, int Stop, int Place) before = (i * missCost, -1, -1);
                for (var j = 0; j < i; j++)
                    for (var q = 0; q < places[j].Count && places[j][q].Along < along - 1; q++)
                        if (best[j][q].Cost + (i - j - 1) * missCost is var cost && cost < before.Cost) before = (cost, j, q);
                best[i][p] = before with { Cost = before.Cost + offset * offset };
                if (best[i][p].Cost + (stops.Count - 1 - i) * missCost is var total && total < end.Cost) end = (total, i, p);
            }

        var on = new double?[stops.Count];
        var worst = 0.0;
        for (var (i, p) = (end.Stop, end.Place); i >= 0; (_, i, p) = best[i][p]) (on[i], worst) = (places[i][p].Along, Math.Max(worst, places[i][p].Offset));
        var missed = on.Count(d => d is null);
        if (stops.Count - missed < 2 || missed > Math.Max(2, stops.Count / 5)) return null;

        var (line, distances, length) = (new List<LatLon>(), new double[stops.Count], 0.0);
        void Go(LatLon to)
        {
            if (line.Count > 0) length += Geo.Metres(line[^1], to);
            if (line.Count == 0 || line[^1] != to) line.Add(to);
        }
        for (var i = 0; i < stops.Count; i++)
        {
            if (on[i] is not { } here) Go(stops[i]);
            else if (i > 0 && on[i - 1] is { } before) foreach (var point in Section(shape, before, here)) Go(point);
            else Go(Section(shape, here, here)[0]);
            distances[i] = length;
        }
        return (new(line, distances, worst), missed);
    }

    /// <summary>The part of the shape from one distance along it to another, both ends included.</summary>
    static List<LatLon> Section(IReadOnlyList<LatLon> shape, double from, double to)
    {
        var (points, start) = (new List<LatLon>(), 0.0);
        for (var i = 1; i < shape.Count; i++)
        {
            var length = Geo.Metres(shape[i - 1], shape[i]);
            var (a, b) = (Math.Max(from, start), Math.Min(to, start + length));
            if (length > 0 && a <= b)
            {
                if (points.Count == 0) points.Add(Geo.Between(shape[i - 1], shape[i], (a - start) / length));
                points.Add(Geo.Between(shape[i - 1], shape[i], (b - start) / length));
            }
            start += length;
        }
        return points.Count > 0 ? points : [shape[^1]];
    }

    /// <summary>The nearest point of every piece of the shape that passes within reach, in order along it.</summary>
    static List<(double Along, double Offset)> Places(IReadOnlyList<LatLon> shape, LatLon stop)
    {
        var places = new List<(double, double)>();
        var start = 0.0;
        for (var i = 1; i < shape.Count; i++)
        {
            var length = Geo.Metres(shape[i - 1], shape[i]);
            var share = Geo.NearestShare(shape[i - 1], shape[i], stop);
            var offset = Geo.Metres(stop, Geo.Between(shape[i - 1], shape[i], share));
            if (offset <= FurthestStopM) places.Add((start + share * length, offset));
            start += length;
        }
        return places;
    }
}
