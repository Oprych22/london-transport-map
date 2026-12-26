using Transport.Core.Network;

namespace Transport.Core.Tests.Network;

public class StopGroupsTests
{
    static SequenceStop Stop(string id, string? parent, string? ics) => new(id, id, null, 0, 0, parent, ics);

    [Fact]
    public void Groups_all_stops_of_one_station()
    {
        var stops = new[] { ("routes/73-inbound.json", Mode.Bus), ("routes/victoria-outbound.json", Mode.Tube) }
            .SelectMany(f => RouteSequenceParser.Parse(Fixture.Open(f.Item1), f.Item2)!.Stops);

        var groups = StopGroups.Of(stops);

        Assert.Equal("HUBKGX", groups["940GZZLUKSX"]);
        Assert.Equal("HUBKGX", groups["490001172X"]); // by its parent
        Assert.Equal("HUBKGX", groups["490000129R"]); // has no parent, only the same interchange code
        Assert.NotEqual("HUBKGX", groups["490012837K"]);
    }

    [Fact]
    public void A_stop_with_nothing_in_common_is_its_own_group() =>
        Assert.Equal("A", StopGroups.Of([Stop("A", "A", "1"), Stop("B", null, null)])["A"]);

    [Fact]
    public void Codes_shared_across_town_do_not_join_stops()
    {
        // TfL gives Queen Street Place in the City the parent and code of Riverside Campus in Barking.
        var groups = StopGroups.Of([
            new("490011362S", "Queen Street Place", null, 51.50996, -0.09336, "490G000719", "1011362"),
            new("490000719Y", "Riverside Campus", null, 51.5217, 0.11962, "490G000719", "1011362"),
            new("490000719Z", "Riverside Campus", null, 51.52137, 0.11963, "490G000719", "1011362")]);
        Assert.Equal(groups["490000719Y"], groups["490000719Z"]);
        Assert.NotEqual(groups["490000719Y"], groups["490011362S"]);
    }

    [Fact]
    public void Missing_codes_do_not_join_stops()
    {
        var groups = StopGroups.Of([Stop("A", null, null), Stop("B", null, null), Stop("C", "", ""), Stop("D", "", "")]);
        Assert.Equal(4, groups.Values.Distinct().Count());
    }
}
