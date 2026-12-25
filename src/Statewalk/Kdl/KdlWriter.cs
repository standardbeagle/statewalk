using System.Globalization;
using System.Text;

namespace Statewalk.Kdl;

/// <summary>Writes nodes as KDL text <see cref="KdlParser"/> reads back to the same nodes. Comments are not kept.</summary>
public static class KdlWriter
{
    public static string Write(IEnumerable<KdlNode> nodes)
    {
        var sb = new StringBuilder();
        string? before = null;
        foreach (var n in nodes)
        {
            if (before != null && (n.Children.Count > 0 || before != n.Name)) sb.Append('\n');
            Node(sb, n, 0);
            before = n.Name;
        }
        return sb.ToString();
    }

    /// <summary>One node's own line, without its children: how a message names it.</summary>
    public static string Line(KdlNode n)
    {
        var sb = new StringBuilder(Name(n.Name));
        foreach (var a in n.Args) sb.Append(' ').Append(Value(a));
        foreach (var (k, v) in n.Props) sb.Append(' ').Append(Name(k)).Append('=').Append(Value(v));
        return sb.ToString();
    }

    private static void Node(StringBuilder sb, KdlNode n, int depth)
    {
        sb.Append(' ', depth * 4).Append(Line(n));
        if (n.Children.Count > 0)
        {
            sb.Append(" {\n");
            foreach (var c in n.Children) Node(sb, c, depth + 1);
            sb.Append(' ', depth * 4).Append('}');
        }
        sb.Append('\n');
    }

    private static string Name(string name) =>
        name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_') && name.All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.' or ':')
            ? name
            : Quote(name);

    private static string Value(object? v) => v switch
    {
        null => "#null",
        true => "#true",
        false => "#false",
        string s => Quote(s),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => Quote(v.ToString() ?? ""),
    };

    private static string Quote(string s) =>
        "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\t", "\\t").Replace("\r", "\\r") + "\"";
}
