using System.Text.RegularExpressions;

namespace Statewalk.Testability;

/// <summary>A type as its source declares it. <see cref="Start"/> is where the declaration begins, <see cref="Open"/> and <see cref="Close"/> are its braces.</summary>
internal sealed record CSharpType(string Name, bool Partial, IReadOnlyList<string> Bases, int Start, int Open, int Close);

/// <summary>A member of a type: a method, property or nested type has one name, a field declaration one or more.</summary>
internal sealed record CSharpMember(IReadOnlyList<string> Names, bool IsField, bool IsType, int Start, int End)
{
    /// <summary>A method or a property: what can run.</summary>
    public bool IsCode => !IsField && !IsType;
}

/// <summary>
/// As much of C# as finding types and their members takes: comments and the contents of strings are blanked, in place, and
/// then brackets match. It is no compiler: text that does not compile gives some answer and never an error.
/// </summary>
internal static partial class CSharpText
{
    /// <summary>The text with every comment and what is between quotes as spaces. Quotes, line breaks and offsets stay.</summary>
    public static string Blank(string text)
    {
        var to = text.ToCharArray();
        for (var i = 0; i < text.Length;) i = Token(text, i, to);
        return new string(to);
    }

    private static void Clear(char[]? to, int from, int end)
    {
        if (to == null) return;
        for (var i = from; i < Math.Min(end, to.Length); i++)
            if (to[i] is not ('\n' or '\r')) to[i] = ' ';
    }

    /// <summary>Blanks the comment, character or string at <paramref name="i"/>, if there is one, and returns where the text goes on.</summary>
    private static int Token(string s, int i, char[]? to)
    {
        if (s[i] == '/' && i + 1 < s.Length && s[i + 1] is '/' or '*')
        {
            var line = s[i + 1] == '/';
            var end = s.IndexOf(line ? "\n" : "*/", i + 2, StringComparison.Ordinal);
            end = end < 0 ? s.Length : line ? end : end + 2;
            Clear(to, i, end);
            return end;
        }
        if (s[i] == '\'')
        {
            var end = i + 1;
            while (end < s.Length && s[end] is not ('\'' or '\n')) end += s[end] == '\\' ? 2 : 1;
            Clear(to, i + 1, end);
            return Math.Min(end + 1, s.Length);
        }
        var q = i;
        while (q < s.Length && s[q] is '$' or '@') q++;
        if (q >= s.Length || s[q] != '"') return i + 1;
        var prefix = s[i..q];
        var close = StringEnd(s, q, prefix.Contains('$'), prefix.Contains('@'));
        Clear(to, q + 1, close - 1);
        return close;
    }

    /// <summary>Where the string whose first quote is at <paramref name="q"/> is over.</summary>
    private static int StringEnd(string s, int q, bool holes, bool verbatim)
    {
        var quotes = 0;
        while (q + quotes < s.Length && s[q + quotes] == '"') quotes++;
        if (quotes >= 3)
        {
            var end = s.IndexOf(new string('"', quotes), q + quotes, StringComparison.Ordinal);
            return end < 0 ? s.Length : end + quotes;
        }
        for (var i = q + 1; i < s.Length; i++)
        {
            if (s[i] == '\\' && !verbatim) i++;
            else if (s[i] == '"')
            {
                if (!verbatim || i + 1 >= s.Length || s[i + 1] != '"') return i + 1;
                i++;
            }
            else if (holes && s[i] == '{')
            {
                if (i + 1 < s.Length && s[i + 1] == '{') i++;
                else i = HoleEnd(s, i);
            }
            // A plain string ends with its line; without this one stray quote would swallow the rest of the file.
            else if (s[i] == '\n' && !verbatim) return i;
        }
        return s.Length;
    }

    /// <summary>The closing brace of the interpolation that opens at <paramref name="i"/>; it may hold strings of its own.</summary>
    private static int HoleEnd(string s, int i)
    {
        var depth = 0;
        while (i < s.Length)
        {
            if (s[i] == '{') depth++;
            else if (s[i] == '}' && --depth == 0) return i;
            i = Token(s, i, null);
        }
        return s.Length - 1;
    }

    /// <summary>Every class, record and struct with a body, nested ones too.</summary>
    public static IEnumerable<CSharpType> Types(string blank)
    {
        foreach (Match m in TypeWord().Matches(blank))
        {
            if (m.Value.StartsWith("interface", StringComparison.Ordinal) || m.Value.StartsWith("enum", StringComparison.Ordinal)) continue;
            var open = m.Index + m.Length;
            var depth = 0;
            for (; open < blank.Length && !(depth == 0 && blank[open] is '{' or ';'); open++) depth += Step(blank[open]);
            if (open >= blank.Length || blank[open] == ';') continue;
            var header = blank[(m.Index + m.Length)..open];
            var line = blank.LastIndexOf('\n', m.Index) + 1;
            yield return new CSharpType(m.Groups["name"].Value, Partial().IsMatch(blank[line..m.Index]), Bases(header), m.Index, open, Close(blank, open));
        }
    }

    private static int Step(char c) => c is '(' or '[' or '{' ? 1 : c is ')' or ']' or '}' ? -1 : 0;

    /// <summary>The bracket that closes the one at <paramref name="open"/>.</summary>
    public static int Close(string blank, int open)
    {
        var depth = 0;
        for (var i = open; i < blank.Length; i++)
            if ((depth += Step(blank[i])) == 0) return i;
        return blank.Length - 1;
    }

    /// <summary>The expression that begins at <paramref name="from"/>, up to the comma, semicolon or bracket that ends it.</summary>
    public static string Expression(string blank, int from)
    {
        var end = from;
        for (var depth = 0; end < blank.Length; end++)
        {
            depth += Step(blank[end]);
            if (depth < 0 || depth == 0 && blank[end] is ';' or ',') break;
        }
        return blank[from..end].Trim();
    }

    /// <summary>The parts of a text between the separators that are in no bracket, a type's angle brackets included.</summary>
    public static List<string> Split(string text, char separator)
    {
        var parts = new List<string>();
        int depth = 0, from = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == separator && depth == 0)
            {
                parts.Add(text[from..i]);
                from = i + 1;
            }
            else depth += text[i] == '<' ? 1 : text[i] == '>' && i > 0 && text[i - 1] != '=' ? -1 : Step(text[i]);
        }
        parts.Add(text[from..]);
        return parts;
    }

    private static List<string> Bases(string header)
    {
        var parts = Split(Where().Split(header)[0], ':');
        return parts.Count < 2 ? [] : [.. Split(parts[1], ',').Select(b => BaseName().Match(b).Groups["name"].Value).Where(n => n.Length > 0)];
    }

    public static List<CSharpMember> Members(string blank, CSharpType type)
    {
        var members = new List<CSharpMember>();
        int depth = 0, start = type.Open + 1, header = -1;
        var value = false;
        for (var i = start; i < type.Close; i++)
        {
            var c = blank[i];
            if (depth == 0 && header < 0 && c is '{' or '=' or ';') header = i;
            if (depth == 0 && c == '=') value = true;
            depth += Step(c);
            // A body ends its member; the braces of a value, or of a property that is given one, do not.
            var over = depth == 0 && (c == ';' || c == '}' && !value && Next(blank, i + 1) != '=');
            if (!over) continue;
            if (Member(blank, start, header, i + 1) is { Names.Count: > 0 } member) members.Add(member);
            (start, header, value) = (i + 1, -1, false);
        }
        return members;
    }

    private static char Next(string s, int i)
    {
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        return i < s.Length ? s[i] : '\0';
    }

    private static CSharpMember Member(string blank, int start, int header, int end)
    {
        while (start < header && char.IsWhiteSpace(blank[start])) start++;
        var head = blank[start..header];
        if (TypeWord().Match(head) is { Success: true } nested) return new([nested.Groups["name"].Value], false, true, start, end);
        var signature = Where().Split(Split(head, ':')[0])[0].TrimEnd();
        if (signature.EndsWith(')'))
        {
            var depth = 0;
            var open = signature.Length - 1;
            for (; open >= 0; open--)
                if ((depth += Step(signature[open])) == 0) break;
            return new([LastName().Match(signature[..Math.Max(open, 0)]).Groups["name"].Value], false, false, start, end);
        }
        // `T A { get; }` and `T A => x` are no fields; `T a = 1, b` are two.
        var isField = blank[header] == ';' || blank[header] == '=' && blank[header + 1] != '>';
        if (!isField) return new([LastName().Match(signature).Groups["name"].Value], false, false, start, end);
        var names = Split(blank[start..(end - 1)], ',').Select(d => LastName().Match(d.Split('=')[0]).Groups["name"].Value).Where(n => n.Length > 0);
        return new([.. names], true, false, start, end);
    }

    [GeneratedRegex(@"\b(?:class|struct|record(?:\s+(?:class|struct))?|interface|enum)\s+(?!class\b|struct\b)(?<name>[A-Za-z_]\w*)")]
    private static partial Regex TypeWord();

    [GeneratedRegex(@"\bpartial\b")]
    private static partial Regex Partial();

    [GeneratedRegex(@"\bwhere\b")]
    private static partial Regex Where();

    [GeneratedRegex(@"^\s*(?:[\w:]+\.)*(?<name>\w+)")]
    private static partial Regex BaseName();

    [GeneratedRegex(@"(?<name>[A-Za-z_]\w*)\s*(?:<[^<>]*>)?\s*$")]
    private static partial Regex LastName();
}
