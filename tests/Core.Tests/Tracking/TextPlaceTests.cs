using Transport.Core.Feeds;
using Transport.Core.Network;
using Transport.Core.Tracking;
using static Transport.Core.Tests.Made;

namespace Transport.Core.Tests.Tracking;

public class TextPlaceTests
{
    static readonly Route Line = Route("victoria/outbound/0", Mode.Tube, "a0 b1 c2 d3 e4");
    static readonly TimeSpan Far = TimeSpan.FromMinutes(5);

    /// <summary>With c, place 2, as the next call.</summary>
    static Named? Of(string? text) => TextPlace.Of(text, Line, 2, id => id);
    static bool Beyond(string text, TimeSpan? untilNextCall = null) => TextPlace.Beyond(Of(text)!.Value, 2, untilNextCall ?? Far);

    [Theory]
    [InlineData("At B", 1, 1, false, false), InlineData("At D Platform 2", 3, 3, false, true)]
    [InlineData("Left C", 2, 3, false, false), InlineData("Left D", 3, 4, false, true)]
    [InlineData("Approaching C", 1, 2, true, false), InlineData("Approaching E", 3, 4, true, true)]
    [InlineData("Between B and C", 1, 2, false, false), InlineData("Between D and E", 3, 4, false, true)]
    public void The_stops_a_text_names_and_whether_the_train_can_be_there(string text, int from, int to, bool approaching, bool beyond)
    {
        Assert.Equal(new Named(from, to, approaching), Of(text));
        Assert.Equal(beyond, Beyond(text));
    }

    [Theory]
    [InlineData("Between C and B"), InlineData("At Platform"), InlineData("At Z"), InlineData("North of B"), InlineData("Approaching A"), InlineData("Left E"), InlineData(null)]
    public void A_text_that_names_no_stop_of_the_route_or_two_against_its_order_gives_nothing(string? text) => Assert.Null(Of(text));

    [Fact]
    public void A_next_call_due_within_half_a_minute_may_be_behind_it_already()
    {
        Assert.False(Beyond("Left D", TimeSpan.FromSeconds(30)));
        Assert.True(Beyond("Left D", TimeSpan.FromSeconds(31)));
    }

    [Fact]
    public void A_stop_passed_twice_is_the_one_nearest_to_the_next_call()
    {
        var loop = Route("victoria/outbound/0", Mode.Tube, "a0 b1 c2 d3 b4 e5");
        Assert.Equal(new Named(4, 4, false), TextPlace.Of("At B", loop, 4, id => id));
        Assert.Equal(new Named(1, 1, false), TextPlace.Of("At B", loop, 2, id => id));
    }
}
