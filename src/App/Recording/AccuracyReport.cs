using System.Globalization;
using Transport.Core;
using Transport.Core.Recording;

namespace Transport.App.Recording;

/// <summary>Prints how wrong the predicted arrivals were, and how many minutes to spare the verdicts need.</summary>
public static class AccuracyReport
{
    const double MostMissed = 0.05;

    public static int Run(string file, DateOnly? from, DateOnly? to)
    {
        if (!File.Exists(file)) { Console.Error.WriteLine($"Nothing measured yet: no {file}"); return 1; }
        var days = EtaStore.Days(file, from, to);
        Console.WriteLine($"visits by day (UTC): {(days.Count == 0 ? "none" : string.Join(", ", days.Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Day:yyyy-MM-dd} {d.Visits}"))))}");
        Write(EtaStore.Load(file, from, to), Console.Out);
        return 0;
    }

    public static void Write(EtaErrors errors, TextWriter to)
    {
        void Line(FormattableString text) => to.WriteLine(text.ToString(CultureInfo.InvariantCulture));
        var modes = errors.Outcomes.Keys.Select(o => o.Mode).Distinct().Order().ToList();
        Line($"\npredicted arrivals against when they came, in seconds; above 0 is later than said");
        Line($"{"mode",-12}{"min out",8}{"samples",10}{"1 in 10 <",11}{"middle",8}{"1 in 10 >",11}{"known to",10}{"at platform",13}{"by GPS",8}");
        foreach (var mode in modes)
            foreach (var minutes in (int[])[10, 5, 2])
                if (errors.Spread(mode, minutes) is { } s)
                    Line($"{mode,-12}{minutes,8}{s.Samples,10}{s.LowSec,11}{s.MedianSec,8}{s.HighSec,11}{s.UncertaintySec,10:0}{100 * s.AtPlatform,12:0}%{100 * s.ByGps,7:0}%");

        Line($"\nhow visits ended; vanished: the whole vehicle gone while over a minute away; unsure: came in a gap, or the train could not be told from another");
        Line($"{"mode",-12}{"measured",10}{"vanished",10}{"unsure",10}");
        foreach (var mode in modes)
            Line($"{mode,-12}{errors.Visits(mode, EtaOutcome.Measured),10}{errors.Visits(mode, EtaOutcome.Vanished),10}{errors.Visits(mode, EtaOutcome.Unsure),10}");

        Line($"\n\"leave in N min\" would have missed it, by minutes to spare; - where it never says that");
        Line($"{"mode",-12}{"min out",8}{0,8}{1,8}{2,8}{3,8}{4,8}{5,8}");
        foreach (var mode in modes)
            foreach (var minutes in (int[])[10, 5])
            {
                string Share(int margin) => errors.Missed(mode, minutes, margin) is { } share ? (100 * share).ToString("0.0", CultureInfo.InvariantCulture) + "%" : "-";
                Line($"{mode,-12}{minutes,8}{Share(0),8}{Share(1),8}{Share(2),8}{Share(3),8}{Share(4),8}{Share(5),8}");
            }

        // One margin serves every mode, so the mode that needs most decides, and an average would hide it.
        Line($"\nminutes to spare for under 1 miss in 20, at each distance by itself; the mode that needs most decides. If the two differ, the vanished ones decide it and this is not settled");
        Line($"{"mode",-12}{"as measured",12}{"if all vanished were missed too",34}");
        foreach (var mode in modes)
        {
            string Needed(bool vanishedToo) => errors.MarginFor(mode, MostMissed, vanishedToo)?.ToString(CultureInfo.InvariantCulture) ?? "-";
            Line($"{mode,-12}{Needed(false),12}{Needed(true),34}");
        }
    }
}
