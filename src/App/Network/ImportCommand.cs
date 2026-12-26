using Transport.Core.Network;

namespace Transport.App.Network;

public static class ImportCommand
{
    const string Tracks = "data/osm-rail.json", Kept = "data/tfl-routes";
    /// <summary>With a key TfL is reported to allow 500 a minute. Without one, about 50 a minute got through (seen 2026-12-25).</summary>
    static readonly TimeSpan WithKey = TimeSpan.FromMilliseconds(300), WithoutKey = TimeSpan.FromMilliseconds(1200);

    public static async Task<int> RunAsync(string database, bool reuse)
    {
        if (!File.Exists(Tracks))
        {
            Console.Error.WriteLine($"{Tracks} is missing. Run tools/fetch-osm.sh first");
            return 1;
        }
        OsmTracks tracks;
        using (var file = File.OpenRead(Tracks)) tracks = OsmTracks.Parse(file);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(database))!);
        var key = Environment.GetEnvironmentVariable("TFL_APP_KEY") is { Length: > 0 } value ? value : null;
        using var http = new HttpClient(new KeptResponses(Kept, reuse, new PacedRequests(key is null ? WithoutKey : WithKey,
            new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All })))
        {
            BaseAddress = new Uri("https://api.tfl.gov.uk"),
            Timeout = TimeSpan.FromMinutes(2),
        };
        try
        {
            var result = await new NetworkImport(http, key, TimeSpan.FromSeconds(5), tracks).RunAsync(database, default);
            Console.WriteLine($"{result.Lines} lines, {result.Routes} routes, stops: {string.Join(", ", result.Stops.Select(s => $"{s.Key} {s.Value}"))}");
            Console.WriteLine($"{result.Straight.Count} routes without a shape, drawn straight:{string.Concat(result.Straight.Select(r => "\n  " + r))}");
            if (result.Gone.Count > 0) Console.WriteLine($"No longer listed by TfL: {string.Join(", ", result.Gone)}");
            return 0;
        }
        catch (ImportRefusedException e)
        {
            Console.Error.WriteLine($"Import refused: {e.Message}");
            return 1;
        }
    }
}
