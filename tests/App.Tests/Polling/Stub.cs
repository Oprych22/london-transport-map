using System.Net;
using System.Text;
using System.Text.Json;
using Transport.App.Network;
using Transport.Core;
using Transport.Core.Network;

namespace Transport.App.Tests.Polling;

/// <summary>Answers instead of the feeds.</summary>
sealed class Stub(Func<Uri, HttpResponseMessage> answer) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop) => Task.FromResult(answer(request.RequestUri!));

    public static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    public static readonly DateTimeOffset Noon = new(2027, 1, 5, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Bus 9 from a to e, the Victoria line from v to z, about 1 km between stops.</summary>
    public static NetworkStore MadeNetwork()
    {
        static Route Line(string id, Mode mode, params string[] stops)
        {
            var shape = stops.Select((_, i) => new LatLon(51.5, i * 0.0144)).ToList();
            var step = Geo.Metres(shape[0], shape[1]);
            return new(id, id.Split('/')[0], mode, "outbound", shape, stops.Select((s, i) => new RouteStop(s, i, i * step)).ToList(), ShapeSource.Osm);
        }
        var stops = "abcdevwxyz".Select(c => new Stop(c.ToString(), c.ToString(), null, c < 'f' ? Mode.Bus : Mode.Tube, 51.5, 0, c.ToString())).ToList();
        return new(stops, new() { ["w-platform"] = "w" }, [Line("9/outbound/0", Mode.Bus, "a", "b", "c", "d", "e"), Line("victoria/outbound/0", Mode.Tube, "v", "w", "x", "y", "z")]);
    }

    public static string Countdown(DateTimeOffset at, params (string Stop, double InSec)[] calls)
    {
        long Ms(double s) => at.AddSeconds(s).ToUnixTimeMilliseconds();
        return $"[4,\"1.0\",{Ms(0)}]\n" + string.Concat(calls.Select(c => $"[1,\"0\",\"{c.Stop}\",\"9\",\"9\",1,\"End\",1,1,\"BUS1\",{Ms(c.InSec)},{Ms(c.InSec + 30)}]\n"));
    }

    public static string Tube(DateTimeOffset at, params (string Stop, double InSec)[] calls) => JsonSerializer.Serialize(calls.Select(c => new
    {
        naptanId = c.Stop, lineId = "victoria", lineName = "Victoria", direction = "outbound", destinationNaptanId = "z", destinationName = "Z", modeName = "tube",
        vehicleId = "101", timestamp = at, expectedArrival = at.AddSeconds(c.InSec), timeToLive = at.AddSeconds(c.InSec),
    }));

    public static string Status(int severity, string line = "victoria", string mode = "tube") =>
        $$"""[{"id":"{{line}}","modeName":"{{mode}}","lineStatuses":[{"statusSeverity":{{severity}},"statusSeverityDescription":"Said"}]}]""";

    public static Stream Body(string text) => new MemoryStream(Encoding.UTF8.GetBytes(text));
}
