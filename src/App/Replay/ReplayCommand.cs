using System.Diagnostics;
using Transport.App.Network;
using Transport.App.Recording;

namespace Transport.App.Replay;

public static class ReplayCommand
{
    public static int Run(string folder, bool railOnly = false, bool usePositions = true, TimeSpan? from = null, TimeSpan? length = null)
    {
        if (!File.Exists(System.IO.Path.Combine(folder, "index.jsonl"))) { Console.Error.WriteLine($"No recording in {folder}"); return 1; }
        var began = Stopwatch.GetTimestamp();
        var report = Replayer.Run(folder, NetworkStore.Load("data/network.db"), railOnly, usePositions, from, length);
        var hours = Math.Max(report.Length.TotalHours, 1 / 60.0);
        Console.WriteLine($"{report.Length:d\\.hh\\:mm\\:ss} replayed in {Stopwatch.GetElapsedTime(began).TotalSeconds:0} s; slowest step {report.SlowestTick.TotalMilliseconds:0} ms");
        Console.WriteLine($"{report.Unreadable} fetches failed or unreadable. Not used yet: {(report.NotUsed.Count == 0 ? "none" : string.Join(", ", report.NotUsed))}");
        Console.WriteLine($"\n{"mode",-12}{"most",7}{"drawn",7}{"mean",8}{"no route",10}{"jumps/h",9}{"new trips",11}{"reversals",11}");
        foreach (var (mode, m) in report.Modes.OrderBy(m => m.Key))
            Console.WriteLine($"{mode,-12}{m.Most,7}{m.MostDrawn,7}{report.Mean(mode),8:0}{m.WithoutRoute,10}{m.Jumps / hours,9:0.0}{m.NewTrips,11}{m.Reversals,11}");
        foreach (var (mode, m) in report.Modes.Where(m => m.Value.OffM.Count > 0).OrderBy(m => m.Key))
        {
            var off = m.OffM.Order().ToList();
            Console.WriteLine($"\n{mode}: drawn {off[off.Count / 2]:0} m (half), {off[off.Count * 9 / 10]:0} m (9 in 10) from where the next answer or position puts it; {100.0 * off.Count(o => o > 500) / off.Count:0.0}% over 500 m, of {off.Count}");
        }
        WritePasses(report.Passes);
        if (report.Lines.Count > 0) Console.WriteLine("\ntrains without an ID, followed to their destination without a broken or ambiguous link");
        foreach (var (line, l) in report.Lines.OrderBy(l => l.Key, StringComparer.Ordinal)) Console.WriteLine($"{line,-20}{l.Followed} of {l.Trains}, {100.0 * l.Followed / l.Trains:0}%; ambiguous {l.Ambiguous}, lost on the way {l.Trains - l.Followed - l.Ambiguous}");
        if (report.Ends.Count > 0) Console.WriteLine("\ntrips whose destination is a stop of their route (B8: 80% of buses is enough)");
        foreach (var (mode, e) in report.Ends.OrderBy(e => e.Key)) Console.WriteLine($"{mode,-12}{e.Known} of {e.Trips}, {100.0 * e.Known / e.Trips:0}%");
        if (report.Mixed > 0) Console.WriteLine($"{report.Mixed} Tube trips are not offered, as their rows do not make one train");
        foreach (var (name, count) in report.EndsUnknown.OrderByDescending(e => e.Value).Take(20)) Console.WriteLine($"{count,6}  {name}");
        var texts = report.Texts.Values.Sum();
        if (texts > 0) Console.WriteLine("\nlocation texts by form, over 1% of rows");
        foreach (var (form, count) in report.Texts.Where(t => t.Value * 100.0 > texts).OrderByDescending(t => t.Value)) Console.WriteLine($"{100.0 * count / texts,5:0.0}%  {form}");
        if (report.Eta.Outcomes.Count > 0) AccuracyReport.Write(report.Eta, Console.Out);
        return report.Modes.Values.Any(m => m.Reversals > 0) ? 1 : 0;
    }

    /// <summary>For someone at the roadside: did the bus pass when the map showed it passing?</summary>
    static void WritePasses(Core.Recording.PassErrors passes)
    {
        if (passes.Errors.Count == 0) return;
        var early = passes.Errors.Select(e => e.EarlySec).Order().ToList();
        double Share(Func<double, bool> has) => 100.0 * early.Count(has) / early.Count;
        Console.WriteLine($"\nbuses shown passing spots every 200 m: {early.Count}, and {passes.NotShown} not shown there within 4 minutes");
        Console.WriteLine($"median {early[early.Count / 2]:+0;-0;0} s (over 0: the map was early); within 15 s {Share(e => Math.Abs(e) <= 15):0}%, 30 s {Share(e => Math.Abs(e) <= 30):0}%, 60 s {Share(e => Math.Abs(e) <= 60):0}%");
        Console.WriteLine($"had passed and was still shown coming, by over 15 s {Share(e => e < -15):0.0}%, 30 s {Share(e => e < -30):0.0}%, 60 s {Share(e => e < -60):0.0}%");
        Console.WriteLine($"was shown passing before it came, by over 15 s {Share(e => e > 15):0.0}%, 30 s {Share(e => e > 30):0.0}%, 60 s {Share(e => e > 60):0.0}%");
    }
}
