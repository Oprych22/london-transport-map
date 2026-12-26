using Transport.Core.Network;

namespace Transport.Core.Trips;

/// <summary>The same rough guess as walkMinutes in web/src/verdict.ts, for the walk at the far end. tests/fixtures/walks.json keeps the two alike.</summary>
public static class Walk
{
    const double Detour = 1.3, MetresPerMinute = 80;

    /// <summary>Whole minutes, rounded up, with the way between street and platform of a stop of this mode.</summary>
    public static int Minutes(LatLon from, LatLon to, Mode mode) =>
        (int)Math.Ceiling(Math.Round(Geo.Metres(from, to) * Detour, MidpointRounding.AwayFromZero) / MetresPerMinute) + mode switch { Mode.Bus => 0, Mode.Tram or Mode.RiverBus => 1, _ => 3 };
}
