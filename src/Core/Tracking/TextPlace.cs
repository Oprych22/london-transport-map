using Transport.Core.Network;

namespace Transport.Core.Tracking;

/// <summary>The stops of a route that a location text names, as places on it. Approaching X is (X-1, X); Left X is (X, X+1).</summary>
public readonly record struct Named(int From, int To, bool Approaching);

/// <summary>Where on a route the words of the Tube feed put a train.</summary>
public static class TextPlace
{
    /// <summary>A next call this near may be behind the train already: the text is newer than the times.</summary>
    static readonly TimeSpan NearlyDue = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Null when the text names no stop of the route, or names two against its order. A stop passed twice: the one nearest to nextCall.
    /// plainNameOf gives PlaceName.Plain of a stop's name, by its id.
    /// </summary>
    public static Named? Of(string? text, Route route, int nextCall, Func<string, string> plainNameOf)
    {
        if (text is null) return null;
        return LocationText.Parse(text, name => Place(name) is not null) switch
        {
            LocationText.At { Stop: { } name } when Place(name) is { } at => new(at, at, false),
            LocationText.Between between when Place(between.From) is { } from && Place(between.To) is { } to && from < to => new(from, to, false),
            LocationText.Approaching approaching when Place(approaching.Stop) is { } next && next > 0 => new(next - 1, next, true),
            LocationText.Left left when Place(left.Stop) is { } last && last < route.Stops.Count - 1 => new(last, last + 1, false),
            _ => null,
        };

        int? Place(string name)
        {
            var plain = PlaceName.Plain(name);
            int? best = null;
            for (var i = 0; i < route.Stops.Count; i++)
                if ((best is not { } b || Math.Abs(i - nextCall) < Math.Abs(b - nextCall)) && plainNameOf(route.Stops[i].StopId) == plain) best = i;
            return best;
        }
    }

    /// <summary>The train cannot be there: it would have passed its next call, which is not due yet. Mostly the route is the wrong way round.</summary>
    public static bool Beyond(Named named, int nextCall, TimeSpan untilNextCall) => named.From > nextCall && untilNextCall > NearlyDue;
}
