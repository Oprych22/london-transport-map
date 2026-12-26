using Transport.App.Network;

namespace Transport.App.Recording;

public static class RecordCommand
{
    /// <summary>Over what a full weekday should need (about 30 GB, reckoned from 22 GB on Boxing Day): at the limit the oldest files go, which would be the morning peak.</summary>
    const long MostBytes = 45L * 1024 * 1024 * 1024;

    public static async Task<int> RunAsync(TimeSpan length, string folder)
    {
        string? Key(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;
        var sources = FeedSources.All(Key("TFL_APP_KEY"), Key("BODS_API_KEY")).ToList();
        // Without a key TfL answers about 50 requests a minute. And whatever is wrong with the network file, the other feeds are recorded.
        try { if (Key("TFL_APP_KEY") is { } key) sources.AddRange(FeedSources.Stations(key, NetworkStore.Load("data/network.db")).Select(s => s.Source)); }
        catch (Exception e) { Console.Error.WriteLine($"The Overground and Elizabeth line are recorded at three stations only: {e.GetType().Name}"); }
        Directory.CreateDirectory(folder);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var recorder = new Recorder(http, TimeProvider.System, folder, MostBytes);

        using var stop = new CancellationTokenSource(length);
        using var term = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, s => { s.Cancel = true; stop.Cancel(); });
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.WriteLine($"Recording {sources.Count} sources into {folder} for {length}");
        await Task.WhenAll(sources.Select(s => KeepRecordingAsync(recorder, s, stop.Token)));
        return 0;
    }

    static async Task KeepRecordingAsync(Recorder recorder, FeedSource source, CancellationToken stop)
    {
        try
        {
            await Task.Delay(source.StartAfter, stop);
            using var timer = new PeriodicTimer(source.Every);
            do
            {
                try { await recorder.RecordOnceAsync(source, stop); }
                // Such as a full disk. The other sources go on, and this one tries again at its next turn.
                catch (Exception e) when (e is not OperationCanceledException) { Console.Error.WriteLine($"{source.Name}: {e.GetType().Name}"); }
            }
            while (await timer.WaitForNextTickAsync(stop));
        }
        catch (OperationCanceledException) { }
    }
}
