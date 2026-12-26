using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Transport.App.Network;
using Transport.App.Polling;
using Transport.App.Recording;
using Transport.Core;
using Transport.Core.Feeds;
using Transport.Core.Network;
using static Transport.App.Tests.Polling.Stub;

namespace Transport.App.Tests.Polling;

public sealed class FeedPollerTests
{
    readonly FakeTimeProvider clock = new(Noon);
    readonly SourceHealth health = new();

    FeedPoller Poller(PolledFeed feed, Func<Uri, HttpResponseMessage> answer) => new(feed, new HttpClient(new Stub(answer)), health, clock, NullLogger.Instance);
    static PolledFeed Feed(string name = "tube", Func<Stream, Answer>? take = null) =>
        new(name, new Uri($"https://feeds.test/{name}?app_key=SECRET"), TimeSpan.FromSeconds(30), take ?? (_ => new(100, 0, Noon)));

    [Fact]
    public async Task One_dead_source_leaves_the_others_updating()
    {
        var picture = new LivePicture(MadeNetwork());
        var feeds = LiveFeeds.All("key", "countdown", MadeNetwork(), picture, clock).ToDictionary(f => f.Name);
        HttpResponseMessage Answers(Uri url) => url.Host.StartsWith("countdown") ? throw new HttpRequestException("no route to host")
            : url.AbsolutePath.EndsWith("/Status") ? Ok(Status(10)) : Ok(Tube(Noon, ("w", 60), ("x", 180)));
        foreach (var name in (string[])["countdown", "status", "tube"]) await Poller(feeds[name], Answers).PollOnceAsync(default);
        picture.Step(Noon);
        Assert.Equal(["victoria/101"], picture.Paths.Keys);
        Assert.Equal([("countdown", "down"), ("status", "ok"), ("tube", "ok")], health.All(Noon).Select(s => (s.Name, s.State)));
    }

    [Theory]
    [InlineData(6, 10)] // just made
    [InlineData(9, 7)] // asked late: sooner next time
    [InlineData(15, 5)] // never more often than the service allows
    [InlineData(-300, 15)] // its clock is wrong
    public async Task Positions_are_asked_for_when_the_next_ones_are_made(int ageSec, int waitSec)
    {
        var feed = LiveFeeds.All("key", "countdown", MadeNetwork(), new LivePicture(MadeNetwork()), clock, "BODSKEY").Single(f => f.Name == "bods");
        var body = $"<Siri><ResponseTimestamp>{Noon.AddSeconds(-ageSec):O}</ResponseTimestamp><VehicleActivity><RecordedAtTime>{Noon:O}</RecordedAtTime><DirectionRef>1</DirectionRef><PublishedLineName>9</PublishedLineName><Longitude>0.02</Longitude><Latitude>51.5</Latitude><VehicleRef>BUS7</VehicleRef></VehicleActivity></Siri>";
        Assert.Equal(TimeSpan.FromSeconds(waitSec), await Poller(feed, _ => Ok(body)).PollOnceAsync(default));
    }

    [Fact]
    public async Task A_failed_fetch_keeps_old_rows_with_their_old_AsOf()
    {
        var picture = new LivePicture(MadeNetwork());
        var works = true;
        var poller = Poller(LiveFeeds.All("key", "countdown", MadeNetwork(), picture, clock).Single(f => f.Name == "countdown"),
            _ => works ? Ok(Countdown(Noon, ("b", 60), ("nowhere", 90))) : new(HttpStatusCode.BadGateway));
        Assert.Equal(TimeSpan.FromSeconds(15), await poller.PollOnceAsync(default));
        works = false;
        clock.Advance(TimeSpan.FromSeconds(30));
        await poller.PollOnceAsync(default);
        Assert.Equal(Noon, Assert.Single(picture.ForStops(new HashSet<string> { "b" })).AsOf);
        Assert.Equal(new SourceState("countdown", "degraded", Noon, 2, 1, "HTTP 502", 0, Noon), Assert.Single(health.All(clock.GetUtcNow())));
    }

    async Task<SourceState> After(string name, LivePicture picture, params string[] bodies)
    {
        var next = new Queue<string>(bodies);
        var poller = Poller(LiveFeeds.All("key", "countdown", MadeNetwork(), picture, clock).Single(f => f.Name == name), _ => Ok(next.Dequeue()));
        while (next.Count > 0) await poller.PollOnceAsync(default);
        return Assert.Single(health.All(clock.GetUtcNow()));
    }

    [Theory]
    [InlineData("0001-01-01T00:00:00Z")]
    [InlineData("9999-12-31T23:59:59Z")]
    public async Task Rows_with_an_impossible_time_are_skipped_and_counted(string time)
    {
        var picture = new LivePicture(MadeNetwork());
        var good = Tube(Noon, ("w", 60), ("x", 180));
        var state = await After("tube", picture, good[..^1] + "," + Tube(Noon, ("y", 300))[1..].Replace("2027-01-05T12:05:00", time[..19]));
        Assert.Equal((2, 1), (state.Rows, state.Skipped));
        Assert.Equal(["w", "x"], picture.ForStops(new HashSet<string> { "w", "x", "y" }).Select(r => r.StopId));
    }

    [Theory]
    [InlineData(10, "degraded")]
    [InlineData(20, "ok")]
    public async Task An_empty_Tube_is_only_normal_when_its_lines_are_closed(int severity, string state)
    {
        var picture = new LivePicture(MadeNetwork());
        picture.SetStatuses(LineStatusParser.Parse(Body(Status(severity))), Noon);
        Assert.Equal(state, (await After("tube", picture, "[]")).State);
    }

    [Fact]
    public async Task A_status_answer_that_lacks_a_line_it_had_is_degraded() =>
        Assert.Equal("degraded", (await After("status", new LivePicture(MadeNetwork()), Status(10), Status(10, "central"))).State);

    [Fact]
    public async Task A_packed_answer_is_unpacked()
    {
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Fastest)) gzip.Write("hello"u8);
        var text = "";
        await Poller(Feed(take: body => { text = new StreamReader(body).ReadToEnd(); return new(1, 0, null); }),
            _ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(packed.ToArray()) { Headers = { ContentEncoding = { "gzip" } } } }).PollOnceAsync(default);
        Assert.Equal("hello", text);
    }

    [Fact]
    public async Task Each_change_is_logged_once_and_never_with_the_key()
    {
        var log = new Kept();
        var answers = new Queue<Func<Uri, HttpResponseMessage>>([
            url => throw new HttpRequestException(url.ToString()), url => throw new HttpRequestException(url.ToString()), _ => new(HttpStatusCode.Unauthorized),
            _ => Ok(""), _ => Ok("few"), _ => Ok("few"), _ => Ok("fault")]);
        var poller = new FeedPoller(Feed(take: body => new StreamReader(body).ReadToEnd() switch
        {
            "few" => new(100, 0, null, Skipped: 100), "fault" => throw new KeyNotFoundException(), _ => new(100, 0, null),
        }), new HttpClient(new Stub(url => answers.Dequeue()(url))), health, clock, log);
        while (answers.Count > 0) await poller.PollOnceAsync(default);
        Assert.Equal(["tube: no answer", "tube: HTTP 401", "tube: ok", "tube: many unreadable rows", "tube: unreadable answer"], log.Lines.Where(l => !l.Contains("KeyNotFound")));
        Assert.All(log.Lines, l => Assert.False(l.Contains("SECRET") || l.Contains("app_key")));
    }

    sealed class Kept : ILogger
    {
        public readonly List<string> Lines = [];
        public IDisposable? BeginScope<T>(T state) where T : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<T>(LogLevel level, EventId id, T state, Exception? e, Func<T, Exception?, string> text) => Lines.Add(text(state, e) + e);
    }

    [Fact]
    public async Task A_clock_that_is_set_back_does_not_hold_up_the_polling()
    {
        var back = new SetBack();
        var poller = new FeedPoller(Feed(take: _ => { back.Hours = -1; return new(1, 0, null); }), new HttpClient(new Stub(_ => Ok(""))), health, back, NullLogger.Instance);
        Assert.InRange((await poller.PollOnceAsync(default)).TotalSeconds, 25, 30);

        var pacer = new HttpClient(new Pacer(back, health, new Stub(_ => Ok(""))));
        back.Hours = 0;
        await pacer.GetAsync("https://feeds.test/1");
        back.Hours = -1;
        await pacer.GetAsync("https://feeds.test/2").WaitAsync(TimeSpan.FromSeconds(10));
    }

    sealed class SetBack : TimeProvider
    {
        public int Hours;
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow().AddHours(Hours);
    }

    [Theory]
    [InlineData("tube", "{}")]
    [InlineData("tube", "<html>")]
    [InlineData("tube", """[{"modeName":"tube"}]""")]
    [InlineData("status", "[]")]
    [InlineData("countdown", "<html>")]
    [InlineData("countdown", "")]
    public async Task An_answer_that_makes_no_sense_is_a_failure(string name, string body)
    {
        var picture = new LivePicture(MadeNetwork());
        await Poller(LiveFeeds.All("key", "countdown", MadeNetwork(), picture, clock).Single(f => f.Name == name), _ => Ok(body)).PollOnceAsync(default);
        Assert.Equal(("down", "unreadable answer"), (Assert.Single(health.All(Noon)).State, health.All(Noon)[0].Why));
    }

    [Fact]
    public async Task Backs_off_after_failures_and_starts_again_after_a_good_answer()
    {
        var works = false;
        var poller = Poller(Feed(), _ => works ? Ok("") : new(HttpStatusCode.ServiceUnavailable));
        var waits = new List<double>();
        for (var i = 0; i < 5; i++) waits.Add((await poller.PollOnceAsync(default)).TotalSeconds);
        Assert.Equal([30, 60, 120, 300, 300], waits);
        works = true;
        Assert.Equal(30, (await poller.PollOnceAsync(default)).TotalSeconds);
        works = false;
        Assert.Equal(30, (await poller.PollOnceAsync(default)).TotalSeconds);
    }

    [Theory]
    [InlineData(45, 45)]
    [InlineData(0, 30)] // never one URL more often than every 30 s
    [InlineData(999_999, 3600)]
    public async Task A_429_obeys_Retry_After(int asked, int waits)
    {
        HttpResponseMessage Refused(RetryConditionHeaderValue after) { var r = new HttpResponseMessage(HttpStatusCode.TooManyRequests); r.Headers.RetryAfter = after; return r; }
        Assert.Equal(waits, (await Poller(Feed(), _ => Refused(new(TimeSpan.FromSeconds(asked)))).PollOnceAsync(default)).TotalSeconds);
        Assert.Equal(waits, (await Poller(Feed(), _ => Refused(new(Noon.AddSeconds(asked)))).PollOnceAsync(default)).TotalSeconds);
    }

    [Fact]
    public async Task A_body_that_stalls_is_given_up()
    {
        var poller = Poller(Feed(), _ => new(HttpStatusCode.OK) { Content = new StreamContent(new Stalled()) });
        var polling = poller.PollOnceAsync(default);
        clock.Advance(TimeSpan.FromSeconds(31));
        Assert.Equal(30, (await polling.WaitAsync(TimeSpan.FromSeconds(10))).TotalSeconds);
        Assert.Equal("no answer", Assert.Single(health.All(Noon)).Why);
    }

    sealed class Stalled : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken stop) { await Task.Delay(Timeout.Infinite, stop); return 0; }
        public override async Task CopyToAsync(Stream to, int size, CancellationToken stop) => await Task.Delay(Timeout.Infinite, stop);
    }

    [Fact]
    public async Task A_fault_in_our_own_code_does_not_end_the_polling()
    {
        var poller = Poller(Feed(take: _ => throw new KeyNotFoundException()), _ => Ok(""));
        Assert.Equal(30, (await poller.PollOnceAsync(default)).TotalSeconds);
        Assert.Equal("unreadable answer", Assert.Single(health.All(Noon)).Why);
    }

    [Fact]
    public async Task ArrivalDepartures_requests_are_spread_over_the_minute()
    {
        var asked = new List<(DateTimeOffset At, string Url)>();
        var http = new HttpClient(new Pacer(clock, health, new Stub(url => { lock (asked) asked.Add((clock.GetUtcNow(), url.AbsolutePath)); return Ok(""); })));
        var pollers = FeedSources.Stations("key", new([], [], [new("mildmay/outbound/0", "mildmay", Mode.Overground, "outbound", [new(51.5, 0), new(51.5, 1)], Enumerable.Range(0, 152).Select(i => new RouteStop($"{i}", i, i * 100)).ToList(), ShapeSource.Osm)]))
            .Select(s => new PolledFeed(s.Source.Name, s.Source.Url, s.Source.Every, _ => new(1, 0, null), s.Source.StartAfter)).Select(f => new FeedPoller(f, http, health, clock, NullLogger.Instance)).ToList();
        foreach (var poller in pollers) await poller.StartAsync(default);
        for (var i = 0; i < 1200; i++) { clock.Advance(TimeSpan.FromMilliseconds(100)); await Settle(); }
        foreach (var poller in pollers) await poller.StopAsync(default);

        Assert.All(asked.GroupBy(a => a.At.ToUnixTimeSeconds()), second => Assert.InRange(second.Count(), 0, 5));
        var firstMinute = asked.Where(a => a.At < Noon.AddSeconds(61)).ToList();
        Assert.Equal(152, firstMinute.Select(a => a.Url).Distinct().Count());
        Assert.InRange(firstMinute.Count(a => a.At < Noon.AddSeconds(30)), 60, 92);
    }

    [Fact]
    public async Task Requests_that_all_come_at_once_still_go_out_five_a_second()
    {
        var asked = new List<DateTimeOffset>();
        var http = new HttpClient(new Pacer(clock, health, new Stub(_ => { lock (asked) asked.Add(clock.GetUtcNow()); return Ok(""); })));
        var all = Task.WhenAll(Enumerable.Range(0, 20).Select(i => http.GetAsync($"https://feeds.test/{i}")));
        for (var i = 0; i < 100 && !all.IsCompleted; i++) { await Settle(); clock.Advance(TimeSpan.FromMilliseconds(100)); }
        await all.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(20, asked.Count);
        Assert.All(asked, a => Assert.InRange(asked.Count(b => b >= a && b < a.AddSeconds(1)), 1, 5));
        Assert.Equal(20, health.RequestsLastMinute(clock.GetUtcNow()));
    }

    /// <summary>Lets the work that the last tick set off run to its end.</summary>
    static async Task Settle() { for (var i = 0; i < 3; i++) await Task.Yield(); await Task.Delay(1); }

    [Fact]
    public void The_bus_source_is_switched_by_one_setting_and_each_mode_has_one_source()
    {
        string Names(string bus) => string.Join(",", LiveFeeds.All("key", bus, MadeNetwork(), new LivePicture(MadeNetwork()), clock).Select(f => f.Name).Order());
        Assert.Equal("countdown,dlr,status,tube", Names("countdown"));
        Assert.Equal("dlr,river-bus,status,tram,tube,unified-bus", Names("unified"));
        Assert.Throws<ArgumentException>(() => Names("other"));
        Assert.All(LiveFeeds.All("key", "unified", MadeNetwork(), new LivePicture(MadeNetwork()), clock), f => Assert.InRange(f.Every.TotalSeconds, 30, 60));
    }

    [Fact]
    public async Task Each_line_is_asked_for_at_each_of_its_stations_and_health_shows_one_source_for_each_kind()
    {
        static Route Line(string line, Mode mode, params string[] stops) => new($"{line}/outbound/0", line, mode, "outbound", [new(51.5, 0), new(51.5, 0.02)], stops.Select((s, i) => new RouteStop(s, i, i * 700)).ToList(), ShapeSource.Osm);
        var network = new NetworkStore([], [], [Line("mildmay", Mode.Overground, "p", "q"), Line("windrush", Mode.Overground, "q", "r"), Line("elizabeth", Mode.Elizabeth, "q", "s")]);
        var picture = new LivePicture(network);
        var feeds = LiveFeeds.All("key", "countdown", network, picture, clock).Where(f => f.Part is not null).ToList();
        Assert.Equal(["/StopPoint/p/ArrivalDepartures mildmay", "/StopPoint/q/ArrivalDepartures elizabeth", "/StopPoint/q/ArrivalDepartures mildmay", "/StopPoint/q/ArrivalDepartures windrush", "/StopPoint/r/ArrivalDepartures windrush", "/StopPoint/s/ArrivalDepartures elizabeth"],
            feeds.Select(f => $"{f.Url.AbsolutePath} {System.Web.HttpUtility.ParseQueryString(f.Url.Query)["lineIds"]}").Order(StringComparer.Ordinal));
        Assert.Equal(6, feeds.Select(f => f.StartAfter).Distinct().Count());
        Assert.All(feeds, f => Assert.Equal(60, f.Every.TotalSeconds));

        var http = new HttpClient(new Stub(url => Ok($$"""[{"naptanId":"{{url.AbsolutePath.Split('/')[2]}}","destinationNaptanId":"q","estimatedTimeOfArrival":"2027-01-05T12:05:00Z","estimatedTimeOfDeparture":"2027-01-05T12:06:00Z","departureStatus":"OnTime"}]""")));
        foreach (var feed in feeds) await new FeedPoller(feed, http, health, clock, NullLogger.Instance).PollOnceAsync(default);
        Assert.Equal([("elizabeth-line", "ok", 2), ("overground", "ok", 4)], health.All(Noon).Select(s => (s.Name, s.State, s.Rows)).Order());
        Assert.Equal(["elizabeth", "mildmay", "windrush"], picture.ForStops(new HashSet<string> { "q" }).Select(r => r.LineId).Order()); // no answer replaces another's
    }

    [Fact]
    public void Positions_are_asked_for_only_with_a_key_and_reach_the_picture()
    {
        var live = new LivePicture(MadeNetwork());
        Assert.DoesNotContain(LiveFeeds.All("key", "countdown", MadeNetwork(), live, clock), f => f.Name == "bods");
        var feed = LiveFeeds.All("key", "countdown", MadeNetwork(), live, clock, "BODSKEY").Single(f => f.Name == "bods");
        string Bus(DateTimeOffset at) => $"<VehicleActivity><RecordedAtTime>{at:O}</RecordedAtTime><DirectionRef>1</DirectionRef><PublishedLineName>9</PublishedLineName><Longitude>0.02</Longitude><Latitude>51.5</Latitude><VehicleRef>BUS7</VehicleRef></VehicleActivity>";
        var now = clock.GetUtcNow();
        var answer = feed.Take(Body($"<Siri>{Bus(now.AddSeconds(-30))}{Bus(now.AddDays(-1))}</Siri>"));
        Assert.Equal((2, now.AddSeconds(-30), 0), (answer.Rows, answer.Newest, answer.UnknownStops));
        live.Step(now);
        Assert.Equal(["BUS7"], live.Paths.Keys);
        Assert.Throws<FormatException>(() => feed.Take(Body("<Siri></Siri>")));
        live.Step(now.AddSeconds(5));
        Assert.Equal(["BUS7"], live.Paths.Keys); // an answer without buses changes nothing
    }
}
