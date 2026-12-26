using System.Globalization;
using Transport.App.Map;
using Transport.App.Network;
using Transport.App.Polling;
using Transport.App.Recording;
using Transport.App.Replay;

switch (args)
{
    case ["record", "--hours", var hours, .. var rest] when double.TryParse(hours, CultureInfo.InvariantCulture, out var length) && length > 0 && rest is [] or ["--to", _]:
        return await RecordCommand.RunAsync(TimeSpan.FromHours(length), args is [_, _, _, _, var folder] ? folder : "data/recordings");
    case ["import"] or ["import", "--reuse"]:
        return await ImportCommand.RunAsync("data/network.db", reuse: args.Length == 2);
    case ["rail-routes", .. var rest] when rest.Count(a => a != "--again") <= 1 && rest.All(a => a == "--again" || !a.StartsWith('-')):
        return RailRoutesCommand.Run(rest.FirstOrDefault(a => a != "--again"), again: rest.Contains("--again"));
    case ["replay", var recording]:
        return ReplayCommand.Run(recording);
    case ["replay", var recording, "--estimated"]:
        return ReplayCommand.Run(recording, usePositions: false);
    case ["replay", var recording, "--rail"]:
        return ReplayCommand.Run(recording, railOnly: true);
    // A part of a recording, so that several can run beside each other.
    case ["replay", var recording, "--minutes", var after, var minutes, .. var how] when double.TryParse(after, CultureInfo.InvariantCulture, out var skip) && double.TryParse(minutes, CultureInfo.InvariantCulture, out var lasts) && how is [] or ["--estimated"]:
        return ReplayCommand.Run(recording, usePositions: args.Length == 5, from: TimeSpan.FromMinutes(skip), length: TimeSpan.FromMinutes(lasts));
    case ["report", var recorded]:
        if (!File.Exists(Path.Combine(recorded, "index.jsonl"))) { Console.Error.WriteLine($"No recording in {recorded}"); return 1; }
        Console.Write(ReportReader.Read(recorded, NetworkStore.Load("data/network.db")).ToMarkdown());
        return 0;
    case ["serve", "--pretend", .. var rest] when rest is [] or [_] && (rest is [] || int.TryParse(rest[0], CultureInfo.InvariantCulture, out _)):
        await using (var app = MapServer.BuildPretend(NetworkStore.Load("data/network.db"), rest is [var total] ? int.Parse(total, CultureInfo.InvariantCulture) : 7000,
            "web/dist", "data", Environment.GetEnvironmentVariable("MAP_ADDRESS") ?? "http://127.0.0.1:8128"))
            await app.RunAsync();
        return 0;
    case ["serve"]:
        if (Environment.GetEnvironmentVariable("TFL_APP_KEY") is not { } key || string.IsNullOrWhiteSpace(key)) { Console.Error.WriteLine("TFL_APP_KEY is not set: set -a; . ./.env; set +a"); return 2; }
        await using (var app = LiveServer.Build(NetworkStore.Load("data/network.db"), key, Environment.GetEnvironmentVariable("BUS_SOURCE") ?? "countdown",
            new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }, TimeProvider.System, "web/dist", "data", Environment.GetEnvironmentVariable("MAP_ADDRESS") ?? "http://127.0.0.1:8128",
            Environment.GetEnvironmentVariable("ACCURACY_FILE") is { Length: > 0 } file ? file : null, Environment.GetEnvironmentVariable("HOME_PLACES") is { Length: > 0 } places ? places : null,
            Environment.GetEnvironmentVariable("BODS_API_KEY") is { Length: > 0 } bods ? bods : null,
            Environment.GetEnvironmentVariable("PUBLIC_ADDRESS") is { Length: > 0 } open
                ? new(open, int.TryParse(Environment.GetEnvironmentVariable("PUBLIC_SOCKETS"), CultureInfo.InvariantCulture, out var most) ? most : 50) : null))
            await app.RunAsync();
        return 0;
    case ["accuracy", .. var days] when days.Length <= 2 && days.All(d => DateOnly.TryParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)):
        var asked = days.Select(d => DateOnly.ParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture)).ToList();
        return AccuracyReport.Run("data/accuracy.db", asked is [var from, ..] ? from : null, asked is [_, var to] ? to : null);
    default:
        Console.Error.WriteLine("Usage: record --hours N [--to FOLDER] | import [--reuse] | rail-routes [FILE] [--again] | replay FOLDER [--rail | --estimated | --minutes AFTER LENGTH [--estimated]] | report FOLDER | accuracy [FROM-DAY [TO-DAY]] | serve [--pretend [VEHICLES]]");
        return 2;
}
