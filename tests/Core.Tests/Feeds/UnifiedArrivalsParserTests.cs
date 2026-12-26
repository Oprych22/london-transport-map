using System.Text;
using Transport.Core.Feeds;

namespace Transport.Core.Tests.Feeds;

public class UnifiedArrivalsParserTests
{
    static ParseResult Parse(string text) => UnifiedArrivalsParser.Parse(new MemoryStream(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void Reads_every_row_of_a_real_tube_response()
    {
        var result = UnifiedArrivalsParser.Parse(Fixture.Open("2026-12-25-closed/arr-tube.json"));

        Assert.Equal((47, 0), (result.Rows.Count, result.Skipped));
        Assert.Equal(["004", "221", "223", "225", "336"], result.Rows.Select(r => r.VehicleId).OfType<string>().Distinct().Order());
        Assert.Contains(result.Rows, r => r.VehicleId is null); // "****", "--T3" and "T3--" say nothing about which train it is
        var first = result.Rows[0];
        Assert.Equal(("waterloo-city", "940GZZLUBNK", "At Platform", "Westbound - Platform 7"), (first.LineId, first.StopId, first.LocationText, first.Platform));
        Assert.Equal(new DateTimeOffset(2026, 12, 25, 12, 20, 39, 381, TimeSpan.Zero), first.AsOf);
        Assert.Null(first.Registration);
    }

    [Fact]
    public void A_missing_destination_is_not_a_failure()
    {
        var train = UnifiedArrivalsParser.Parse(Fixture.Open("2026-12-25-closed/arr-tube.json")).Rows.First(r => r.StopId == "940GZZLUWYC");
        Assert.Null(train.DestinationId);
        Assert.Equal("Check Front of Train", train.DestinationName);
    }

    [Fact]
    public void Reads_a_bus_with_its_number_plate()
    {
        var bus = UnifiedArrivalsParser.Parse(Fixture.Open("2026-12-25-closed/arr-bus.json")).Rows[0];
        Assert.Equal((Mode.Bus, "LV74BYU", "LV74BYU", "inbound"), (bus.Mode, bus.VehicleId, bus.Registration, bus.Direction));
        Assert.Null(bus.LocationText);
        Assert.Null(bus.DestinationId); // sent as ""
    }

    [Fact]
    public void A_broken_row_is_skipped_and_counted()
    {
        const string good = """{"modeName":"dlr","lineId":"dlr","lineName":"DLR","naptanId":"940GZZDLBNK","expectedArrival":"2026-12-29T09:00:00Z","timeToLive":"2026-12-29T09:00:00Z","timestamp":"2026-12-29T08:58:00Z","vehicleId":""}""";
        var result = Parse($"[{good},{good.Replace("\"2026-12-29T09:00:00Z\"", "\"soon\"")},{good.Replace("940GZZDLBNK", "")},{good.Replace("\"modeName\":\"dlr\"", "\"modeName\":\"rocket\"")},null,7]");

        Assert.Equal(5, result.Skipped);
        Assert.Null(Assert.Single(result.Rows).VehicleId);
    }

    [Fact]
    public void An_empty_list_is_no_rows() => Assert.Empty(Parse("[]").Rows);
}
