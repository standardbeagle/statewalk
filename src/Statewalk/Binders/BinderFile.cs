using Statewalk.Kdl;
using Statewalk.Model;

namespace Statewalk.Binders;

/// <summary>
/// One way into the product (its domain code, its API, its page): the driver to start, the actions it performs and the
/// machines it observes. A binder never asserts: the model says what must hold, wherever it is checked.
/// </summary>
public sealed record BinderDef(string Name, string Driver, string? Adapter, IReadOnlyList<string> Performs, IReadOnlyList<string> Observes)
{
    /// <summary>Of everything that decides what a run of it shows; the order names stand in does not.</summary>
    public string Digest => Evidence.Sha(System.Text.Json.JsonSerializer.Serialize<string[][]>([[Driver], [Adapter ?? ""], [.. Performs.Order(StringComparer.Ordinal)], [.. Observes.Order(StringComparer.Ordinal)]]));

    public bool CanPerform(ActionDef a) => !a.Follows && Performs.Any(p => Names(p, a));

    public bool CanObserve(string machine) => Observes.Contains(machine);

    /// <summary>The model with only the actions this binder performs, and those nobody does because they follow: what it can reach, plan and be asked.</summary>
    public Model.Model Narrow(Model.Model model) => model with
    {
        Machines = [.. model.Machines.Select(m => m with { Actions = [.. m.Actions.Where(a => a.Follows || CanPerform(a))] })],
    };

    internal static bool Names(string pattern, ActionDef a) => pattern == $"{a.Machine}.{a.Name}" || pattern == $"{a.Machine}.*";
}

/// <summary><c>place "refusal" reason="role" at="api"</c>: these obligations start at that binder, not at the first that can check them.</summary>
public sealed record PlaceRule(ObligationKind Kind, string? Reason, string? Code, string At)
{
    public bool Matches(Obligation o) => o.Kind == Kind && (Reason == null || Reason == o.Reason) && (Code == null || Code == o.Code);

    public override string ToString() =>
        $"place \"{Obligation.KindNames[(int)Kind]}\"{(Reason == null ? "" : $" reason=\"{Reason}\"")}{(Code == null ? "" : $" code=\"{Code}\"")} at=\"{At}\"";
}

/// <summary>The binders of a model, cheapest first (<c>binders.kdl</c>).</summary>
public sealed record BinderFile(IReadOnlyList<BinderDef> Binders, IReadOnlyList<PlaceRule> Rules)
{
    private static readonly string[] Reasons = ["state", "guard", "role"];

    public static BinderFile Load(string path, Model.Model model) => Parse(File.ReadAllText(path), path, model);

    /// <summary>Reads the file and holds every name in it to the model, so a binder cannot fall behind a renamed action unseen.</summary>
    public static BinderFile Parse(string text, string file, Model.Model model)
    {
        IReadOnlyList<KdlNode> nodes;
        try
        {
            nodes = KdlParser.Parse(text, file);
        }
        catch (KdlException e)
        {
            throw new ModelException([e.Message]);
        }
        var problems = new List<string>();
        var binders = new List<BinderDef>();
        var rules = new List<(KdlNode Node, PlaceRule Rule)>();
        void Problem(KdlNode n, string message) => problems.Add($"{file}:{n.Line}: {message}");
        foreach (var n in nodes)
        {
            switch (n.Name)
            {
                case "binder":
                    if (ReadBinder(n, model, Problem) is not { } b) break;
                    if (binders.Any(x => x.Name == b.Name)) Problem(n, $"binder '{b.Name}' is declared twice");
                    else binders.Add(b);
                    break;
                case "place":
                    if (ReadRule(n, Problem) is { } r) rules.Add((n, r));
                    if (n.Prop("code") is { } code && model.Actions.All(a => a.RefusalCodes.All(c => c.Code != code)))
                        Problem(n, $"place: no action of the model names the refusal code '{code}'");
                    break;
                default:
                    Problem(n, $"unknown node '{n.Name}' (expected binder or place)");
                    break;
            }
        }
        if (binders.Count == 0 && problems.Count == 0) problems.Add($"{file}: the file declares no binder");
        foreach (var (n, r) in rules)
            if (binders.All(b => b.Name != r.At)) Problem(n, $"place: at names '{r.At}', which is no binder of this file");
        if (problems.Count > 0) throw new ModelException(problems);
        return new BinderFile(binders, [.. rules.Select(r => r.Rule)]);
    }

    private static void KnownProps(KdlNode n, Action<KdlNode, string> problem, params string[] known)
    {
        foreach (var k in n.Props.Keys.Where(k => !known.Contains(k)))
            problem(n, $"unknown property '{k}' of {n.Name} (expected {string.Join(", ", known)})");
    }

    /// <summary>One plain name and nothing more: a word that would be passed over is a word somebody meant.</summary>
    private static void OnlyName(KdlNode n, Action<KdlNode, string> problem)
    {
        if (n.Args.Count > 1) problem(n, $"{n.Name} takes one name, and has {n.Args.Count}: {string.Join(", ", n.StringArgs().Select(a => $"'{a}'"))}");
    }

    private static BinderDef? ReadBinder(KdlNode n, Model.Model model, Action<KdlNode, string> problem)
    {
        KnownProps(n, problem, "driver", "adapter");
        OnlyName(n, problem);
        if (n.Arg(0) is not { Length: > 0 } name || n.Prop("driver") is not { Length: > 0 } driver)
        {
            problem(n, "a binder needs a name and driver=\"<command>\"");
            return null;
        }
        // The name becomes a file name (binder-NAME.feature).
        if (!name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) problem(n, $"binder '{name}': a name is letters, digits, - and _");
        var performs = new List<string>();
        var observes = new List<string>();
        foreach (var c in n.Children)
        {
            if (c.Name is "performs" or "observes")
            {
                if (c.Args.Count == 0) problem(c, $"binder '{name}': {c.Name} names nothing");
                if (c.Props.Count > 0 || c.Children.Count > 0) problem(c, $"binder '{name}': {c.Name} takes names only");
            }
            switch (c.Name)
            {
                case "performs":
                    foreach (var p in c.StringArgs())
                    {
                        if (model.Actions.Any(a => a.Follows && p == $"{a.Machine}.{a.Name}"))
                            problem(c, $"binder '{name}' performs '{p}', which nobody does: it follows by itself (follows=#true)");
                        else if (model.Actions.Any(a => BinderDef.Names(p, a))) performs.Add(p);
                        else problem(c, $"binder '{name}' performs '{p}', which names no action of the model (Machine.action or Machine.*)");
                    }
                    break;
                case "observes":
                    foreach (var m in c.StringArgs())
                    {
                        if (model.Machines.Any(x => x.Name == m)) observes.Add(m);
                        else problem(c, $"binder '{name}' observes '{m}', which is no machine of the model");
                    }
                    break;
                default:
                    problem(c, $"unknown node '{c.Name}' in binder '{name}' (expected performs or observes)");
                    break;
            }
        }
        if (n.Children.All(c => c.Name != "performs")) problem(n, $"binder '{name}' says no action it performs");
        if (n.Children.All(c => c.Name != "observes")) problem(n, $"binder '{name}' says no machine it observes");
        return new BinderDef(name, driver, n.Prop("adapter"), performs, observes);
    }

    private static PlaceRule? ReadRule(KdlNode n, Action<KdlNode, string> problem)
    {
        KnownProps(n, problem, "reason", "code", "at");
        OnlyName(n, problem);
        if (n.Children.Count > 0) problem(n, "place takes no block");
        if (n.Prop("at") is not { } at || n.Arg(0) is not { } text)
        {
            problem(n, "place needs a kind and at=\"<binder>\": place \"refusal\" reason=\"role\" at=\"api\"");
            return null;
        }
        if (Obligation.KindNamed(text) is not { } kind)
        {
            problem(n, $"place: '{text}' is no kind of obligation ({string.Join(", ", Obligation.KindNames)})");
            return null;
        }
        var reason = n.Prop("reason");
        var code = n.Prop("code");
        if ((reason ?? code) != null && kind != ObligationKind.Refusal) problem(n, "place: only a refusal has a reason or a code");
        else if (reason == "param") problem(n, "place: a value outside its domain is an obligation of its own kind: place \"param\" at=...");
        else if (reason != null && !Reasons.Contains(reason)) problem(n, $"place: '{reason}' is no reason of a refusal ({string.Join(", ", Reasons)})");
        return new PlaceRule(kind, reason, code, at);
    }
}
