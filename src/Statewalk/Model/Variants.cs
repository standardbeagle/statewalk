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
        if (expect.Length == 0) Bad(n, $"it needs expect=\"...\": the invariant that must break, or {VariantDef.Deadlock}");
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
            return [.. nodes, .. edit.Children];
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
            foreach (var m in Matching(nodes, n => n.Name == "machine" && n.Arg(0) == name[..dot]))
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
            c.Name == name && c.Args.Count >= wantedArgs.Count && wantedArgs.Select((a, i) => Same(a, c.Args[i])).All(x => x)
            && wantedProps.All(p => c.Props.TryGetValue(p.Key, out var v) && Same(p.Value, v)));
        if (TextAt(name) is >= 0 and var text && edit.Props.TryGetValue("from", out var old) && found.Count > 1)
            found = [.. found.Where(i => node.Children[i].Args.Count > text && SameText(node.Children[i].Args[text], old))];
        var what = string.Concat(wantedArgs.Select(a => $" \"{a}\"")) + string.Concat(wantedProps.Select(p => $" {p.Key}=\"{Text(p.Value)}\""));
        if (found.Count == 0) throw new EditException($"{edit.Name}: {node.Name} '{named}' has no {name}{what}");
        if (found.Count > 1) throw new EditException($"{edit.Name}: {node.Name} '{named}' has {found.Count} times {name}{what}; name more of its properties");
        return found[0];
    }

    /// <summary>Where a node keeps the text that <c>from=</c> and <c>to=</c> are about, or -1 when it has properties of those names itself, or no text.</summary>
    private static int TextAt(string node) => node switch
    {
        "requires" or "fixture" => 0,
        "invariant" or "set" or "add" => 1,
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
                return node with { Children = [.. node.Children, .. edit.Children] };
            default:
                return Changed(node, edit, text);
        }
    }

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
            // #null takes a property away: a node without it is not a node that has it false.
            if (c.Args[0] is null) props.Remove(c.Name);
            else props[c.Name] = c.Args[0];
        }
        var same = args.SequenceEqual(node.Args) && props.Count == node.Props.Count && props.All(p => node.Props.TryGetValue(p.Key, out var v) && Equals(v, p.Value));
        if (same) throw new EditException($"change: it changes nothing ({KdlWriter.Line(node)})");
        return node with { Args = args, Props = props };
    }

    private static bool Same(object? a, object? b) => Equals(a, b) || Text(a) == Text(b);

    /// <summary>Two texts of an expression that differ in white space only are the same text.</summary>
    private static bool SameText(object? a, object? b) => Squeezed(a) == Squeezed(b);

    private static string Squeezed(object? v) => string.Join(' ', Text(v).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Text(object? v) => Convert.ToString(v, CultureInfo.InvariantCulture) ?? "";
}
