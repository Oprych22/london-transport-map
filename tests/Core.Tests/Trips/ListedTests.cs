using Transport.Core.Feeds;
using Transport.Core.Trips;
using static Transport.Core.Tests.Made;

namespace Transport.Core.Tests.Trips;

public class ListedTests
{
    static readonly TimeSpan SameCall = TimeSpan.FromSeconds(90);

    /// <summary>A row at Poplar. The train the tracker still holds was due 20 s ago.</summary>
    static Prediction At(double inSec, string to = "bank", string? direction = "inbound", string? vehicle = null, string? trip = null, bool cancelled = false) =>
        Row("dlr", Mode.Dlr, vehicle, "poplar", inSec, direction, to) with { TripId = trip, Cancelled = cancelled };
    static Prediction? Now(Prediction known, params Prediction[] rows) => Listed.Now(known, rows, SameCall);

    [Fact]
    public void A_train_without_an_ID_is_not_given_the_row_of_one_to_another_destination() => Assert.Null(Now(At(-20), At(20, to: "stratford")));

    [Fact]
    public void Nor_of_one_in_the_other_direction() => Assert.Null(Now(At(-20), At(20, direction: "outbound")));

    [Fact]
    public void Its_own_row_40_s_later_is_found()
    {
        var own = At(20);
        Assert.Same(own, Now(At(-20), At(15, to: "stratford"), own));
    }

    [Fact]
    public void A_row_without_a_direction_matches_either()
    {
        var own = At(20, direction: null);
        Assert.Same(own, Now(At(-20), own));
        Assert.Same(own, Now(At(-20, direction: "outbound"), own));
    }

    [Fact]
    public void A_train_with_an_ID_is_found_whatever_its_direction_and_destination_say()
    {
        var own = At(20, to: "stratford", direction: "outbound", vehicle: "201");
        Assert.Same(own, Now(At(-20, vehicle: "201"), own));
    }

    [Fact]
    public void Another_trip_id_is_another_call()
    {
        Assert.Null(Now(At(-20, vehicle: "201", trip: "t1"), At(20, vehicle: "201", trip: "t2")));
        Assert.NotNull(Now(At(-20, vehicle: "201", trip: "t1"), At(20, vehicle: "201")));
    }

    [Fact]
    public void Cancelled_rows_and_those_over_90_s_away_are_not_it()
    {
        Assert.Null(Now(At(-20), At(20, cancelled: true)));
        Assert.Null(Now(At(-20), At(71)));
        Assert.NotNull(Now(At(-20), At(70)));
    }

    [Fact]
    public void Of_two_that_fit_the_nearer_in_time_is_it()
    {
        var (near, far) = (At(-10), At(40));
        Assert.Same(near, Now(At(-20), far, near));
    }

    [Fact]
    public void A_train_with_a_timetable_is_known_by_it_however_late_it_is()
    {
        Prediction Due(double inSec, double late) => Row("mildmay", Mode.Overground, null, "b", inSec + late, direction: null, to: "f") with { Scheduled = Noon.AddSeconds(inSec) };
        Assert.Equal(Due(300, 240), Listed.Now(Due(300, 0), [Due(300, 240), Due(600, -300)], TimeSpan.FromSeconds(90)));
        Assert.Null(Listed.Now(Due(300, 0), [Due(600, -300)], TimeSpan.FromSeconds(90)));
    }
}
