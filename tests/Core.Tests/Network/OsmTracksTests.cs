using System.Text;
using Transport.Core.Network;

namespace Transport.Core.Tests.Network;

public class OsmTracksTests
{
    const string Osm = """
        {"elements":[
          {"type":"relation","id":1,"tags":{"route":"subway","ref":"Hammersmith & City","network":"London Underground"},"members":[{"type":"way","ref":10,"role":""},{"type":"way","ref":11,"role":"platform"},{"type":"node","ref":5,"role":"stop"}]},
          {"type":"relation","id":2,"tags":{"route":"light_rail","ref":"B-L","network":"Docklands Light Railway"},"members":[{"type":"way","ref":11,"role":""}]},
          {"type":"relation","id":3,"tags":{"route":"tram","ref":"3","network":"London Trams"},"members":[{"type":"way","ref":99,"role":""}]},
          {"type":"way","id":10,"nodes":[1,2],"geometry":[{"lat":51.5,"lon":0},{"lat":51.5,"lon":0.01}]},
          {"type":"way","id":11,"nodes":[3,4],"geometry":[{"lat":51.6,"lon":0},{"lat":51.6,"lon":0.01}]},
          {"type":"way","id":12,"tags":{"route":"ferry"},"nodes":[6,7],"geometry":[{"lat":51.7,"lon":0},{"lat":51.7,"lon":0.01}]}
        ]}
        """;
    readonly OsmTracks tracks = OsmTracks.Parse(new MemoryStream(Encoding.UTF8.GetBytes(Osm)));
    static readonly LatLon[] Stops = [new(51.5, 0.001), new(51.5, 0.009)];

    [Fact]
    public void Each_line_has_only_its_own_tracks()
    {
        Assert.NotNull(tracks.For("hammersmith-city", Mode.Tube)!.Path(Stops, 100));
        Assert.Null(tracks.For("hammersmith-city", Mode.Tube)!.Path(Stops.Select(s => s with { Lat = 51.6 }).ToList(), 100)); // a platform is not a track
        Assert.NotNull(tracks.For("dlr", Mode.Dlr)!.Path(Stops.Select(s => s with { Lat = 51.6 }).ToList(), 100));
        Assert.NotNull(tracks.For("rb1", Mode.RiverBus)!.Path(Stops.Select(s => s with { Lat = 51.7 }).ToList(), 100));
    }

    [Fact]
    public void A_line_without_tracks_has_none()
    {
        Assert.Null(tracks.For("victoria", Mode.Tube));
        Assert.Null(tracks.For("tram", Mode.Tram)); // its only way is not in the file
        Assert.Null(tracks.For("73", Mode.Bus));
    }

    [Fact]
    public void All_ways_are_one_network_whatever_line_they_belong_to()
    {
        const string json = """{"elements":[{"type":"way","id":1,"geometry":[{"lat":51.5,"lon":0},{"lat":51.51,"lon":0}]},{"type":"way","id":2,"geometry":[{"lat":51.51,"lon":0},{"lat":51.52,"lon":0}]}]}""";
        var tracks = OsmTracks.AllWays(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json)));

        Assert.InRange(tracks.Path([new(51.5, 0), new(51.52, 0)], 100)!.StopDistances[1], 2200, 2250);
    }
}
