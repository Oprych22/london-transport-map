using System.Text.Json;

namespace Transport.Core.Feeds;

/// <summary>A line can have several statuses at once. Severity 10 is good service; Description is the text of each different one.</summary>
public record LineStatus(string LineId, Mode Mode, IReadOnlyList<int> Severities, string Description);

/// <summary>Reads TfL's /Line/Mode/{modes}/Status.</summary>
public static class LineStatusParser
{
    static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>By line id. Lines of modes we do not know are left out.</summary>
    public static IReadOnlyDictionary<string, LineStatus> Parse(Stream body)
    {
        var lines = new Dictionary<string, LineStatus>();
        foreach (var line in JsonSerializer.Deserialize<Line[]>(body, Web) ?? [])
            if (line.Id is not null && Modes.FromTfl(line.ModeName) is { } mode)
                lines[line.Id] = new(line.Id, mode, (line.LineStatuses ?? []).Select(s => s.StatusSeverity).ToList(),
                    string.Join(", ", (line.LineStatuses ?? []).Select(s => s.StatusSeverityDescription).Distinct()));
        return lines;
    }

    sealed record Line(string? Id, string? ModeName, Status[]? LineStatuses);
    sealed record Status(int StatusSeverity, string? StatusSeverityDescription);
}
