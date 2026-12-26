namespace Transport.Core;

public enum Mode { Tube, Dlr, Overground, Elizabeth, Tram, Bus, RiverBus, CableCar, NationalRail }

public readonly record struct LatLon(double Lat, double Lon);

/// <summary>GroupId is shared by every stop of one station or interchange.</summary>
public record Stop(string Id, string Name, string? Letter, Mode Mode, double Lat, double Lon, string GroupId);

public static class Modes
{
    static readonly Dictionary<string, Mode> ByTflName = new()
    {
        ["tube"] = Mode.Tube, ["dlr"] = Mode.Dlr, ["overground"] = Mode.Overground, ["elizabeth-line"] = Mode.Elizabeth,
        ["tram"] = Mode.Tram, ["bus"] = Mode.Bus, ["river-bus"] = Mode.RiverBus, ["cable-car"] = Mode.CableCar,
    };

    public static IReadOnlyCollection<string> TflNames => ByTflName.Keys;
    public static Mode? FromTfl(string? name) => name is not null && ByTflName.TryGetValue(name, out var mode) ? mode : null;
}
