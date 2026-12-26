namespace Transport.Core.Estimating;

public readonly record struct PathPoint(int AfterSec, double DistanceM);

/// <summary>
/// Where a vehicle is drawn for the next 60 s, starting at From. Within a trip it never goes back. Jumped: it was too far out to be moved
/// smoothly, so it fades out and in. Dimmed: its data is old.
/// </summary>
public record Path(string Key, int Trip, DateTimeOffset From, IReadOnlyList<PathPoint> Points, bool Jumped, bool Dimmed)
{
    /// <summary>After its end it stays where it ended.</summary>
    public double At(DateTimeOffset time)
    {
        var step = Math.Clamp((time - From).TotalSeconds / Motion.StepSec, 0, Points.Count - 1);
        var (from, to) = (Points[(int)step].DistanceM, Points[(int)Math.Ceiling(step)].DistanceM);
        return from + (to - from) * (step % 1);
    }
}

public static class Motion
{
    public const int StepSec = 5, Steps = 12;
    const double JumpM = 500, FastestCatchUp = 1.5, WhenAhead = 0.5;
    /// <summary>
    /// A Tube answer often says a train is still at the stop it was let run on from. Up to this far ahead it waits there and does not jump back:
    /// 26 December 2026, a third fewer jumps, for 1 train in 100 more that is over 500 m out.
    /// </summary>
    const double TubeWaitsM = 800;
    /// <summary>At least this fast when it is behind, or it would never reach a stop where the plan has it standing.</summary>
    const double SlowestCatchUpMps = 4;
    /// <summary>
    /// A bus that was measured is met at once, or it is still shown coming when it has gone past: 26 December 2026, with 25 and not 10, buses that had passed
    /// over 30 s before went from 2.6% to 0.3%. Drawing them some seconds further on as well was tried: more were then shown passing before they came.
    /// </summary>
    const double MeasuredCatchUpMps = 25;
    static readonly TimeSpan GoneAfter = TimeSpan.FromMinutes(10);

    /// <summary>
    /// How old its data may be before it is shown as old. The Overground and the Elizabeth line are asked station by station once a minute, and TfL's
    /// answer was already up to 89 s old when it came (26 December 2026: over 60 s in one of four), so theirs is 149 s old with nothing wrong.
    /// The same in the browser: quietAfterMs in web/src/words.ts.
    /// </summary>
    public static TimeSpan DimAfter(Mode? mode) => TimeSpan.FromMinutes(mode is Mode.Overground or Mode.Elizabeth ? 3 : 2);

    /// <summary>Carries on from where the vehicle is shown, and meets the plan by going faster or slower. Null when its data is too old to draw it.</summary>
    public static Path? Next(Path? shown, string key, int trip, Placement target, Func<DateTimeOffset, double> plan, DateTimeOffset now, Mode? mode = null)
    {
        var age = now - target.AsOf;
        if (age >= GoneAfter) return null;
        var (at, jumped) = (target.DistanceM, false);
        if (shown is not null && shown.Trip == trip)
        {
            at = shown.At(now);
            jumped = target.DistanceM - at > JumpM || at - target.DistanceM > (mode == Mode.Tube ? TubeWaitsM : JumpM);
            if (jumped) at = target.DistanceM;
        }

        var (slowest, whenAhead) = target.Method == Method.Gps ? (MeasuredCatchUpMps, 0) : (SlowestCatchUpMps, WhenAhead);
        var points = new PathPoint[Steps + 1];
        points[0] = new(0, at);
        var (planned, end) = (plan(now), plan(now.AddSeconds(Steps * StepSec)));
        for (var i = 1; i < points.Length; i++)
        {
            var next = plan(now.AddSeconds(i * StepSec));
            var step = Math.Max(0, next - planned);
            at = at <= next
                ? Math.Min(next, at + Math.Max(step * FastestCatchUp, slowest * StepSec))
                // Ahead of the plan: at half speed until it catches up, and standing when it was measured or is over a minute ahead.
                : Math.Max(at, Math.Min(end, Math.Max(next, at + step * whenAhead)));
            points[i] = new(i * StepSec, at);
            planned = next;
        }
        return new(key, trip, now, points, jumped, Dimmed: age >= DimAfter(mode));
    }
}
