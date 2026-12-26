using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.FileProviders;
using Transport.App.Api;
using Transport.App.Network;
using Transport.Core;
using Transport.Core.Network;

namespace Transport.App.Map;

/// <summary>Serves the map page, the base map, the routes and the vehicles, whether live or pretend.</summary>
public static class MapServer
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>The map with made-up vehicles, for looking at a busy day at any time.</summary>
    public static WebApplication BuildPretend(NetworkStore network, int vehicles, string webFolder, string dataFolder, string address)
    {
        var builder = Builder(webFolder, address);
        var map = new PretendMap(network, vehicles, TimeProvider.System);
        builder.Services.AddSingleton<IHostedService>(map);
        var app = builder.Build();
        var socket = app.ServeMap(network, map, webFolder, dataFolder, TimeProvider.System);
        app.MapGet("/health", () => Results.Json(new { State = "ok", Vehicles = "pretend", Sockets = socket.Open }, Json));
        return app;
    }

    public static WebApplicationBuilder Builder(string webFolder, string address, PublicSide? open = null)
    {
        var builder = WebApplication.CreateEmptyBuilder(new() { ContentRootPath = Path.GetFullPath(webFolder) });
        builder.WebHost.UseKestrelCore().UseUrls(open is null ? [address] : [address, open.Address]);
        builder.Services.AddRoutingCore();
        builder.Services.AddResponseCompression(o =>
        {
            o.EnableForHttps = true; // nothing secret is served
            o.MimeTypes = [.. ResponseCompressionDefaults.MimeTypes, "image/svg+xml"];
        });
        // Not lower: request lines hold the query, and that says roughly where someone is.
        builder.Logging.AddSimpleConsole().SetMinimumLevel(LogLevel.Warning);
        return builder;
    }

    /// <summary>Everything the page asks for. The app must come from <see cref="Builder"/>.</summary>
    public static MapSocket ServeMap(this WebApplication app, NetworkStore network, IMovingMap map, string webFolder, string dataFolder, TimeProvider clock, PublicSide? open = null)
    {
        app.UseResponseCompression();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20), KeepAliveTimeout = TimeSpan.FromSeconds(20) });
        var files = new PhysicalFileProvider(Path.GetFullPath(webFolder));
        app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = files,
            // Vite puts a hash of the content in the names under assets/; everything else is checked each time.
            OnPrepareResponse = f => f.Context.Response.Headers.CacheControl =
                f.Context.Request.Path.StartsWithSegments("/assets") ? "public, max-age=31536000, immutable" : "no-cache",
        });

        var tiles = Path.GetFullPath(Path.Combine(dataFolder, "london.pmtiles"));
        app.MapGet("/tiles/london.pmtiles", () => Results.File(tiles, "application/octet-stream", lastModified: File.GetLastWriteTimeUtc(tiles), enableRangeProcessing: true));

        var kinds = new Dictionary<string, byte[]>
        {
            ["rail"] = Bytes(network.Routes.Where(r => r.Mode != Mode.Bus).Select(Shown)),
            ["bus"] = Bytes(network.Routes.Where(r => r.Mode == Mode.Bus).Select(Shown)),
        };
        var version = Convert.ToHexStringLower(SHA256.HashData([.. kinds["rail"], .. kinds["bus"]]))[..16];
        object Shown(Route r) => new { r.Id, Line = r.LineId, Mode = r.Mode.ToString(), To = Name(r.Stops[^1].StopId), Length = Math.Round(r.LengthM, 1), Shape = Encode(r.Shape) };
        string Name(string stopId) => network.Find(stopId) is { } stop ? ShortName(stop.Name) : stopId;
        app.MapGet("/api/routes/{kind}", (string kind) => kinds.TryGetValue(kind, out var body) ? Results.Bytes(body, "application/json", entityTag: new($"\"{version}\"")) : Results.NotFound());

        var stations = Bytes(network.Routes.Where(r => r.Mode is not (Mode.Bus or Mode.CableCar)).SelectMany(r => r.Stops.Select(s => s.StopId)).Distinct()
            .Select(network.Find).OfType<Stop>().DistinctBy(s => (s.GroupId, ShortName(s.Name)))
            .Select(s => new { Name = ShortName(s.Name), Mode = s.Mode.ToString(), s.Lat, s.Lon, Group = s.GroupId }));
        app.MapGet("/api/stations", () => Results.Bytes(stations, "application/json"));

        // A slash inside the key, as in "victoria/101", comes through as %2F.
        app.MapGet("/api/vehicles/{key}", (string key) =>
            map.Find(key.Replace("%2F", "/", StringComparison.OrdinalIgnoreCase), clock.GetUtcNow()) is { } details ? Results.Json(details, Json) : Results.NotFound());
        app.MapStops(network);
        return app.MapSockets(map, version, clock, open: open);
    }

    static byte[] Bytes(object value) => JsonSerializer.SerializeToUtf8Bytes(value, Json);

    /// <summary>"Brixton Underground Station" is "Brixton" on a map.</summary>
    public static string ShortName(string name)
    {
        foreach (var end in (string[])[" Underground Station", " DLR Station", " Rail Station", " Tram Stop", "-Underground"])
            if (name.EndsWith(end, StringComparison.Ordinal)) return name[..^end.Length];
        return name;
    }

    /// <summary>Google's polyline format, 5 decimals: about a metre.</summary>
    public static string Encode(IReadOnlyList<LatLon> line)
    {
        var text = new StringBuilder();
        var (lat, lon) = (0, 0);
        foreach (var point in line)
        {
            var (toLat, toLon) = ((int)Math.Round(point.Lat * 1e5), (int)Math.Round(point.Lon * 1e5));
            Add(toLat - lat);
            Add(toLon - lon);
            (lat, lon) = (toLat, toLon);
        }
        return text.ToString();

        void Add(int step)
        {
            var value = step < 0 ? ~(step << 1) : step << 1;
            for (; value >= 32; value >>= 5) text.Append((char)((32 | (value & 31)) + 63));
            text.Append((char)(value + 63));
        }
    }
}
