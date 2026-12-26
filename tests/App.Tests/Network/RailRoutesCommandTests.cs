using Transport.App.Network;
using Transport.Core;
using Transport.Core.Network;

namespace Transport.App.Tests.Network;

public sealed class RailRoutesCommandTests : IDisposable
{
    readonly string data = Directory.CreateTempSubdirectory("rail-command-").FullName;
    readonly RailRouteStore store;

    public RailRoutesCommandTests()
    {
        // One track, 0.02 degrees to the north, with a station at each end.
        File.WriteAllText(In("rail-tracks.json"), """{"elements":[{"type":"way","id":1,"geometry":[{"lat":51.5,"lon":0},{"lat":51.52,"lon":0}]}]}""");
        File.WriteAllText(In("naptan-rail.csv"), "ATCOCode,CommonName,Longitude,Latitude,Status\n9100A,A,0,51.5,active\n9100B,B,0,51.52,active\n");
        File.WriteAllText(In("rail-places.csv"), "stop_id,stop_name,stop_lat,stop_lon,stop_url\n");
        File.WriteAllText(In("list.txt"), "# a remark\nA*  B*   # another\n\n");
        store = new(In("rail-routes.db"));
    }

    string In(string file) => Path.Combine(data, file);
    public void Dispose() => Directory.Delete(data, true);

    [Fact]
    public void Finds_the_journeys_of_a_file()
    {
        Assert.Equal(0, RailRoutesCommand.Run(In("list.txt"), again: false, data));
        Assert.InRange(store.Find("A* B*")!.Route!.LengthM, 2200, 2250);
    }

    [Theory]
    [InlineData("typo.txt", null)]
    [InlineData("list.txt", "rail-tracks.json")]
    [InlineData("list.txt", "naptan-rail.csv")]
    public void What_is_missing_or_broken_costs_nothing_that_is_known(string list, string? broken)
    {
        store.Save("A* B*", new(new("rail/old", "national-rail", Mode.NationalRail, "", [new(51.5, 0), new(51.52, 0)], [new("A", 0, 0), new("B", 1, 2224)], ShapeSource.Osm), [], null));
        if (broken is not null) File.WriteAllText(In(broken), "{broken");

        Assert.Equal(1, RailRoutesCommand.Run(In(list), again: true, data));
        Assert.Equal("rail/old", store.Find("A* B*")!.Route!.Id);
        Assert.Empty(store.Waiting());
    }
}
