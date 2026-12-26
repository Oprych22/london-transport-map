using Transport.App.Network;
using Transport.Core;
using Transport.Core.Network;

namespace Transport.App.Map;

/// <summary>The pretend vehicles as browsers get them. Every message says that they are pretend.</summary>
public sealed class PretendMap : BackgroundService, IMovingMap
{
    static readonly TimeSpan Every = TimeSpan.FromSeconds(15);
    readonly NetworkStore network;
    readonly PretendVehicles vehicles;
    readonly Dictionary<string, Route> routes;
    readonly TimeProvider clock;

    public PretendMap(NetworkStore network, int total, TimeProvider clock)
    {
        (this.network, this.clock, vehicles, routes) = (network, clock, new(network.Routes, total), network.Routes.ToDictionary(r => r.Id));
        Newest = new(Picture());
    }

    public bool Pretend => true;
    public Latest<MapPicture> Newest { get; }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(Every, clock);
        while (await timer.WaitForNextTickAsync(stop)) Newest.Set(Picture());
    }

    MapPicture Picture()
    {
        var now = clock.GetUtcNow();
        return new(now, vehicles.At(now).ToDictionary(v => v.K, v => Placed.On(routes[v.R], v)));
    }

    public MapSources Sources(DateTimeOffset now) => new([.. Newest.Get().Value.Vehicles.Values.CountBy(v => v.Mode).Select(m => new MapSource(m.Key.ToString(), "ok", m.Value))], []);

    public VehicleDetails? Find(string key, DateTimeOffset now)
    {
        if (vehicles.Ahead(key, now) is not var (route, at, next)) return null;
        string Name(string stopId) => MapServer.ShortName(network.Find(stopId)?.Name ?? stopId);
        return new(key, route.LineId, route.Mode.ToString(), Name(route.Stops[^1].StopId), at.How, false, at.At, at.Off is not null, now.ToUnixTimeMilliseconds(),
            [.. next.Take(6).Select(s => new NextCall(Name(s.StopId), s.At.ToUnixTimeMilliseconds()))], Pretend: true);
    }
}
