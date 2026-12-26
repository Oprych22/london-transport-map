using System.Text;
using Transport.Core.Feeds;

namespace Transport.Core.Tests.Feeds;

public class CountdownParserTests
{
    const string Header = "[4,\"1.0\",1798201431723]\n";
    const string Bus = """[1,"36407","490007882K","257","257",2,"Stratford",6909,55073,"LV74BYU",1798202053000,1798202083000]""";
    static ParseResult Parse(string text) => CountdownParser.Parse(new MemoryStream(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void Reads_every_row_of_a_real_response()
    {
        var result = CountdownParser.Parse(Fixture.Open("2026-12-25-closed/countdown-all.txt"));

        Assert.Equal((78, 0), (result.Rows.Count, result.Skipped));
        Assert.Equal(30, result.Rows.Count(r => r.Mode == Mode.Bus));
        var trams = result.Rows.Where(r => r.Mode == Mode.Tram).ToList();
        Assert.Equal(48, trams.Count);
        Assert.All(trams, t => Assert.Equal("tram", t.LineId));
        Assert.All(result.Rows, r => Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1798201431723), r.AsOf));
        Assert.All(result.Rows, r => Assert.True(r.IsLive));
    }

    [Fact]
    public void Reads_a_bus()
    {
        var bus = Assert.Single(Parse(Header + Bus).Rows);
        Assert.Equal("55073", bus.TripId);

        Assert.Equal(("countdown", Mode.Bus, "257", "257"), (bus.Source, bus.Mode, bus.LineId, bus.LineName));
        Assert.Equal(("LV74BYU", "LV74BYU"), (bus.VehicleId, bus.Registration));
        Assert.Equal(("490007882K", "inbound", "Stratford"), (bus.StopId, bus.Direction, bus.DestinationName));
        Assert.Null(bus.DestinationId);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1798202053000), bus.Expected);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1798202083000), bus.Expires);
    }

    [Fact]
    public void Direction_1_is_outbound() =>
        Assert.Equal("outbound", Assert.Single(Parse(Header + Bus.Replace("\"257\",2,", "\"257\",1,")).Rows).Direction);

    [Fact]
    public void Line_ids_are_lower_case_as_in_the_route_data()
    {
        var bus = Assert.Single(Parse(Header + Bus.Replace("\"257\",\"257\"", "\"N9\",\"N9\"")).Rows);
        Assert.Equal(("n9", "N9"), (bus.LineId, bus.LineName));
    }

    [Fact]
    public void A_boat_is_a_river_bus_by_its_pier() =>
        Assert.Equal(Mode.RiverBus, Assert.Single(Parse(Header + Bus.Replace("490007882K", "9300BFR1")).Rows).Mode);

    [Theory]
    [InlineData("not json")]
    [InlineData("[2.5]")]
    [InlineData("[99999999999]")]
    [InlineData("""[1,"36407","490007882K","257","257",1.5,"Stratford",6909,55073,"LV74BYU",1798202053000,1798202083000]""")]
    [InlineData("""[1,"36407","490007882K"]""")]
    [InlineData("""[1,"36407",null,"257","257",2,"Stratford",6909,55073,"LV74BYU",1798202053000,1798202083000]""")]
    [InlineData("""[1,"36407","490007882K","257","257",2,"Stratford",6909,55073,"LV74BYU","soon",1798202083000]""")]
    [InlineData("""[1,"36407","490007882K","257","257",2,"Stratford",6909,55073,"LV74BYU",99999999999999999,1798202083000]""")]
    public void A_broken_row_is_skipped_and_counted(string broken)
    {
        var result = Parse($"{Header}{broken}\n{Bus}\n\n");
        Assert.Equal((1, 1), (result.Rows.Count, result.Skipped));
    }

    [Fact]
    public void Without_its_header_there_is_no_age_so_it_is_refused() =>
        Assert.Throws<FormatException>(() => Parse(Bus));
}
