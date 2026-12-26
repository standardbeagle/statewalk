using System.Globalization;
using System.Text;

namespace Statewalk.Kdl;

/// <summary>One KDL node: a name, positional arguments, named properties and children.</summary>
public sealed record KdlNode(string Name, IReadOnlyList<object?> Args, IReadOnlyDictionary<string, object?> Props, IReadOnlyList<KdlNode> Children, int Line)
{
    /// <summary>The file it was included from; null for a node of the file that was read.</summary>
    public string? File { get; init; }

    public KdlNode From(string file) => this with { File = file, Children = [.. Children.Select(c => c.From(file))] };

    public string? Arg(int i) => i < Args.Count ? Args[i] as string : null;

    public string? Prop(string key) => Props.TryGetValue(key, out var v) ? v?.ToString() : null;

    public bool Flag(string key) => Props.TryGetValue(key, out var v) && v is true;

    public IEnumerable<string> StringArgs() => Args.Select(a => a?.ToString() ?? "");
}

public sealed class KdlException(string file, int line, string message) : Exception($"{file}:{line}: {message}")
{
    public string File { get; } = file;
    public int LineNumber { get; } = line;
}

/// <summary>
/// The KDL subset statewalk reads: nodes, string, number and boolean values (v2 <c>#true</c> or v1
/// <c>true</c>), <c>key=value</c> properties, child blocks, <c>//</c>, <c>/* */</c> and <c>/-</c>
/// comments and <c>;</c> terminators. Anything else is refused naming the line.
/// </summary>
public sealed class KdlParser
{
    private readonly string _text;
    private readonly string _file;
    private int _pos;
    private int _line = 1;

    private KdlParser(string text, string file)
    {
        _text = text;
        _file = file;
    }

    public static IReadOnlyList<KdlNode> Parse(string text, string file = "<input>") => new KdlParser(text, file).Document(topLevel: true);

    private List<KdlNode> Document(bool topLevel)
    {
        var nodes = new List<KdlNode>();
        while (true)
        {
            SkipBlank(includeNewlines: true);
            if (_pos >= _text.Length)
            {
                if (!topLevel) throw Error("a '{' block is not closed");
                return nodes;
            }
            if (_text[_pos] == '}')
            {
                if (topLevel) throw Error("unexpected '}'");
                _pos++;
                return nodes;
            }
            var slashdash = false;
            if (Peek("/-"))
            {
                _pos += 2;
                SkipBlank(includeNewlines: true);
                slashdash = true;
            }
            var node = Node();
            if (!slashdash) nodes.Add(node);
        }
    }

    private KdlNode Node()
    {
        var line = _line;
        var name = Identifier() ?? (Current == '"' ? QuotedString() : throw Error($"expected a node name, found '{Current}'"));
        var args = new List<object?>();
        var props = new Dictionary<string, object?>(StringComparer.Ordinal);
        var children = new List<KdlNode>();
        while (true)
        {
            SkipBlank(includeNewlines: false);
            if (_pos >= _text.Length) break;
            var c = _text[_pos];
            if (c == '\n' || c == ';')
            {
                _pos++;
                if (c == '\n') _line++;
                break;
            }
            if (c == '}') break;
            if (c == '{')
            {
                _pos++;
                children.AddRange(Document(topLevel: false));
                continue;
            }
            var slashdash = false;
            if (Peek("/-"))
            {
                _pos += 2;
                SkipBlank(includeNewlines: false);
                slashdash = true;
                if (Current == '{')
                {
                    _pos++;
                    Document(topLevel: false);
                    continue;
                }
            }
            var start = _pos;
            var ident = Identifier();
            if (ident != null && Current == '=')
            {
                _pos++;
                var value = Value();
                if (!slashdash) props[ident] = value;
                continue;
            }
            if (ident != null)
            {
                _pos = start;
                var bare = BareValue();
                if (!slashdash) args.Add(bare);
                continue;
            }
            if (c == '"')
            {
                var s = QuotedString();
                if (Current == '=')
                {
                    _pos++;
                    var value = Value();
                    if (!slashdash) props[s] = value;
                    continue;
                }
                if (!slashdash) args.Add(s);
                continue;
            }
            var v = Value();
            if (!slashdash) args.Add(v);
        }
        return new KdlNode(name, args, props, children, line);
    }

    private object? Value()
    {
        if (Current == '"') return QuotedString();
        return BareValue();
    }

    private object? BareValue()
    {
        var start = _pos;
        while (_pos < _text.Length && !IsTerminator(_text[_pos])) _pos++;
        var token = _text[start.._pos];
        switch (token)
        {
            case "#true" or "true": return true;
            case "#false" or "false": return false;
            case "#null" or "null": return null;
        }
        if (long.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l)) return l;
        if (decimal.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
        if (token.Length > 0 && token[0] != '#' && token.All(IsIdentChar)) return token;
        throw Error($"'{token}' is not a value statewalk reads (a quoted string, a number, #true, #false or #null)");
    }

    private string? Identifier()
    {
        if (_pos >= _text.Length) return null;
        var c = _text[_pos];
        if (!(char.IsLetter(c) || c == '_' || c == '-' && _pos + 1 < _text.Length && !char.IsDigit(_text[_pos + 1]))) return null;
        var start = _pos;
        while (_pos < _text.Length && IsIdentChar(_text[_pos])) _pos++;
        return _text[start.._pos];
    }

    private static bool IsIdentChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '-' or '.' or ':';

    private static bool IsTerminator(char c) => char.IsWhiteSpace(c) || c is ';' or '{' or '}' or '=' or '"';

    private string QuotedString()
    {
        var line = _line;
        _pos++;
        var sb = new StringBuilder();
        while (true)
        {
            if (_pos >= _text.Length) throw new KdlException(_file, line, "a string is not closed");
            var c = _text[_pos++];
            if (c == '"') return sb.ToString();
            if (c == '\n') _line++;
            if (c != '\\')
            {
                sb.Append(c);
                continue;
            }
            if (_pos >= _text.Length) throw Error("a string ends in a backslash");
            var e = _text[_pos++];
            sb.Append(e switch
            {
                'n' => '\n',
                't' => '\t',
                'r' => '\r',
                '"' => '"',
                '\\' => '\\',
                '/' => '/',
                _ => throw Error($"the escape '\\{e}' is not one statewalk reads"),
            });
        }
    }

    private void SkipBlank(bool includeNewlines)
    {
        while (_pos < _text.Length)
        {
            var c = _text[_pos];
            if (c == '\n')
            {
                if (!includeNewlines) return;
                _line++;
                _pos++;
            }
            else if (c == ';' && includeNewlines) _pos++;
            else if (char.IsWhiteSpace(c)) _pos++;
            else if (Peek("//"))
            {
                while (_pos < _text.Length && _text[_pos] != '\n') _pos++;
            }
            else if (Peek("/*"))
            {
                var end = _text.IndexOf("*/", _pos + 2, StringComparison.Ordinal);
                if (end < 0) throw Error("a /* comment is not closed");
                _line += _text.AsSpan(_pos, end - _pos).Count('\n');
                _pos = end + 2;
            }
            else if (c == '\\')
            {
                // Line continuation: a backslash, optional blanks or a comment, then a newline.
                _pos++;
                while (_pos < _text.Length && _text[_pos] is ' ' or '\t') _pos++;
                if (Peek("//")) while (_pos < _text.Length && _text[_pos] != '\n') _pos++;
                if (_pos < _text.Length && _text[_pos] == '\n')
                {
                    _line++;
                    _pos++;
                }
            }
            else return;
        }
    }

    private char Current => _pos < _text.Length ? _text[_pos] : '\0';

    private bool Peek(string s) => string.CompareOrdinal(_text, _pos, s, 0, s.Length) == 0;

    private KdlException Error(string message) => new(_file, _line, message);
}
