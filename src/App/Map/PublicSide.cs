namespace Transport.App.Map;

/// <summary>
/// A second address of the same server, for everyone: the tunnel from the internet comes in here, and what is asked here is asked by a stranger.
/// It gets no home and places (there is no login), and at most so many browsers at once, so that the line out and the browsers on the other side keep their room.
/// It must be on this machine only (127.0.0.1): the tunnel is the one way to it.
/// </summary>
public sealed record PublicSide(string Address, int MostSockets)
{
    readonly int port = new Uri(Address).Port;

    public bool Has(HttpContext context) => context.Connection.LocalPort == port;
}
