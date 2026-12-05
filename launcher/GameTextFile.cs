using System.Text;
using System.Text.RegularExpressions;

namespace RFactor1VR;

// rFactor's own key="value" text files: the player file (UserData\<p>\<p>.PLR) and the per-mod
// career file (<mod>.cch). Lines look like `Head Physics="1.00000" // comment`, in [ SECTION ]s,
// ANSI (1252) text with CRLF. Only the value between the quotes of an existing key is changed;
// every other byte (comments, spacing, line endings, unknown keys) stays as it was. Keys are
// unique in these files, so lookup ignores sections and case.
internal sealed partial class GameTextFile
{
    private static readonly Encoding Ansi = CodePages.Windows1252;
    private readonly List<string> lines;      // without their line endings
    private readonly List<string> endings;    // "\r\n", "\n" or "" (last line)

    private GameTextFile(string text)
    {
        lines = [];
        endings = [];
        var start = 0;
        while (start <= text.Length)
        {
            var newline = text.IndexOf('\n', start);
            if (newline < 0)
            {
                lines.Add(text[start..]);
                endings.Add("");
                break;
            }
            var end = newline > start && text[newline - 1] == '\r' ? newline - 1 : newline;
            lines.Add(text[start..end]);
            endings.Add(text[end..(newline + 1)]);
            start = newline + 1;
        }
    }

    public static GameTextFile Parse(byte[] content) => new(Ansi.GetString(content));
    public static GameTextFile Load(string path) => Parse(File.ReadAllBytes(path));

    public byte[] ToBytes()
    {
        var text = new StringBuilder();
        for (var i = 0; i < lines.Count; ++i) text.Append(lines[i]).Append(endings[i]);
        return Ansi.GetBytes(text.ToString());
    }

    // key, '=', optional quote, value, matching quote, rest of the line (comment).
    [GeneratedRegex("^(?<key>[^=/\\[\\r\\n][^=\\r\\n]*?)\\s*=\\s*(?<open>\"?)(?<value>[^\"\\r\\n]*)(?<close>\"?)(?<rest>.*)$")]
    private static partial Regex Entry();

    private int Find(string key, out Match match)
    {
        for (var i = 0; i < lines.Count; ++i)
        {
            var line = lines[i];
            if (line.Length == 0 || line[0] == '/' || line[0] == '[') continue;
            var candidate = Entry().Match(line);
            if (candidate.Success && candidate.Groups["key"].Value.Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                match = candidate;
                return i;
            }
        }
        match = Match.Empty;
        return -1;
    }

    public string? Get(string key) => Find(key, out var match) >= 0 ? Unquoted(match) : null;

    private static string Unquoted(Match match)
    {
        var value = match.Groups["value"].Value;
        // Unquoted values end at a comment.
        if (match.Groups["open"].Length == 0)
        {
            var whole = value + match.Groups["rest"].Value;
            var comment = whole.IndexOf("//", StringComparison.Ordinal);
            value = (comment >= 0 ? whole[..comment] : whole).Trim();
        }
        return value;
    }

    // Sets an existing key's value; false when the file has no such key.
    public bool Set(string key, string value)
    {
        if (value.Contains('"') || value.Contains('\r') || value.Contains('\n')) throw new ArgumentException("Values may not contain quotes or line breaks.", nameof(value));
        var index = Find(key, out var match);
        if (index < 0) return false;
        var line = lines[index];
        if (match.Groups["open"].Length > 0 && match.Groups["close"].Length > 0)
        {
            var group = match.Groups["value"];
            lines[index] = line[..group.Index] + value + line[(group.Index + group.Length)..];
        }
        else
        {
            // Unquoted: replace up to the comment and quote the new value.
            var equals = line.IndexOf('=');
            var tail = line[(equals + 1)..];
            var comment = tail.IndexOf("//", StringComparison.Ordinal);
            lines[index] = line[..(equals + 1)] + "\"" + value + "\"" + (comment >= 0 ? " " + tail[comment..] : "");
        }
        return true;
    }

    public IEnumerable<string> Keys()
    {
        foreach (var line in lines)
        {
            if (line.Length == 0 || line[0] == '/' || line[0] == '[') continue;
            var match = Entry().Match(line);
            if (match.Success) yield return match.Groups["key"].Value.Trim();
        }
    }
}

internal static class CodePages
{
    // .NET (Core) knows only Unicode encodings until the code pages provider is registered.
    public static Encoding Windows1252 { get; } = Create();

    private static Encoding Create()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1252);
    }
}
