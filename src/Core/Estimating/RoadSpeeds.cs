using System.Collections.Concurrent;
using Transport.Core.Network;

namespace Transport.Core.Estimating;

/// <summary>
/// How fast buses really go on each 100 m of road and in each direction, stops and lights included, learned from where they were measured. All routes on a
/// road teach it. Where little is known it is about the 14 km/h of <see cref="RunTimes.Guess"/>. Safe for use from several threads.
/// </summary>
public sealed class RoadSpeeds
{
    const double PieceM = 100, UsualMps = 14 / 3.6, SlowestMps = 1;
    /// <summary>72 km/h. On 26 December 2026 the express routes reached it; what was faster, up to 490 m/s, was on town routes: a position put on the wrong part of the route.</summary>
    const double FastestMps = 20;
    /// <summary>As if a bus had gone a minute at the usual speed. Half is forgotten at MostSec, so that it is about the latest buses.</summary>
    const double AssumedSec = 60, MostSec = 1200;
    /// <summary>Between reports further apart nobody knows how it went.</summary>
    static readonly TimeSpan LongestGap = TimeSpan.FromSeconds(100);

    sealed class Piece { public double Metres, Sec; }

    readonly ConcurrentDictionary<(int, int, int), Piece> pieces = [];
    readonly ConcurrentDictionary<string, Piece[]> routes = [];
    readonly Lock gate = new();

    /// <summary>A bus went from one place of the route to the other.</summary>
    public void Learn(Route route, DateTimeOffset left, double fromM, DateTimeOffset came, double toM)
    {
        var (road, took) = (RoadOf(route), (came - left).TotalSeconds);
        if (took <= 0 || came - left > LongestGap || toM < fromM || toM - fromM > FastestMps * took) return;
        int first = At(road, fromM), last = At(road, toM);
        lock (gate)
            for (var i = first; i <= last; i++)
            {
                var metres = Math.Max(0, Math.Min(toM, (i + 1) * PieceM) - Math.Max(fromM, i * PieceM));
                var piece = road[i];
                piece.Metres += metres;
                piece.Sec += toM - fromM > 1 ? took * metres / (toM - fromM) : took / (last - first + 1);
                if (piece.Sec > MostSec) (piece.Metres, piece.Sec) = (piece.Metres / 2, piece.Sec / 2);
            }
    }

    /// <summary>Metres a second around this place of the route.</summary>
    public double Around(Route route, double metres)
    {
        var road = RoadOf(route);
        lock (gate) return Speed(road, At(road, metres));
    }

    /// <summary>Where a bus that was here will be after so long. Not past the end of the route.</summary>
    public double After(Route route, double fromM, TimeSpan time)
    {
        var (road, metres, left) = (RoadOf(route), fromM, time.TotalSeconds);
        lock (gate)
            while (left > 0 && metres < route.LengthM)
            {
                var i = At(road, metres);
                var (speed, room) = (Speed(road, i), Math.Min((i + 1) * PieceM, route.LengthM) - metres);
                if (room <= 0) return route.LengthM;
                if (room > speed * left) return metres + speed * left;
                (metres, left) = (metres + room, left - room / speed);
            }
        return Math.Min(metres, route.LengthM);
    }

    static int At(Piece[] road, double metres) => (int)Math.Clamp(metres / PieceM + 1e-9, 0, road.Length - 1);

    /// <summary>With the pieces before and after it, as one alone has seen few buses.</summary>
    static double Speed(Piece[] road, int at)
    {
        var (metres, sec) = (AssumedSec * UsualMps, AssumedSec);
        for (var i = Math.Max(0, at - 1); i <= Math.Min(road.Length - 1, at + 1); i++) (metres, sec) = (metres + road[i].Metres, sec + road[i].Sec);
        return Math.Max(SlowestMps, metres / sec);
    }

    Piece[] RoadOf(Route route) => routes.GetOrAdd(route.Id, _ =>
    [
        .. Enumerable.Range(0, Math.Max(1, (int)Math.Ceiling(route.LengthM / PieceM))).Select(i =>
        {
            var (from, middle, to) = (route.At(i * PieceM), route.At((i + 0.5) * PieceM), route.At((i + 1) * PieceM));
            // The same square of about 100 m and the same way out of four is the same road.
            var way = (int)Math.Round(Math.Atan2((to.Lon - from.Lon) * 0.62, to.Lat - from.Lat) / (Math.PI / 2) + 4) % 4;
            return pieces.GetOrAdd(((int)Math.Floor(middle.Lat / 0.0009), (int)Math.Floor(middle.Lon / 0.00144), way), _ => new());
        }),
    ]);
}
