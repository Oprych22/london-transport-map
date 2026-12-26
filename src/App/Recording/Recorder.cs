using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json;

namespace Transport.App.Recording;

public record FeedSource(string Name, Uri Url, TimeSpan Every, TimeSpan StartAfter = default);

/// <summary>Saves each response of a feed as a gzip file, with one line per fetch in index.jsonl. Never writes a URL: it may hold a key.</summary>
public sealed class Recorder(HttpClient http, TimeProvider clock, string folder, long maxBytes, TimeSpan? giveUpAfter = null)
{
    readonly SemaphoreSlim gate = new(1, 1);
    Queue<(string Path, long Bytes)>? saved;
    long savedBytes;

    public async Task RecordOnceAsync(FeedSource source, CancellationToken stop)
    {
        var at = clock.GetUtcNow();
        var started = Stopwatch.GetTimestamp();
        var name = $"{source.Name}/{at.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)}.gz";
        var path = Path.Combine(folder, name);
        var partial = path + ".partial";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var status = 0;
        long? bytes = null;
        // HttpClient's own timeout ends at the headers, and a body can stall for ever.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(giveUpAfter ?? TimeSpan.FromSeconds(60));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, source.Url);
            request.Headers.AcceptEncoding.ParseAdd("gzip");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (response.IsSuccessStatusCode) bytes = await SaveAsync(response.Content, partial, limit.Token);
            status = (int)response.StatusCode;
        }
        catch (Exception e) when (!stop.IsCancellationRequested && e is HttpRequestException or OperationCanceledException or IOException or InvalidDataException)
        {
            bytes = null; // no answer, or one that broke off: status stays 0
        }
        finally
        {
            if (bytes is null) File.Delete(partial);
        }

        var ms = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        await gate.WaitAsync(stop);
        try
        {
            saved ??= Existing();
            long? compressed = null;
            if (bytes is not null)
            {
                File.Move(partial, path, overwrite: true);
                compressed = new FileInfo(path).Length;
                saved.Enqueue((path, compressed.Value));
                savedBytes += compressed.Value;
            }
            var line = JsonSerializer.Serialize(new { at, source = source.Name, status, compressedBytes = compressed, bytes, ms, file = bytes is null ? null : name });
            await File.AppendAllTextAsync(Path.Combine(folder, "index.jsonl"), line + "\n", stop);
            while (savedBytes > maxBytes && saved.Count > 1)
            {
                var oldest = saved.Dequeue();
                File.Delete(oldest.Path);
                savedBytes -= oldest.Bytes;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Writes the body as gzip and returns its unpacked size. A body that came as gzip is kept byte for byte.</summary>
    static async Task<long> SaveAsync(HttpContent content, string path, CancellationToken stop)
    {
        await using var body = await content.ReadAsStreamAsync(stop);
        if (content.Headers.ContentEncoding.Contains("gzip"))
        {
            await using (var file = File.Create(path)) await body.CopyToAsync(file, stop);
            await using var unpacked = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
            return await CopyCountingAsync(unpacked, Stream.Null, stop);
        }
        await using var packed = new GZipStream(File.Create(path), CompressionLevel.Fastest);
        return await CopyCountingAsync(body, packed, stop);
    }

    static async Task<long> CopyCountingAsync(Stream from, Stream to, CancellationToken stop)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await from.ReadAsync(buffer, stop)) > 0)
        {
            await to.WriteAsync(buffer.AsMemory(0, read), stop);
            total += read;
        }
        return total;
    }

    Queue<(string, long)> Existing()
    {
        var files = new DirectoryInfo(folder).GetFiles("*.gz", SearchOption.AllDirectories).OrderBy(f => f.Name, StringComparer.Ordinal).ToList();
        savedBytes = files.Sum(f => f.Length);
        return new(files.Select(f => (f.FullName, f.Length)));
    }
}
