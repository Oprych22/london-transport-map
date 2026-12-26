using Transport.Core.Network;

namespace Transport.Core.Tests.Network;

public class RailPlacesTests
{
    const string Naptan = "ATCOCode,CommonName,Longitude,Latitude,Status\n", List = "\uFEFF\"stop_id\",\"stop_code\",\"stop_name\",\"stop_url\",\"stop_lon\",\"stop_lat\"\n";

    static IReadOnlyDictionary<string, RailPlace> Read(string naptan, string list) => RailPlaces.Read(new StringReader(naptan), new StringReader(list));

    [Fact]
    public void A_station_comes_from_NaPTAN_even_when_the_list_has_it()
    {
        var places = Read(Naptan + "9100BROMLYS,Bromley South Rail Station,0.01734,51.39998,active\n", List + "\"BROMLYS\",\"BMS\",\"BROMLEY SOUTH\",\"ATOC\",\"0.5\",\"51.9\"\n");

        Assert.Equal(new RailPlace("BROMLYS", "Bromley South", new(51.39998, 0.01734), true, "NAPTAN"), Assert.Single(places).Value);
    }

    [Fact]
    public void A_junction_comes_from_the_list()
    {
        var place = Read(Naptan, List + "\"WNDMLBJ\",\"\",\"WINDMILL BRIDGE JN\",\"woodpecker\",\"-0.0925\",\"51.3829\"\n")["WNDMLBJ"];

        Assert.Equal(new RailPlace("WNDMLBJ", "WINDMILL BRIDGE JN", new(51.3829, -0.0925), false, "woodpecker"), place);
    }

    [Fact]
    public void Columns_are_found_by_their_names_and_quotes_are_read()
    {
        var places = Read("Status,Latitude,CommonName,Longitude,ATCOCode\r\nactive,51.5,\"Mill, \"\"Old\"\" Hill\",-0.1,9100MILLHL\r\n", List);

        Assert.Equal(new RailPlace("MILLHL", "Mill, \"Old\" Hill", new(51.5, -0.1), true, "NAPTAN"), places["MILLHL"]);
    }

    [Fact]
    public void Rows_without_a_position_and_rows_from_UK2GTFS_are_left_out()
    {
        var places = Read(Naptan + "9100NOWHERE,Nowhere,,,active\n9100CLOSED,Closed,0.1,51.5,inactive\n9100ZERO,Zero,0,0,active\n",
            List + "\"SEA\",\"\",\"SEA\",\"BPLAN\",\"\",\"\"\n\"AGPL\",\"\",\"AGPL\",\"UK2GTFS\",\"0.1\",\"51.5\"\n");

        Assert.Empty(places);
    }

    [Fact]
    public void A_file_without_the_columns_is_refused() => Assert.Throws<FormatException>(() => Read("<html>\n", List));
}
