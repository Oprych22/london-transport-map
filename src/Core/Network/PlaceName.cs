using System.Text;

namespace Transport.Core.Network;

public static class PlaceName
{
    static readonly string[] Endings = [" underground station", " underground", " dlr station", " rail station", " tram stop", " station"];

    /// <summary>"King's Cross St. Pancras Underground Station" and "Kings Cross St Pancras" both become "kings cross st pancras". Text in brackets is dropped.</summary>
    public static string Plain(string name)
    {
        var plain = new StringBuilder(name.Length);
        var depth = 0;
        foreach (var c in name)
        {
            if (c == '(') depth++;
            if (depth == 0)
            {
                if (char.IsLetterOrDigit(c)) plain.Append(char.ToLowerInvariant(c));
                else if (c == '&') plain.Append(plain.Length > 0 && plain[^1] == ' ' ? "and " : " and ");
                else if (c is not ('\'' or '’' or '.') && plain.Length > 0 && plain[^1] != ' ') plain.Append(' ');
            }
            else if (plain.Length > 0 && plain[^1] != ' ') plain.Append(' ');
            if (c == ')' && depth > 0) depth--;
        }
        var text = plain.ToString().TrimEnd();
        foreach (var ending in Endings)
            if (text.EndsWith(ending, StringComparison.Ordinal)) return text[..^ending.Length];
        return text;
    }
}
