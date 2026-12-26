using Transport.App.Map;
using Transport.Core;
using Transport.Core.Network;

namespace Transport.App.Tests.Map;

public class PretendVehiclesTests
{
    static readonly DateTimeOffset Noon = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

    static Route Line(string id, Mode mode) => new($"{id}/outbound/0", id, mode, "outbound", [new(51.5, -0.1), new(51.5, 0), new(51.52, 0.05)],
        [new("a", 0, 0), new("b", 1, 3000), new("c", 2, 6900), new("d", 3, 10_900)], ShapeSource.Osm);
    static readonly PretendVehicles Pretend = new([Line("victoria", Mode.Tube), Line("159", Mode.Bus)], 20);

    [Fact]
    public void Each_vehicle_only_goes_forward_within_a_trip_and_stays_on_its_route()
    {
        var before = new Dictionary<string, MapVehicle>();
        for (var at = Noon; at < Noon.AddHours(2); at = at.AddSeconds(15))
            foreach (var vehicle in Pretend.At(at))
            {
                Assert.All(vehicle.M.Zip(vehicle.M.Skip(1)), m => Assert.True(m.First <= m.Second));
                Assert.All(vehicle.M, m => Assert.InRange(m, 0, 10_900));
                if (before.TryGetValue(vehicle.K, out var last) && last.N == vehicle.N) Assert.Equal(last.M[3], vehicle.M[0], 1);
                before[vehicle.K] = vehicle;
            }
        Assert.InRange(before.Count, 20, 60);
    }

    [Fact]
    public void Trains_are_estimated_and_most_buses_measured()
    {
        var all = Pretend.At(Noon);
        Assert.All(all.Where(v => v.R.StartsWith("victoria")), v => Assert.Equal("est", v.How));
        Assert.Contains(all, v => v is { How: "gps" });
        Assert.All(all.Where(v => v.R.StartsWith("159")), v => Assert.True(v.How is "gps" or "est"));
    }

    [Fact]
    public void Next_stops_are_ahead_in_order_and_end_where_the_route_ends()
    {
        foreach (var vehicle in Pretend.At(Noon))
        {
            var next = Pretend.Ahead(vehicle.K, Noon)!.Value.Next;
            Assert.All(next, s => Assert.True(s.At >= Noon));
            Assert.All(next.Zip(next.Skip(1)), s => Assert.True(s.First.At < s.Second.At));
            Assert.All(next, s => Assert.True(s.DistanceM >= vehicle.M[0] - 0.1));
        }
        Assert.Null(Pretend.Ahead("nothing", Noon));
    }
}
