using System.Text.Json;
using System.Text.Json.Serialization;
using Transport.Core;
using Transport.Core.Network;

namespace Transport.App.Map;

/// <summary>
/// One vehicle as the browser gets it, with short names because thousands go out at a time. K: key. N: trip, which changes when it turns
/// round. R: route id. T: server time of the first point, in ms. M: metres along the route, one point every <see cref="StepSec"/> s, or two
/// a minute apart for a browser that is zoomed out. How: "gps" or "est". At: when the data is from, in ms. Off: where it is when it has left
/// its route, as longitude and latitude. To: where it goes, only when that is not the end of the route. P: metres along the route where GPS measured
/// it, at At; M is where it should be since. V: how fast buses go on the road from there, in m/s.
/// </summary>
public sealed record MapVehicle(string K, long N, string R, long T, double[] M, string How, long At, double[]? Off = null, string? To = null, double? P = null, double? V = null)
{
    public const int StepSec = 5, Points = 13;
}

/// <summary>A vehicle and the part of the map it is in during its path.</summary>
public sealed record Placed(MapVehicle Vehicle, Mode Mode, double South, double West, double North, double East)
{
    public static Placed On(Route route, MapVehicle vehicle)
    {
        if (vehicle.Off is [var lon, var lat]) return new(vehicle, route.Mode, lat, lon, lat, lon);
        var (from, middle, to) = (route.At(vehicle.M[0]), route.At(vehicle.M[vehicle.M.Length / 2]), route.At(vehicle.M[^1]));
        return new(vehicle, route.Mode, Math.Min(from.Lat, Math.Min(middle.Lat, to.Lat)), Math.Min(from.Lon, Math.Min(middle.Lon, to.Lon)),
            Math.Max(from.Lat, Math.Max(middle.Lat, to.Lat)), Math.Max(from.Lon, Math.Max(middle.Lon, to.Lon)));
    }
}

/// <summary>Every vehicle by key. It never changes: the next one replaces it, so all browsers can read the same one.</summary>
public sealed record MapPicture(DateTimeOffset At, IReadOnlyDictionary<string, Placed> Vehicles);

/// <summary>State is "ok", "degraded", "down", or "absent" when there is no feed for the mode yet.</summary>
public sealed record MapSource(string Name, string State, int Count, string? Words = null);
public sealed record ClosedLine(string Line, string Words);
/// <summary>Note: a sentence for the browser to show, when what it says about closed lines may be out of date.</summary>
public sealed record MapSources(IReadOnlyList<MapSource> Sources, IReadOnlyList<ClosedLine> Closed, string? Note = null);

public sealed record NextCall(string Name, long At);
/// <summary>Text: placed by what the Tube says about where the train is, and not by times alone.</summary>
public sealed record VehicleDetails(string Key, string Line, string Mode, string To, string How, bool Text, long At, bool OffRoute, long ServerNow,
    IReadOnlyList<NextCall> Next, bool? Pretend = null);

/// <summary>What the map shows: the live vehicles or the pretend ones.</summary>
public interface IMovingMap
{
    bool Pretend { get; }
    Latest<MapPicture> Newest { get; }
    /// <summary>Asked for again and again: a feed also goes bad when nothing happens.</summary>
    MapSources Sources(DateTimeOffset now);
    VehicleDetails? Find(string key, DateTimeOffset now);
}

/// <summary>A value that is replaced as a whole. Who waits for the next one gets the newest, never those between. Safe for use from several threads.</summary>
public sealed class Latest<T>(T first)
{
    sealed record Held(T Value, TaskCompletionSource Replaced);
    Held held = Hold(first);

    static Held Hold(T value) => new(value, new(TaskCreationOptions.RunContinuationsAsynchronously));
    public (T Value, Task Replaced) Get()
    {
        var now = Volatile.Read(ref held);
        return (now.Value, now.Replaced.Task);
    }
    public void Set(T value) => Interlocked.Exchange(ref held, Hold(value)).Replaced.SetResult();
}
