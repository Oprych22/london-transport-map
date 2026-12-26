using System.Net;
using System.Text.Json;

namespace Transport.App.Network;

/// <summary>
/// Keeps each answer from TfL as a file, named by its path without the key. With reuse, a kept answer is used instead of asking again:
/// for finishing an import that broke off, or trying a change to the import.
/// </summary>
public sealed class KeptResponses(string folder, bool reuse, HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
    {
        var file = Path.Combine(folder, Uri.EscapeDataString(request.RequestUri!.AbsolutePath.Trim('/')));
        if (reuse && File.Exists(file))
        {
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(await File.ReadAllBytesAsync(file, stop)) };
        }
        var none = file + ".404";
        if (reuse && File.Exists(none)) return new(HttpStatusCode.NotFound);
        var response = await base.SendAsync(request, stop);
        Directory.CreateDirectory(folder);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            File.Delete(file);
            await File.WriteAllBytesAsync(none, [], stop);
        }
        else if (response.StatusCode == HttpStatusCode.OK && await response.Content.ReadAsByteArrayAsync(stop) is var bytes && IsJson(bytes))
        {
            File.Delete(none);
            await File.WriteAllBytesAsync(file + ".new", bytes, stop);
            File.Move(file + ".new", file, overwrite: true);
        }
        return response;
    }

    /// <summary>A broken answer must not come back on every later run.</summary>
    static bool IsJson(byte[] bytes)
    {
        try
        {
            using var json = JsonDocument.Parse(bytes);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
