using Transport.App.Network;
using Transport.Core;
using Transport.Core.Network;

namespace Transport.App.Tests.Network;

public sealed class RailRouteStoreTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory("rail-").FullName;
    readonly RailRouteStore store;

    public RailRouteStoreTests() => store = new(Path.Combine(folder, "rail-routes.db"));
    public void Dispose() => Directory.Delete(folder, true);

    static Route Made(string id) => new(id, "national-rail", Mode.NationalRail, "", [new(51.5, -0.1), new(51.51, -0.1), new(51.52, -0.12)], [new("A", 0, 0), new("B", 1, 2873.5)], ShapeSource.Osm);

    [Fact]
    public void A_route_comes_back_as_it_was()
    {
        store.Save("A* B*", new(Made("rail/1"), ["X*", "Y"], null));

        var found = new RailRouteStore(Path.Combine(folder, "rail-routes.db")).Find("A* B*")!;
        Assert.Null(found.Why);
        Assert.Equal(["X*", "Y"], found.Ignored);
        Assert.Equal(("rail/1", "national-rail", Mode.NationalRail, "", ShapeSource.Osm), (found.Route!.Id, found.Route.LineId, found.Route.Mode, found.Route.Direction, found.Route.Source));
        Assert.Equal(Made("rail/1").Shape, found.Route.Shape);
        Assert.Equal(Made("rail/1").Stops, found.Route.Stops);
        Assert.Equal("rail/1", Assert.Single(store.Routes()).Id);
    }

    [Fact]
    public void Asking_twice_waits_once_and_a_known_one_does_not_wait()
    {
        store.Save("A* B*", new(Made("rail/1"), [], null));
        store.Ask(["A* B*", "C* D*"]);
        store.Ask(["C* D*"]);

        Assert.Equal(["C* D*"], store.Waiting());
        Assert.Null(store.Find("C* D*"));
        Assert.Null(store.Find("never asked"));
        store.Save("C* D*", new(Made("rail/2"), [], null));
        Assert.Empty(store.Waiting());
    }

    [Fact]
    public void A_miss_keeps_its_reason_and_does_not_wait_again()
    {
        store.Ask(["A* B*"]);
        store.Save("A* B*", new(null, [], "no way from A to B"));
        store.Ask(["A* B*"]);

        Assert.Empty(store.Waiting());
        Assert.Equal((null, "no way from A to B"), (store.Find("A* B*")!.Route, store.Find("A* B*")!.Why));
        Assert.Equal([("A* B*", "no way from A to B")], store.Misses());
        Assert.Empty(store.Routes());
    }

    [Fact]
    public void Again_makes_all_wait_and_keeps_what_is_known_until_it_is_found_anew()
    {
        store.Save("A* B*", new(Made("rail/1"), [], null));
        store.Save("C* D*", new(null, [], "no way"));
        store.Again();

        Assert.Equal(["A* B*", "C* D*"], store.Waiting().Order());
        Assert.Equal("rail/1", store.Find("A* B*")!.Route!.Id);
        store.Save("A* B*", new(Made("rail/2"), [], null));
        Assert.Equal(["C* D*"], store.Waiting());
        Assert.Equal("rail/2", Assert.Single(store.Routes()).Id);
    }

    [Fact]
    public async Task Two_can_use_the_file_at_once()
    {
        var other = new RailRouteStore(Path.Combine(folder, "rail-routes.db"));
        var saving = Task.Run(() => { for (var i = 0; i < 200; i++) store.Save($"A* {i}*", new(Made($"rail/{i}"), [], null)); }, TestContext.Current.CancellationToken);
        var asking = Task.Run(() => { for (var i = 0; i < 200; i++) { other.Ask([$"B* {i}*"]); other.Find($"A* {i}*"); } }, TestContext.Current.CancellationToken);
        await Task.WhenAll(saving, asking);

        Assert.Equal((200, 200), (other.Routes().Count, store.Waiting().Count));
    }
}
