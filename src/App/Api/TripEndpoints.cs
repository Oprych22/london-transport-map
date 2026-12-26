using Transport.App.Map;
using Transport.App.Network;
using Transport.App.Polling;
using Transport.Core;
using Transport.Core.Network;
using Transport.Core.Tracking;
using Transport.Core.Trips;
using static Transport.App.Api.StopText;

namespace Transport.App.Api;

/// <summary>Vehicles that go straight to a destination. The phone names the stops it can walk to; where someone is it keeps to itself. None of it is logged.</summary>
public static class TripEndpoints
{
    const int MostGroups = 60, MostTrips = 40, FarthestWalkMin = 10;
    /// <summary>More than anyone walks in that time in a straight line, in degrees of latitude and of longitude.</summary>
    const double ReachLat = 0.007, ReachLon = 0.011;

    public static void MapTrips(this WebApplication app, NetworkStore network, LivePicture picture, SourceHealth health, TimeProvider clock)
    {
        var modes = ModesOfLines(network);

        app.MapGet("/api/trips", (string? from, string? to, HttpResponse response) =>
        {
            response.Headers.CacheControl = "no-store";
            var groups = (from ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
            if (groups.Count is 0 or > MostGroups || string.IsNullOrWhiteSpace(to)) return Results.BadRequest();
            var there = network.StopsInGroup(to);
            if (there.Count == 0) return Results.NotFound();

            var now = clock.GetUtcNow();
            // A group that is gone since an import is passed over: it must not hide the others.
            var starts = groups.Where(g => g != to).SelectMany(network.StopsInGroup).Select(s => s.Id).ToHashSet();
            var ends = WalksTo(there);
            var statuses = picture.Statuses;
            var trips = picture.Trips(starts, ends, now).OrderBy(t => LeavesAt(t.Board)).GroupBy(t => (t.Board.StopId, t.Board.LineId, t.Board.Direction)).SelectMany(same => same.Take(MostTrips)).OrderBy(t => LeavesAt(t.Board)).ToList();
            return Results.Json(new
            {
                ServerNow = now.ToUnixTimeMilliseconds(), MarginMin,
                To = new { Group = to, Name = NameIn(there, NamedAfter(there)), Stops = there.Select(s => Shown(s)) },
                Stops = trips.SelectMany(t => new[] { t.Board.StopId, t.AlightStopId }).Distinct().Select(network.Find).OfType<Stop>().Select(s => Shown(s)),
                Lines = InOrder(picture.LinesBetween(starts, ends.Keys.ToHashSet()), modes).Select(l => new { Line = l, Mode = modes[l].ToString(), State = StateOf(l) }),
                Trips = trips.Select(t => new
                {
                    Vehicle = t.VehicleKey, Trip = t.Board.TripId, Line = t.Board.LineId, Destination = DestinationOf(network, t.Board), t.Board.Platform, Mode = t.Board.Mode.ToString(), t.Board.StopId,
                    LeavesAt = LeavesAt(t.Board).ToUnixTimeMilliseconds(), AsOf = t.AsOf.ToUnixTimeMilliseconds(), MaxAgeSec = MaxAgeSec(health, t.Board.Mode), t.Board.IsLive,
                    Call = picture.CallOf(t.VehicleKey, t.Board), AlightId = t.AlightStopId, ArrivesAt = t.ArrivesAt.ToUnixTimeMilliseconds(), t.WalkMin, t.About,
                }),
            }, MapServer.Json);

            string StateOf(string line) => LiveMap.FeedsOf(modes[line]).Count == 0 ? "NotFollowed" : modes[line] == Mode.Bus ? "Followed"
                : !statuses.TryGetValue(line, out var status) ? "StatusUnknown" : LineClosure.IsClosed(status) ? "Closed" : "Followed";
        });

        // Anywhere in the group is there. Elsewhere it is the walk to its nearest stop, from the platform.
        Dictionary<string, int> WalksTo(IReadOnlyList<Stop> there)
        {
            var walks = there.ToDictionary(s => s.Id, _ => 0);
            foreach (var stop in there)
                foreach (var near in network.StopsIn(stop.Lat - ReachLat, stop.Lon - ReachLon, stop.Lat + ReachLat, stop.Lon + ReachLon))
                {
                    var walk = Walk.Minutes(new(near.Lat, near.Lon), new(stop.Lat, stop.Lon), near.Mode);
                    if (walk <= FarthestWalkMin && (!walks.TryGetValue(near.Id, out var known) || walk < known)) walks[near.Id] = walk;
                }
            return walks;
        }
    }
}
