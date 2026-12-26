using Transport.App.Network;
using Transport.App.Recording;
using Transport.Core;
using Transport.Core.Network;

namespace Transport.App.Tests.Recording;

public sealed class FeedSourcesTests
{
    static Route Line(string line, Mode mode, string direction, params string[] stops) =>
        new($"{line}/{direction}/0", line, mode, direction, [new(51.5, 0), new(51.5, 0.02)], stops.Select((s, i) => new RouteStop(s, i, i * 700)).ToList(), ShapeSource.Osm);

    [Fact]
    public void Every_station_of_each_Overground_and_Elizabeth_line_is_one_source_and_they_start_evenly_over_a_minute()
    {
        var network = new NetworkStore([], [], [Line("mildmay", Mode.Overground, "outbound", "p", "q"), Line("mildmay", Mode.Overground, "inbound", "q", "p"), Line("elizabeth", Mode.Elizabeth, "outbound", "q", "s"), Line("victoria", Mode.Tube, "outbound", "v", "w")]);
        var stations = FeedSources.Stations("key", network);
        Assert.Equal(["arrdep-mildmay-p", "arrdep-mildmay-q", "arrdep-elizabeth-q", "arrdep-elizabeth-s"], stations.Select(s => s.Source.Name));
        Assert.Equal([0, 15, 30, 45], stations.Select(s => s.Source.StartAfter.TotalSeconds));
        Assert.Equal([Mode.Overground, Mode.Overground, Mode.Elizabeth, Mode.Elizabeth], stations.Select(s => s.Mode));
    }
}
