namespace Transport.App.Polling;

/// <summary>Keeps the picture moving. Stepped is called after each step, with its time.</summary>
public sealed class PictureStepper(LivePicture picture, TimeProvider clock, ILogger<PictureStepper> log, Action<DateTimeOffset>? stepped = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), clock);
        do
        {
            // One bad row must not end the map for good. While steps fail, /health says "degraded" and steppedAt stands still.
            try
            {
                var now = clock.GetUtcNow();
                if (picture.StepIfDue(now)) stepped?.Invoke(now);
            }
            catch (Exception e) { log.LogError(e, "A step of the live picture failed"); }
        }
        while (await timer.WaitForNextTickAsync(stop));
    }
}
