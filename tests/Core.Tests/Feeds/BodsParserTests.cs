using System.Text;
using Transport.Core.Feeds;

namespace Transport.Core.Tests.Feeds;

public class BodsParserTests
{
    static Stream Siri(string activities) => new MemoryStream(Encoding.UTF8.GetBytes(
        $"""<Siri version="2.0" xmlns="http://www.siri.org.uk/siri"><ServiceDelivery><ResponseTimestamp>2027-01-05T12:00:00+00:00</ResponseTimestamp><VehicleMonitoringDelivery>{activities}</VehicleMonitoringDelivery></ServiceDelivery></Siri>"""));

    static string Bus(string plate, string at = "2027-01-05T11:59:40+00:00", string lat = "51.53788", string direction = "1") =>
        $"<VehicleActivity><RecordedAtTime>{at}</RecordedAtTime><MonitoredVehicleJourney><LineRef>405</LineRef><DirectionRef>{direction}</DirectionRef><PublishedLineName>83</PublishedLineName>"
        + $"<VehicleLocation><Longitude>-0.302024</Longitude><Latitude>{lat}</Latitude></VehicleLocation>{plate}</MonitoredVehicleJourney></VehicleActivity>";

    [Fact]
    public void Reads_plate_route_place_and_time()
    {
        var result = BodsParser.Parse(Siri(Bus("<VehicleRef>lv23 djf</VehicleRef>")));

        Assert.Equal(new GpsFix("LV23DJF", "83", 51.53788, -0.302024, new(2027, 1, 5, 11, 59, 40, TimeSpan.Zero), "outbound"), Assert.Single(result.Fixes));
        Assert.Equal(0, result.Skipped);
        Assert.Equal(new(2027, 1, 5, 12, 0, 0, TimeSpan.Zero), result.MadeAt);
    }

    [Fact]
    public void A_bus_without_a_plate_is_kept_and_one_without_a_place_or_time_is_skipped()
    {
        var result = BodsParser.Parse(Siri(Bus("") + Bus("<VehicleRef>A1</VehicleRef>", lat: "") + Bus("<VehicleRef>A2</VehicleRef>", at: "yesterday") + Bus("<VehicleRef>A3</VehicleRef>")));

        Assert.Equal([null, "A3"], result.Fixes.Select(f => f.Plate));
        Assert.Equal(2, result.Skipped);
    }

    [Fact]
    public void An_answer_that_breaks_off_is_an_error() =>
        Assert.Throws<System.Xml.XmlException>(() => BodsParser.Parse(new MemoryStream(Encoding.UTF8.GetBytes("<Siri><ServiceDelivery>"))));

    [Theory]
    [InlineData("1", "outbound"), InlineData("2", "inbound"), InlineData("inbound", "inbound"), InlineData("INBOUND", "inbound"), InlineData("clockwise", null)]
    public void The_direction_is_named_as_the_routes_name_it(string said, string? direction) =>
        Assert.Equal(direction, Assert.Single(BodsParser.Parse(Siri(Bus("", direction: said))).Fixes).Direction);
}
