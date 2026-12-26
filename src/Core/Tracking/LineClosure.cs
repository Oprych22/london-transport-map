using Transport.Core.Feeds;

namespace Transport.Core.Tracking;

public static class LineClosure
{
    /// <summary>
    /// Closed, suspended, planned closure, not running, service closed. Each means the whole line, whatever else is said with it;
    /// the "part" kinds (3, 5, 11) do not close it. A closed line still sends predictions, as on Christmas Day.
    /// </summary>
    public static bool IsClosed(LineStatus status) => status.Severities.Any(s => s is 1 or 2 or 4 or 16 or 20);
}
