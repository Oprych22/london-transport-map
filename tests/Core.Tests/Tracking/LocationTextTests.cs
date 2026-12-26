using Transport.Core.Network;
using Transport.Core.Tracking;

namespace Transport.Core.Tests.Tracking;

public class LocationTextTests
{
    public static TheoryData<string, LocationText> Forms => new()
    {
        { "At Platform", new LocationText.At(null) },
        { "At Wembley Central Platform 1", new LocationText.At("Wembley Central") },
        { "At Stockwell", new LocationText.At("Stockwell") },
        { "Between Park Royal and Alperton", new LocationText.Between("Park Royal", "Alperton") },
        { "Between Elephant and Castle and Lambeth North", new LocationText.Between("Elephant and Castle", "Lambeth North") },
        { "Approaching Oxford Circus", new LocationText.Approaching("Oxford Circus") },
        { "Approaching Oxford Circus Platform 2", new LocationText.Approaching("Oxford Circus") },
        { "Left Queensway", new LocationText.Left("Queensway") },
        { "Departed Queensway", new LocationText.Left("Queensway") },
        { "Leaving Queensway", new LocationText.Left("Queensway") },
        { "North of Queen's Park", LocationText.Nothing },
        { "Between", LocationText.Nothing },
        { "", LocationText.Nothing },
    };

    [Theory, MemberData(nameof(Forms))]
    public void Reads_the_forms_seen(string text, LocationText expected) =>
        Assert.Equal(expected, LocationText.Parse(text, name => PlaceName.Plain(name) is "elephant and castle" or "lambeth north" or "park royal" or "alperton"));

    [Theory]
    [InlineData("King's Cross St. Pancras Underground Station", "Kings Cross St Pancras")]
    [InlineData("Elephant & Castle Underground Station", "Elephant and Castle")]
    [InlineData("Edgware Road (Circle Line) Underground Station", "Edgware Road (Circle)")]
    [InlineData("Paddington (H&C Line)-Underground", "Paddington")]
    [InlineData("Shepherd's Bush (Central) Underground Station", "Shepherds Bush")]
    public void Names_of_one_place_are_the_same(string stop, string text) => Assert.Equal(PlaceName.Plain(stop), PlaceName.Plain(text));
}
