using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Transport.Core;
using Transport.Core.Network;

namespace Transport.App.Network;

/// <summary>Finds the line of every National Rail journey that waits for one. A program by itself, as the tracks take more memory than the map has to spare.</summary>
public static class RailRoutesCommand
{
    const string Tracks = "rail-tracks.json", Stations = "naptan-rail.csv", Junctions = "rail-places.csv", Database = "rail-routes.db";
    const double South = 51.2, West = -1.1, North = 51.85, East = 0.4; // as in tools/fetch-rail.sh

    /// <summary>File: journeys to ask for first, one list of places on a line, with # before a remark. Again: also those that are known.</summary>
    public static int Run(string? file, bool again, string data = "data")
    {
        string In(string name) => Path.Combine(data, name);
        if (new[] { Tracks, Stations, Junctions }.Select(In).FirstOrDefault(f => !File.Exists(f)) is { } missing)
        {
            Console.Error.WriteLine($"{missing} is missing. Run tools/fetch-rail.sh first");
            return 1;
        }
        // All is read before anything is changed: a mistake in a name must not cost what is known.
        var clock = Stopwatch.StartNew();
        List<string> asked;
        IReadOnlyDictionary<string, RailPlace> places;
        TrackGraph tracks;
        try
        {
            asked = file is null ? [] : File.ReadLines(file).Select(l => string.Join(' ', l.Split('#')[0].Split(' ', StringSplitOptions.RemoveEmptyEntries))).Where(l => l.Length > 0).ToList();
            using (StreamReader stations = new(In(Stations)), junctions = new(In(Junctions))) places = RailPlaces.Read(stations, junctions);
            using var json = File.OpenRead(In(Tracks));
            tracks = OsmTracks.AllWays(json);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or JsonException)
        {
            Console.Error.WriteLine($"Nothing was changed. {e.Message}");
            return 1;
        }
        var store = new RailRouteStore(In(Database));
        if (again) store.Again();
        store.Ask(asked);
        var waiting = store.Waiting();
        if (waiting.Count == 0) { Console.WriteLine("Nothing waits"); return 0; }
        var ways = new RailWays(tracks, places, p => p is { Lat: >= South and <= North, Lon: >= West and <= East });
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Tracks and {places.Count} places read in {clock.Elapsed.TotalSeconds:0.0} s"));

        var (found, ignored, slowest) = (0, new ConcurrentBag<string>(), new ConcurrentBag<double>());
        Parallel.ForEach(waiting, new ParallelOptions { MaxDegreeOfParallelism = 4 }, key =>
        {
            var one = Stopwatch.StartNew();
            var way = ways.Find(RailWays.Read(key));
            store.Save(key, way);
            slowest.Add(one.Elapsed.TotalSeconds);
            foreach (var place in way.Ignored) ignored.Add(place);
            if (way.Route is not null) Interlocked.Increment(ref found);
            var ends = key.Split(' ') is [var first, .., var last] ? $"{first} to {last}" : key;
            Console.WriteLine(way.Route is { } route ? string.Create(CultureInfo.InvariantCulture, $"{route.LengthM / 1000,6:0.0} km  {ends}, {route.Stops.Count} places  {route.Id}") : $"  none     {ends}: {way.Why}");
        });
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{found} found, {waiting.Count - found} not, in {clock.Elapsed.TotalSeconds:0.0} s; the slowest took {slowest.Max():0.0} s; most memory {Process.GetCurrentProcess().PeakWorkingSet64 / 1e6:0} MB"));
        if (!ignored.IsEmpty) Console.WriteLine($"Places ignored: {string.Join(", ", ignored.CountBy(p => p).OrderByDescending(p => p.Value).Select(p => $"{p.Key} {p.Value}"))}");
        return 0;
    }
}
