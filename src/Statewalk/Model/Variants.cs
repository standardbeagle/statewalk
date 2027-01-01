using System.Globalization;
using Statewalk.Kdl;

namespace Statewalk.Model;

/// <summary>A variant of a model: what it is called, the rules that must break in it, and why it is there.</summary>
public sealed record VariantDef(string Name, IReadOnlyList<string> Expect, string? Description, int Line)
{
    /// <summary>The word an <c>expect</c> uses for a world nothing can leave.</summary>
    public const string Deadlock = "deadlock";
}

/// <summary>
/// "This model, with these changes": edits on a model's nodes, made before they are read as a model
/// (docs/design/variants.md). Every edit must find exactly one node and change something, so a variant whose model has
/// moved on is a problem that names the variant's line, never a silent difference.
/// </summary>
public static class Variants
{
    /// <summary>
    /// The properties the loader reads, per kind of node (a description is the reader's, on any of them). A model may hold
    /// others, which mean nothing; an edit may not, since it would change nothing.
    /// </summary>
    private static readonly Dictionary<string, string[]> Properties = new()
    {
        ["machine"] = ["fair"],
        ["record"] = [],
        ["state"] = ["initial", "terminal", "unborn", "observe-as", "observe", "when"],
        ["instance"] = ["initial"],
        ["field"] = ["type", "initial", "tolerance", "bound", "observe", "one-of", "set-of", "ref", "min", "max"],
        ["action"] = ["creates", "environment", "follows", "fault", "fair", "sends"],
        ["actor"] = ["role"],
        ["invariant"] = [],
        ["eventually"] = ["within"],
        ["requires"] = ["bound", "waits"],
        ["move"] = ["from", "to", "surface"],
        ["supports"] = ["keeps"],
        ["unsupported"] = ["reason"],
        ["effect"] = ["instance", "machine", "from", "to"],
        ["param"] = ["type", "default", "min", "max", "min-length", "max-length", "refusal", "one-of"],
        ["report"] = ["type", "min", "max", "default"],
        ["refusal"] = ["from", "reason", "role", "text"],
        ["control"] = ["adapter", "from"],
        ["clock"] = ["by", "to"],
        ["add"] = ["cap"],
    };

    private sealed class EditException(string message) : Exception(message);

    /// <summary>What a <c>variant</c> node declares, or null with the problems told.</summary>
    public static VariantDef? Read(KdlNode n, Action<KdlNode, string> problem)
    {
        if (n.Arg(0) is not { Length: > 0 } name || !name.All(c => char.IsLetterOrDigit(c) || c is '-' or '_'))
        {
            problem(n, "a variant needs a name of letters, digits, - and _: variant \"name\" expect=\"rule\" { ... }");
            return null;
        }
        var ok = true;
        void Bad(KdlNode at, string message)
        {
            ok = false;
            problem(at, $"variant '{name}': {message}");
        }
        var expect = (n.Prop("expect") ?? "").Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
        if (expect.Length == 0) Bad(n, $"it needs expect=\"...\": the invariant or the eventually that must break, or {VariantDef.Deadlock}");
        foreach (var p in n.Props.Keys.Where(p => p is not ("expect" or "description"))) Bad(n, $"unknown property '{p}' (expected expect or description)");
        if (n.Args.Count > 1) Bad(n, "it takes one name");
        if (n.Children.Count == 0) Bad(n, "it changes nothing (expected change, remove or add)");
        foreach (var c in n.Children.Where(c => c.Name is not ("change" or "remove" or "add"))) Bad(c, $"unknown edit '{c.Name}' (expected change, remove or add)");
        return ok ? new VariantDef(name, expect, n.Prop("description"), n.Line) : null;
    }

    /// <summary>The model's nodes with the variant's edits made in order; null with the problem told when one does not fit.</summary>
    public static IReadOnlyList<KdlNode>? Apply(IReadOnlyList<KdlNode> model, KdlNode variant, Action<KdlNode, string> problem)
    {
        var nodes = model;
        foreach (var edit in variant.Children)
        {
            try
            {
                nodes = Edit(nodes, edit);
            }
            catch (EditException e)
            {
                // The edits after this one may build on it: their problems would only repeat it.
                problem(edit, $"variant '{variant.Arg(0)}': {e.Message}");
                return null;
            }
        }
        return nodes;
    }

    private static IReadOnlyList<KdlNode> Edit(IReadOnlyList<KdlNode> nodes, KdlNode edit)
    {
        if (edit.Args.Any(a => a is null)) throw new EditException($"{edit.Name} takes names, not #null");
        if (edit.Args.Count == 0)
        {
            if (edit.Name != "add") throw new EditException($"{edit.Name} needs what it is about: {edit.Name} \"Machine.action\" ...");
            if (edit.Props.Count > 0 || edit.Children.Count == 0) throw new EditException("add at the top of the model takes a block of nodes: add { ... }");
            if (edit.Children.FirstOrDefault(c => c.Name is "model" or "variant") is { } own) throw new EditException($"add: a variant adds no {own.Name}");
            if (edit.Children.Any(c => c.Name == "fixture") && nodes.Any(n => n.Name == "fixture")) throw new EditException("add: the model has a fixture; change it");
            return Added(nodes, edit.Children, "the model");
        }
        var named = edit.Arg(0) ?? throw new EditException($"{edit.Name} takes a name in quotes first");
        var kind = edit.Prop("kind");
        return Named(nodes, named, kind, edit, node =>
        {
            if (edit.Args.Count == 1) return OnNode(node, edit);
            var children = node.Children.ToList();
            var at = Child(node, named, edit);
            Put(children, at, OnNode(children[at], edit));
            return node with { Children = children };
        });
    }

    private static void Put(List<KdlNode> list, int at, KdlNode? node)
    {
        if (node == null) list.RemoveAt(at);
        else list[at] = node;
    }

    /// <summary>Finds the one node a name means, at the top of the model or in a machine, and puts what the edit makes of it in its place.</summary>
    private static List<KdlNode> Named(IReadOnlyList<KdlNode> nodes, string name, string? kind, KdlNode edit, Func<KdlNode, KdlNode?> change)
    {
        bool Is(KdlNode n, string wanted) =>
            (kind == null || n.Name == kind) && (n.Name is "fixture" or "model" ? n.Name == "fixture" && wanted == "fixture" : n.Arg(0) == wanted);

        var top = Matching(nodes, n => Is(n, name));
        var inner = new List<(int Machine, int Child)>();
        var dot = name.IndexOf('.');
        if (dot > 0)
            foreach (var m in Matching(nodes, n => n.Name is "machine" or "record" && n.Arg(0) == name[..dot]))
                inner.AddRange(Matching(nodes[m].Children, c => Is(c, name[(dot + 1)..])).Select(c => (m, c)));
        var found = top.Select(i => nodes[i]).Concat(inner.Select(x => nodes[x.Machine].Children[x.Child])).ToList();
        var what = kind == null ? $"'{name}'" : $"{kind} '{name}'";
        if (found.Count == 0) throw new EditException($"{edit.Name}: the model has no {what}");
        if (found.Count > 1) throw new EditException($"{edit.Name}: {what} is more than one thing ({string.Join(", ", found.Select(f => $"{f.Name} in line {f.Line}"))}); say which with kind=\"{found[0].Name}\"");
        var result = nodes.ToList();
        if (top.Count == 1) Put(result, top[0], change(found[0]));
        else
        {
            var (m, c) = inner[0];
            var children = nodes[m].Children.ToList();
            Put(children, c, change(found[0]));
            result[m] = nodes[m] with { Children = children };
        }
        return result;
    }

    private static List<int> Matching(IReadOnlyList<KdlNode> nodes, Func<KdlNode, bool> match) =>
        [.. Enumerable.Range(0, nodes.Count).Where(i => match(nodes[i]))];

    /// <summary>
    /// The one child the edit names: <c>"move" from="Open"</c>, <c>"effect" instance="p"</c>, <c>"set" "count"</c>, <c>"requires"</c>.
    /// The new value a change gives with <c>to=</c> finds nothing, and neither does a text's <c>from=</c>: that one is compared after.
    /// </summary>
    private static int Child(KdlNode node, string named, KdlNode edit)
    {
        var name = edit.Arg(1) ?? throw new EditException($"{edit.Name} \"{named}\" takes the name of a child in quotes next");
        var wantedArgs = edit.Args.Skip(2).ToList();
        var wantedProps = edit.Props.Where(p => p.Key != "kind" && !(p.Key is "from" && TextAt(name) >= 0) && !(edit.Name == "change" && p.Key == "to")).ToList();
        var found = Matching(node.Children, c =>
            // A list (roles) is named whole: by its first entry, an edit would take the others with it.
            c.Name == name && (name is "roles" or "no-route" or "control" && wantedArgs.Count > 0 ? c.Args.Count == wantedArgs.Count : c.Args.Count >= wantedArgs.Count) && wantedArgs.Select((a, i) => Same(a, c.Args[i])).All(x => x)
            && wantedProps.All(p => c.Props.TryGetValue(p.Key, out var v) && Same(p.Value, v)));
        if (TextAt(name) is >= 0 and var text && edit.Props.TryGetValue("from", out var old) && found.Count > 1)
            found = [.. found.Where(i => node.Children[i].Args.Count > text && SameText(node.Children[i].Args[text], old))];
        var what = string.Concat(wantedArgs.Select(a => $" \"{a}\"")) + string.Concat(wantedProps.Select(p => $" {p.Key}=\"{Text(p.Value)}\""));
        if (found.Count == 0)
        {
            var there = node.Children.Where(c => c.Name == name).Select(KdlWriter.Line).ToList();
            throw new EditException($"{edit.Name}: {node.Name} '{named}' has no {name}{what}{(there.Count > 0 ? $" (it has {string.Join("; ", there)})" : "")}");
        }
        if (found.Count > 1) throw new EditException($"{edit.Name}: {node.Name} '{named}' has {found.Count} times {name}{what}; name more of its properties");
        return found[0];
    }

    /// <summary>Where a node keeps the text that <c>from=</c> and <c>to=</c> are about, or -1 when it has properties of those names itself, or no text.</summary>
    private static int TextAt(string node) => node switch
    {
        "requires" or "fixture" or "case" => 0,
        "invariant" or "eventually" or "set" or "add" or "let" => 1,
        _ => -1,
    };

    private static KdlNode? OnNode(KdlNode node, KdlNode edit)
    {
        var text = TextAt(node.Name);
        var direct = edit.Args.Count == 1;
        if (direct && edit.Props.Keys.FirstOrDefault(k => k != "kind" && !(text >= 0 && k is "from" or "to")) is { } odd)
            throw new EditException($"{edit.Name}: {node.Name} '{edit.Arg(0)}' is found by its name; {odd}= has no meaning here (new properties go in the block)");
        if (text >= 0 && edit.Props.TryGetValue("from", out var old))
        {
            var now = node.Args.Count > text ? node.Args[text] : null;
            if (!SameText(now, old)) throw new EditException($"{edit.Name}: the model now says \"{Text(now)}\" in line {node.Line}, not \"{Text(old)}\"");
        }
        switch (edit.Name)
        {
            case "remove":
                if (edit.Children.Count > 0) throw new EditException("remove takes no block");
                if (direct && edit.Props.ContainsKey("to")) throw new EditException("remove takes no to=");
                return null;
            case "add":
                if (edit.Children.Count == 0) throw new EditException("add takes a block with what it adds");
                if (direct && edit.Props.Keys.Any(k => k != "kind")) throw new EditException("add takes no from= or to=");
                if (node.Name is not ("machine" or "record" or "state" or "action" or "move" or "param" or "case" or "else" or "instance")) throw new EditException($"add: a {node.Name} holds no nodes");
                if (node.Name == "state" && edit.Children.FirstOrDefault(c => c.Name is not ("supports" or "unsupported")) is { } foreign) throw new EditException($"add: a state holds only supports and unsupported, not '{foreign.Name}'");
                if (node.Name == "param" && edit.Children.FirstOrDefault(c => c.Name != "choice") is { } other) throw new EditException($"add: a param holds only choice, not '{other.Name}'");
                return node with { Children = Added(node.Children, edit.Children, $"{node.Name} '{edit.Arg(0)}'") };
            default:
                return Changed(node, edit, text);
        }
    }

    /// <summary>The nodes with the new ones after them, a case before the others. One that is there already would add nothing, and the edit would have aged.</summary>
    private static List<KdlNode> Added(IReadOnlyList<KdlNode> nodes, IReadOnlyList<KdlNode> more, string where)
    {
        var all = nodes.ToList();
        var added = 0;
        foreach (var c in more)
        {
            if (all.Any(n => Equal(n, c))) throw new EditException($"add: {where} already has {KdlWriter.Line(c)}");
            if (c.Name == "effect" && all.FirstOrDefault(n => n.Name == "effect" && new[] { "instance", "machine", "from" }.All(p => n.Prop(p) == c.Prop(p))) is { } effect)
                throw new EditException($"add: {where} already has {KdlWriter.Line(effect)}; change it");
            // Cases are tried in order, and one after the others would seldom get its turn: what a variant adds is tried first.
            if (c.Name == "case" && all.FindIndex(n => n.Name is "case" or "else") is >= 0 and var first) all.Insert(first + added++, c);
            else all.Add(c);
        }
        return all;
    }

    private static bool Equal(KdlNode a, KdlNode b) =>
        a.Name == b.Name && a.Args.SequenceEqual(b.Args) && SameProps(a.Name, a.Props, b.Props)
        && a.Children.Count == b.Children.Count && a.Children.Zip(b.Children).All(x => Equal(x.First, x.Second));

    /// <summary>The same properties to the loader: for a flag, false and absent are one.</summary>
    private static bool SameProps(string kind, IReadOnlyDictionary<string, object?> a, IReadOnlyDictionary<string, object?> b) =>
        a.Keys.Union(b.Keys).All(p =>
        {
            var (x, y) = (a.GetValueOrDefault(p), b.GetValueOrDefault(p));
            return (kind, p) is ("state", "initial" or "terminal" or "unborn") or ("action", "creates" or "environment" or "follows" or "fault") or ("requires", "bound" or "waits")
                ? (x is true) == (y is true)
                : Equals(x, y);
        });

    private static KdlNode Changed(KdlNode node, KdlNode edit, int text)
    {
        var args = node.Args.ToList();
        var props = new Dictionary<string, object?>(node.Props, StringComparer.Ordinal);
        if (edit.Props.TryGetValue("to", out var to))
        {
            if (text < 0)
            {
                if (node.Name is not ("move" or "effect")) throw new EditException($"change: a {node.Name} has no to=; new properties go in the block");
                props["to"] = to;
            }
            else
            {
                if (!edit.Props.ContainsKey("from")) throw new EditException("change needs from=\"...\" too, the text as the model has it, so a model that changes is noticed");
                args[text] = to;
            }
        }
        else if (text >= 0 && edit.Props.ContainsKey("from") && edit.Children.Count == 0) throw new EditException("change needs to=\"...\"");
        foreach (var c in edit.Children)
        {
            if (c.Args.Count != 1 || c.Props.Count > 0 || c.Children.Count > 0)
                throw new EditException($"a change's block holds properties and their new values, one a line (terminal #true); '{c.Name}' is not one. Children are added with add");
            if (c.Name != "description" && !(Properties.TryGetValue(node.Name, out var known) && known.Contains(c.Name)))
                throw new EditException($"change: {(node.Name[0] is 'a' or 'e' or 'i' ? "an" : "a")} {node.Name} has no property '{c.Name}'{(known is { Length: > 0 } ? $" (it has {string.Join(", ", known)})" : "")}");
            // #null takes a property away: a node without it is not a node that has it false.
            if (c.Args[0] is null) props.Remove(c.Name);
            else props[c.Name] = c.Args[0];
        }
        if (args.SequenceEqual(node.Args) && SameProps(node.Name, props, node.Props)) throw new EditException($"change: it changes nothing ({KdlWriter.Line(node)})");
        return node with { Args = args, Props = props };
    }

    private static bool Same(object? a, object? b) => Equals(a, b) || Text(a) == Text(b);

    /// <summary>Two texts of an expression that differ in white space only are the same text.</summary>
    private static bool SameText(object? a, object? b) => Squeezed(a) == Squeezed(b);

    private static string Squeezed(object? v) => string.Join(' ', Text(v).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Text(object? v) => Convert.ToString(v, CultureInfo.InvariantCulture) ?? "";
}
