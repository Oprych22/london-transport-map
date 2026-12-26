using System.Globalization;
using Transport.App.Map;
using Transport.App.Network;
using Transport.App.Polling;
using Transport.Core;
using Transport.Core.Board;
using Transport.Core.Feeds;
using Transport.Core.Tracking;
using Transport.Core.Network;
using static Transport.App.Api.StopText;

namespace Transport.App.Api;

/// <summary>Stops on the map, search by name, and what leaves from them. What is asked for shows roughly where someone is, so none of it is logged.</summary>
public static class StopEndpoints
{
    const int MostStops = 200, MostFound = 20, FewestLetters = 2, MostGroups = 12, MostDepartures = 40;
    /// <summary>In degrees, with room for how a number is written.</summary>
    const double LargestBox = 0.1 + 1e-9;

    public static void MapStops(this WebApplication app, NetworkStore network)
    {
        var modes = StopText.ModesOfLines(network);
        List<string> Lines(IEnumerable<Stop> at) => StopText.InOrder(network.LinesAt(at), modes);

        // west,south,east,north, as on the socket.
        app.MapGet("/api/stops", (string? bbox) =>
        {
            if (Box(bbox) is not var (west, south, east, north)) return Results.BadRequest();
            var middle = new LatLon((south + north) / 2, (west + east) / 2);
            var inside = network.StopsIn(south, west, north, east).OrderBy(s => Geo.Metres(middle, new(s.Lat, s.Lon))).ThenBy(s => s.Id, StringComparer.Ordinal).ToList();
            return Results.Json(new { Stops = inside.Take(MostStops).Select(s => Shown(s, Lines([s]))), More = inside.Count > MostStops }, MapServer.Json);
        });

        app.MapGet("/api/search", (string? q) => q is null || q.Count(char.IsLetterOrDigit) < FewestLetters ? Results.BadRequest()
            : Results.Json(network.Search(q, MostFound).Select(Found), MapServer.Json));

        // Many places share a name ("Station Road" seven times): the lines and the letter tell them apart.
        object Found(Stop s)
        {
            var group = network.StopsInGroup(s.GroupId);
            return new { Group = s.GroupId, Name = NameIn(group, s), Letter = group.Count == 1 ? Letter(s) : null, Mode = s.Mode.ToString(), s.Lat, s.Lon, Lines = Lines(group) };
        }
    }

    public static void MapBoards(this WebApplication app, NetworkStore network, LivePicture picture, SourceHealth health, TimeProvider clock)
    {
        app.MapGet("/api/boards", (string? groups, HttpResponse response) =>
        {
            response.Headers.CacheControl = "no-store";
            var ids = (groups ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
            if (ids.Count is 0 or > MostGroups) return Results.BadRequest();
            var stops = ids.Select(network.StopsInGroup).ToList();
            if (stops.Any(s => s.Count == 0)) return Results.NotFound();

            var now = clock.GetUtcNow();
            var rows = picture.ForStops(stops.SelectMany(s => s).Select(s => s.Id).ToHashSet()).Select(ByStation).ToLookup(r => network.Find(r.StopId)?.GroupId);
            return Results.Json(new { ServerNow = now.ToUnixTimeMilliseconds(), MarginMin, Boards = ids.Zip(stops, (id, group) => Board(id, group, rows[id], now)) }, MapServer.Json);
        });

        // Feeds name platforms where the board knows only stations.
        Prediction ByStation(Prediction row) => row with
        {
            StopId = network.Find(row.StopId)?.Id ?? row.StopId,
            DestinationId = row.DestinationId is { } to ? network.Find(to)?.Id ?? to : null,
        };

        object Board(string id, IReadOnlyList<Stop> group, IEnumerable<Prediction> rows, DateTimeOffset now)
        {
            var board = DepartureFilter.For(group, network.LinesAt(group), rows, picture.Statuses, network.IsLastStop, now);
            // By line and direction, and more than any feed sends for one: a train every 100 s fills ten rows before anyone 900 m away can walk there.
            var departures = board.Rows.GroupBy(r => (r.StopId, r.LineId, r.Direction)).SelectMany(same => same.Take(MostDepartures)).OrderBy(LeavesAt);
            // A mode that no feed gives is said to be missing: silence would read as "nothing runs".
            var absent = group.Select(s => s.Mode).Distinct().Where(m => LiveMap.FeedsOf(m).Count == 0).Order().ToList();
            var notes = board.Notes.Where(n => n.Kind != NoteKind.NothingInLiveData || group.Any(s => !absent.Contains(s.Mode))).Concat(absent.Select(m => new BoardNote(NoteKind.NotFollowed, m)));
            return new
            {
                Group = id,
                Name = NameIn(group, NamedAfter(group)),
                Stops = group.Select(s => Shown(s)),
                Notes = notes.Select(n => new { Kind = n.Kind.ToString(), Mode = n.Mode?.ToString(), Line = n.LineId }),
                Departures = departures.Select(r => new
                {
                    Line = r.LineId, Destination = DestinationOf(network, r), r.Platform, Mode = r.Mode.ToString(), r.StopId,
                    LeavesAt = LeavesAt(r).ToUnixTimeMilliseconds(), AsOf = r.AsOf.ToUnixTimeMilliseconds(), MaxAgeSec = MaxAgeSec(health, r.Mode), r.IsLive,
                    Vehicle = VehicleTracker.Number(r), Call = picture.CallOf(VehicleTracker.Number(r), r),
                }),
            };
        }

    }

    static (double West, double South, double East, double North)? Box(string? text)
    {
        var sides = (text ?? "").Split(',').Select(t => double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var side) ? side : double.NaN).ToArray();
        if (sides is not [var west, var south, var east, var north]) return null;
        // Not a number is in no range.
        return east - west is >= 0 and <= LargestBox && north - south is >= 0 and <= LargestBox ? (west, south, east, north) : null;
    }
}
