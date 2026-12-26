using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Transport.App.Recording;

namespace Transport.App.Tests;

public sealed class RecorderTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory("recorder-").FullName;
    readonly FakeTimeProvider clock = new(new DateTimeOffset(2026, 12, 29, 9, 0, 0, TimeSpan.Zero));
    static readonly FeedSource Tube = new("tube", new Uri("https://feed.test/tube?app_key=SECRET"), TimeSpan.FromSeconds(30));

    public void Dispose() => Directory.Delete(folder, true);

    Recorder With(Func<HttpResponseMessage> answer, long maxBytes = 1_000_000) =>
        new(new HttpClient(new StubHandler(answer)), clock, folder, maxBytes);

    List<JsonElement> Index() =>
        File.ReadAllLines(Path.Combine(folder, "index.jsonl")).Select(l => JsonDocument.Parse(l).RootElement).ToList();

    [Fact]
    public async Task Saves_body_that_unzips_to_what_was_sent()
    {
        await With(() => Ok("[1,2,3]")).RecordOnceAsync(Tube, default);

        var file = Path.Combine(folder, "tube", "20261229T090000Z.gz");
        using var reader = new StreamReader(new GZipStream(File.OpenRead(file), CompressionMode.Decompress));
        Assert.Equal("[1,2,3]", reader.ReadToEnd());
        var line = Assert.Single(Index());
        Assert.Equal(200, line.GetProperty("status").GetInt32());
        Assert.Equal(7, line.GetProperty("bytes").GetInt64());
        Assert.Equal("tube/20261229T090000Z.gz", line.GetProperty("file").GetString());
    }

    [Fact]
    public async Task Sizes_are_those_sent_over_the_network_and_those_unpacked()
    {
        var body = new string('a', 10_000);
        await With(() => Gzipped(body)).RecordOnceAsync(Tube, default);

        var line = Assert.Single(Index());
        Assert.Equal(10_000, line.GetProperty("bytes").GetInt64());
        Assert.InRange(line.GetProperty("compressedBytes").GetInt64(), 1, 500);
    }

    [Fact]
    public async Task Failed_fetch_writes_an_index_line_and_no_file()
    {
        await With(() => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)).RecordOnceAsync(Tube, default);
        await With(() => throw new TaskCanceledException("timed out")).RecordOnceAsync(Tube, default);

        var lines = Index();
        Assert.Equal([503, 0], lines.Select(l => l.GetProperty("status").GetInt32()));
        Assert.All(lines, l => Assert.Equal(JsonValueKind.Null, l.GetProperty("file").ValueKind));
        Assert.Empty(Directory.GetFiles(folder, "*.gz", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_download_that_stalls_is_given_up()
    {
        var recorder = new Recorder(new HttpClient(new StubHandler(() => new(HttpStatusCode.OK) { Content = new StreamContent(new StalledStream()) })),
            clock, folder, 1_000_000, TimeSpan.FromMilliseconds(100));

        await recorder.RecordOnceAsync(Tube, default).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(0, Assert.Single(Index()).GetProperty("status").GetInt32());
        Assert.Empty(Directory.GetFiles(Path.Combine(folder, "tube")));
    }

    [Fact]
    public async Task Never_writes_the_key()
    {
        await With(() => Ok("[]")).RecordOnceAsync(Tube, default);
        await With(() => throw new HttpRequestException("no answer from https://feed.test/tube?app_key=SECRET")).RecordOnceAsync(Tube, default);

        foreach (var file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
        {
            Assert.DoesNotContain("SECRET", file);
            Assert.DoesNotContain("SECRET", Encoding.Latin1.GetString(File.ReadAllBytes(file)));
        }
    }

    [Fact]
    public async Task Deletes_oldest_recordings_over_the_cap()
    {
        var random = new Random(1);
        for (var i = 0; i < 5; i++)
        {
            var body = Convert.ToBase64String(Enumerable.Range(0, 900).Select(_ => (byte)random.Next(256)).ToArray());
            await With(() => Ok(body), maxBytes: 2_500).RecordOnceAsync(Tube, default);
            clock.Advance(TimeSpan.FromSeconds(30));
        }

        var kept = Directory.GetFiles(Path.Combine(folder, "tube")).Select(Path.GetFileName).Order().ToArray();
        Assert.Equal(["20261229T090130Z.gz", "20261229T090200Z.gz"], kept);
        Assert.Equal(5, Index().Count);
    }

    static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    static HttpResponseMessage Gzipped(string body)
    {
        var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Optimal, leaveOpen: true)) gzip.Write(Encoding.UTF8.GetBytes(body));
        var content = new ByteArrayContent(packed.ToArray());
        content.Headers.ContentEncoding.Add("gzip");
        return new(HttpStatusCode.OK) { Content = content };
    }

    sealed class StalledStream : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken stop = default)
        {
            await Task.Delay(Timeout.Infinite, stop);
            return 0;
        }
    }

    sealed class StubHandler(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop) => Task.FromResult(answer());
    }
}
