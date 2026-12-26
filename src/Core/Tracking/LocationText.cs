namespace Transport.Core.Tracking;

/// <summary>What the Tube feed says in words about where a train is. The names are as the feed writes them.</summary>
public abstract record LocationText
{
    /// <summary>Without a stop: the one it is predicted at first.</summary>
    public sealed record At(string? Stop) : LocationText;
    public sealed record Between(string From, string To) : LocationText;
    public sealed record Approaching(string Stop) : LocationText;
    public sealed record Left(string Stop) : LocationText;
    public sealed record Unknown : LocationText;

    public static readonly LocationText Nothing = new Unknown();

    /// <summary>isStop tells where the first name ends in "Between Elephant and Castle and Lambeth North".</summary>
    public static LocationText Parse(string text, Func<string, bool> isStop)
    {
        if (text == "At Platform") return new At(null);
        if (After("At ") is { } at) return new At(at);
        if (After("Approaching ") is { } next) return new Approaching(next);
        if ((After("Left ") ?? After("Departed ") ?? After("Leaving ")) is { } last) return new Left(last);
        if (After("Between ") is { } both)
            for (var and = both.IndexOf(" and ", StringComparison.Ordinal); and >= 0; and = both.IndexOf(" and ", and + 1, StringComparison.Ordinal))
                if (isStop(both[..and]) && isStop(both[(and + 5)..])) return new Between(both[..and], both[(and + 5)..]);
        return Nothing;

        string? After(string start)
        {
            if (!text.StartsWith(start, StringComparison.Ordinal)) return null;
            var platform = text.IndexOf(" Platform", StringComparison.Ordinal);
            return (platform > start.Length ? text[start.Length..platform] : text[start.Length..]).Trim();
        }
    }
}
