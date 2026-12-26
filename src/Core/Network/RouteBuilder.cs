namespace Transport.Core.Network;

/// <summary>Turns one direction of a line into routes with a shape. Buses follow TfL's shape, rail and boats the tracks in OpenStreetMap.</summary>
public static class RouteBuilder
{
    /// <summary>Stations are often placed at an entrance, some way from the platforms: 303 m at Heathrow Terminal 5.</summary>
    const double StationToTrackM = 400;
    /// <summary>A way between two stops this many times longer than straight, and over 2 km longer, went wrong.</summary>
    const double LongestDetour = 3, DetourAllowedM = 2000;

    public static IReadOnlyList<Route> Build(RouteSequence sequence, OsmTracks? tracks)
    {
        var places = sequence.Stops.ToDictionary(s => s.Id, s => new LatLon(s.Lat, s.Lon));
        var routes = new List<Route>();
        for (var i = 0; i < sequence.Routes.Count; i++)
        {
            var ids = sequence.Routes[i].StopIds.Where(places.ContainsKey).ToList();
            if (ids.Count < 2) continue;
            var stops = ids.Select(id => places[id]).ToList();
            var (fit, source) = Shape(sequence, stops, tracks);
            routes.Add(new($"{sequence.LineId}/{sequence.Direction}/{i}", sequence.LineId, sequence.Mode, sequence.Direction, fit.Shape,
                ids.Select((id, n) => new RouteStop(id, n, fit.StopDistances[n])).ToList(), source));
        }
        return routes;
    }

    static (Fit, ShapeSource) Shape(RouteSequence sequence, List<LatLon> stops, OsmTracks? tracks)
    {
        if (sequence.Mode is Mode.Bus or Mode.CableCar)
        {
            var best = sequence.Shapes.Select(s => ShapeFitter.Fit(s, stops)).OfType<Fit>().MinBy(f => f.WorstStopM)
                ?? sequence.Shapes.Select(s => ShapeFitter.FitMost(s, stops)).OfType<(Fit Fit, int Missed)>().OrderBy(f => f.Missed).Select(f => f.Fit).FirstOrDefault();
            if (best is not null) return (best, ShapeSource.Tfl);
        }
        else if (tracks?.For(sequence.LineId, sequence.Mode)?.Path(stops, StationToTrackM, mayReverse: sequence.Mode == Mode.RiverBus) is { } path && Believable(path, stops))
        {
            return (path, ShapeSource.Osm);
        }
        var along = new double[stops.Count];
        for (var i = 1; i < along.Length; i++) along[i] = along[i - 1] + Geo.Metres(stops[i - 1], stops[i]);
        return (new(stops, along, 0), ShapeSource.Straight);
    }

    static bool Believable(Fit path, List<LatLon> stops) =>
        Enumerable.Range(1, stops.Count - 1).All(i =>
        {
            var (way, straight) = (path.StopDistances[i] - path.StopDistances[i - 1], Geo.Metres(stops[i - 1], stops[i]));
            return way <= straight * LongestDetour || way <= straight + DetourAllowedM;
        });
}
