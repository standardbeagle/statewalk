using Statewalk.Driver;
using Statewalk.Kdl;
using Statewalk.Model;

namespace Statewalk.Binders;

/// <summary>
/// One way into the product (its domain code, its API, its page): the driver to start, the actions it performs and the
/// machines it observes. A binder never asserts: the model says what must hold, wherever it is checked.
/// </summary>
public sealed record BinderDef(string Name, string Driver, string? Adapter, IReadOnlyList<string> Performs, IReadOnlyList<string> Observes)
{
    /// <summary>What its steps and looks need and give (<c>bind</c>).</summary>
    public IReadOnlyList<NodeBind> Binds { get; init; } = [];

    /// <summary>For a configuration, the binders it is made of, in order; empty for a binder with a driver of its own.</summary>
    public IReadOnlyList<PartUse> Parts { get; init; } = [];

    /// <summary>The <see cref="Level"/> it says it is at (<c>level=</c>); null when its name has to tell (<see cref="BinderFile.AtLevel"/>).</summary>
    public string? Level { get; init; }

    public bool IsConfiguration => Parts.Count > 0;

    /// <summary>Of everything that decides what a run of it shows; the order names stand in does not.</summary>
    public string Digest => Evidence.Sha(System.Text.Json.JsonSerializer.Serialize<string[][]>([[Driver], [Adapter ?? ""], [.. Performs.Order(StringComparer.Ordinal)], [.. Observes.Order(StringComparer.Ordinal)],
        .. Binds.Select(b => (string[])[b.Of, .. b.Needs, "gives", .. b.Gives]), .. Parts.Select(p => (string[])[p.Binder.Digest, .. p.Only])]));

    public IEnumerable<NodeBind> BindsOf(string node) => IsConfiguration ? Parts.SelectMany(p => p.Binder.BindsOf(node)) : Binds.Where(b => b.Of == node);

    public bool HasBinds => Binds.Count > 0 || Parts.Any(p => p.Binder.HasBinds);

    /// <summary>What a step needs and gives here: as the binder that serves it says.</summary>
    public NodeBind? BindOf(ActionDef a) => IsConfiguration ? Parts.FirstOrDefault(p => p.Serves(a))?.Binder.BindOf(a) : Binds.FirstOrDefault(b => b.Of == $"{a.Machine}.{a.Name}") ?? Binds.FirstOrDefault(b => b.About(a));

    /// <summary>The same for looking at a machine.</summary>
    public NodeBind? BindOf(string machine) => IsConfiguration ? Parts.FirstOrDefault(p => p.Binder.CanObserve(machine))?.Binder.BindOf(machine) : Binds.FirstOrDefault(b => b.Of == machine);

    /// <summary>The configuration of these parts. Its adapter is its own name: which moves have a surface is each part's to say (<see cref="Narrow"/>).</summary>
    public static BinderDef Of(string name, IReadOnlyList<PartUse> parts, Model.Model model) =>
        new(name, "", name, [.. model.Actions.Concat(model.BrowserSteps).Where(a => parts.Any(p => p.Serves(a))).Select(a => $"{a.Machine}.{a.Name}")], [.. model.Machines.Select(m => m.Name).Where(m => parts.Any(p => p.Binder.CanObserve(m)))]) { Parts = parts };

    /// <summary>A driver for it: its own command, or the drivers of its parts as one.</summary>
    public IDriver Start(Model.Model model, Func<string, string, IDriver> command) =>
        IsConfiguration || HasBinds ? new ConfiguredDriver(IsConfiguration ? this : Of(Name, [new PartUse(this, [])], model), model, b => command(b.Driver, b.Name)) : command(Driver, Name);

    /// <summary>A browser step is for who works the page (<see cref="Model.Level.Ui"/>), whatever the others name.</summary>
    public bool CanPerform(ActionDef a) => !a.Follows && (a.Browser == null || IsConfiguration || (Level ?? Name) == Statewalk.Model.Level.Ui) && Performs.Any(p => Names(p, a));

    public bool CanObserve(string machine) => Observes.Contains(machine);

    /// <summary>The model with only the actions this binder performs, and those nobody does because they follow: what it can reach, plan and be asked.</summary>
    public Model.Model Narrow(Model.Model model) => model with
    {
        Whole = model.Whole,
        Machines = [.. model.Machines.Select(m => m with { Actions = [.. m.Actions.Where(a => a.Follows || CanPerform(a)).Select(Surfaced)], BrowserSteps = [.. m.BrowserSteps.Where(CanPerform)] })],
    };

    /// <summary>In a configuration a move has a surface when the part that serves the action has one for it.</summary>
    private ActionDef Surfaced(ActionDef a) => Parts.FirstOrDefault(p => p.Serves(a)) is { } part && a.Moves.Any(m => m.Surface != null)
        ? a with { Moves = [.. a.Moves.Select(m => m with { Surface = m.HasSurface(part.Binder.Adapter) ? null : [] })] }
        : a;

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

    /// <summary>Who of the product's people may play an actor, by actor.</summary>
    public IReadOnlyList<(string Actor, IReadOnlyList<string> Players)> Casts { get; init; } = [];

    /// <summary>The rows of data every scenario runs with.</summary>
    public IReadOnlyList<System.Text.Json.Nodes.JsonObject> Rows { get; init; } = [];

    /// <summary>The levels the model names, lowest first, and who is at each; empty for a model that names none.</summary>
    public IReadOnlyList<(string Level, BinderDef Binder)> Levels { get; init; } = [];

    /// <summary>Which level a binder is, of those the model names; null when it is none of them.</summary>
    public string? LevelOf(BinderDef b) => Levels.FirstOrDefault(l => l.Binder.Name == b.Name).Level;

    /// <summary>The binders a model with levels has no use for: at none of them, and part of nothing that is.</summary>
    public IEnumerable<BinderDef> BesideTheLevels => Levels.Count == 0 ? [] : Binders.Where(b => LevelOf(b) == null && !Levels.Any(l => l.Binder.Parts.Any(p => p.Binder.Name == b.Name)));

    /// <summary>Who says that it is at that level or, when nobody does, who is called like it.</summary>
    private static BinderDef? AtLevel(IReadOnlyList<BinderDef> binders, string level) => binders.FirstOrDefault(b => b.Level == level) ?? binders.FirstOrDefault(b => b.Level == null && b.Name == level);

    /// <summary>
    /// What is placed apart: each level alone when the model names levels. Otherwise the binders that are nobody's part, cheapest first, and
    /// each configuration alone. What one level or configuration showed says nothing about another.
    /// </summary>
    public IReadOnlyList<BinderFile> Groups
    {
        get
        {
            if (Levels.Count > 0) return [.. Levels.Select(l => Alone(l.Binder))];
            var plain = Binders.Where(b => !b.IsConfiguration && !Binders.Any(c => c.Parts.Any(p => p.Binder.Name == b.Name))).ToList();
            return [.. plain.Count == 0 ? [] : new[] { this with { Binders = plain } }, .. Binders.Where(b => b.IsConfiguration).Select(Alone)];
        }
    }

    /// <summary>Of everything here that decides what a run of the binder shows: its own, and who plays whom with which rows.</summary>
    public string DigestOf(BinderDef b) => Casts.Count == 0 && Rows.Count == 0 ? b.Digest
        : Evidence.Sha(System.Text.Json.JsonSerializer.Serialize<string[][]>([[b.Digest], .. Casts.Select(c => (string[])[c.Actor, .. c.Players]), [.. Rows.Select(r => r.ToJsonString())]]));

    private BinderFile Alone(BinderDef b) => this with { Binders = [b], Rules = [] };

    public BinderFile GroupOf(BinderDef b) => Groups.FirstOrDefault(g => g.Binders.Contains(b)) ?? Alone(b);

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
        var configurations = new List<KdlNode>();
        var casts = new List<(string Actor, IReadOnlyList<string> Players)>();
        var rows = new List<System.Text.Json.Nodes.JsonObject>();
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
                case "configuration":
                    configurations.Add(n);
                    break;
                case "cast":
                    if (n.Args.Count < 2 || n.Props.Count > 0 || n.Children.Count > 0) Problem(n, "a cast names an actor and who of the product's people play it: cast \"approver\" \"colleague\" \"lead\"");
                    else if (model.Actor(n.StringArgs().First()) == null) Problem(n, $"cast: the model has no actor '{n.StringArgs().First()}'");
                    else if (casts.Any(c => c.Actor == n.StringArgs().First())) Problem(n, $"cast: '{n.StringArgs().First()}' is cast twice");
                    else casts.Add((n.StringArgs().First(), [.. n.StringArgs().Skip(1).Distinct()]));
                    break;
                case "data":
                    rows.AddRange(Passes.ReadRows(n, file, Problem));
                    break;
                case "place":
                    if (ReadRule(n, Problem) is { } r) rules.Add((n, r));
                    if (n.Prop("code") is { } code && model.Actions.All(a => a.RefusalCodes.All(c => c.Code != code)))
                        Problem(n, $"place: no action of the model names the refusal code '{code}'");
                    break;
                default:
                    Problem(n, $"unknown node '{n.Name}' (expected binder, configuration, cast, data or place)");
                    break;
            }
        }
        if (binders.Count == 0 && problems.Count == 0) problems.Add($"{file}: the file declares no binder");
        foreach (var n in configurations)
            if (ReadConfiguration(n, model, [.. binders.Where(b => !b.IsConfiguration)], Problem) is { } made)
            {
                if (binders.Any(x => x.Name == made.Name)) Problem(n, $"'{made.Name}' is declared twice");
                else binders.Add(made);
            }
        foreach (var n in nodes.Where(n => n.Name == "binder" && n.Children.All(c => c.Name != "performs")))
            if (!binders.Any(c => c.Parts.Any(p => p.Binder.Name == n.Arg(0)))) Problem(n, $"binder '{n.Arg(0)}' says no action it performs");
        foreach (var (n, r) in rules)
            if (binders.FirstOrDefault(b => b.Name == r.At) is not { } at) Problem(n, $"place: at names '{r.At}', which is no binder of this file");
            else if (at.IsConfiguration || binders.Any(b => b.Parts.Any(p => p.Binder.Name == r.At)))
                Problem(n, $"place: at names '{r.At}', {(at.IsConfiguration ? "a configuration" : "which is part of a configuration")}: each configuration answers for all it can reach, so nothing is placed at one");
        foreach (var n in nodes.Where(n => n.Name is "binder" or "configuration" && n.Prop("level") is { } l && nodes.First(x => x.Prop("level") == l) != n))
            Problem(n, $"level '{n.Prop("level")}' has a binder already ('{nodes.First(x => x.Prop("level") == n.Prop("level")).Arg(0)}'): join the two in a configuration, and give that the level");
        var levels = new List<(string, BinderDef)>();
        foreach (var level in model.Levels)
            if (AtLevel(binders, level) is { } at) levels.Add((level, at));
            // Said when nothing else is wrong: a binder that could not be read may be the one.
            else if (problems.Count == 0) problems.Add($"{file}: the model has to run at level '{level}', and no binder is at it: call one \"{level}\", or give it level=\"{level}\"");
        if (model.Levels.Count > 0)
            foreach (var (n, _) in rules) Problem(n, "place: the model names its levels, and each level checks all it can reach, so nothing is placed at one");
        if (problems.Count > 0) throw new ModelException(problems);
        return new BinderFile(binders, [.. rules.Select(r => r.Rule)]) { Casts = casts, Rows = rows, Levels = levels };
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

    private static string? LevelNamed(KdlNode n, Action<KdlNode, string> problem)
    {
        if (n.Props.ContainsKey("level") && !Level.All.Contains(n.Prop("level"))) problem(n, $"{n.Name}: '{n.Prop("level")}' is no level (expected {string.Join(", ", Level.All)})");
        return n.Prop("level");
    }

    private static BinderDef? ReadBinder(KdlNode n, Model.Model model, Action<KdlNode, string> problem)
    {
        KnownProps(n, problem, "driver", "adapter", "level");
        var level = LevelNamed(n, problem);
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
        var binds = new List<NodeBind>();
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
                        else if (model.Actions.Concat(model.BrowserSteps).Any(a => BinderDef.Names(p, a))) performs.Add(p);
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
                case "bind":
                    if (ReadBind(c, model, name, problem) is not { } bind) break;
                    if (binds.Any(b => b.Of == bind.Of)) problem(c, $"binder '{name}' binds '{bind.Of}' twice");
                    else binds.Add(bind);
                    break;
                default:
                    problem(c, $"unknown node '{c.Name}' in binder '{name}' (expected performs, observes or bind)");
                    break;
            }
        }
        if (n.Children.All(c => c.Name != "observes")) problem(n, $"binder '{name}' says no machine it observes");
        var made = new BinderDef(name, driver, n.Prop("adapter"), performs, observes) { Binds = binds, Level = level };
        foreach (var b in binds.Where(b => b.Of != NodeBind.Reset && !observes.Contains(b.Of) && !model.Actions.Any(a => b.About(a) && made.CanPerform(a))))
            problem(n, $"binder '{name}' binds '{b.Of}', which it neither performs nor observes");
        return made;
    }

    private static NodeBind? ReadBind(KdlNode n, Model.Model model, string binder, Action<KdlNode, string> problem)
    {
        KnownProps(n, problem);
        OnlyName(n, problem);
        if (n.Arg(0) is not { Length: > 0 } of)
        {
            problem(n, "a bind needs what it is about: bind \"Week.create\" { needs \"actor.session\"; gives \"self.id\" }");
            return null;
        }
        var actions = model.Actions.Where(a => !a.Follows && BinderDef.Names(of, a)).ToList();
        var machine = model.Machines.Any(m => m.Name == of) ? of : null;
        if (actions.Count == 0 && machine == null && of != NodeBind.Reset)
        {
            problem(n, $"binder '{binder}' binds '{of}', which names no action and no machine of the model, and is not reset");
            return null;
        }
        var (needs, gives) = (new List<string>(), new List<string>());
        foreach (var c in n.Children)
        {
            if (c.Name is not ("needs" or "gives") || c.Args.Count == 0 || c.Props.Count > 0 || c.Children.Count > 0) problem(c, $"bind '{of}': it holds needs and gives, each with names such as \"self.id\", not '{KdlWriter.Line(c)}'");
            else if (c.Name == "gives" && machine != null) problem(c, $"bind '{of}': looking gives nothing: what was seen is compared with the model and goes nowhere else");
            else if (c.Name == "needs" && of == NodeBind.Reset) problem(c, "bind 'reset': nothing comes before a reset that it could need");
            else
                foreach (var name in c.StringArgs())
                    if (Handed.Wrong(name, model, actions, machine) is { } wrong) problem(c, $"bind '{of}': '{name}' {wrong}");
                    else (c.Name == "needs" ? needs : gives).Add(name);
        }
        return new NodeBind(of, needs, gives);
    }

    /// <summary><c>configuration "server" { use "browser" "Week.approve"; use "api"; }</c>: the first that serves a step gets it.</summary>
    private static BinderDef? ReadConfiguration(KdlNode n, Model.Model model, IReadOnlyList<BinderDef> binders, Action<KdlNode, string> problem)
    {
        KnownProps(n, problem, "level");
        var level = LevelNamed(n, problem);
        OnlyName(n, problem);
        if (n.Arg(0) is not { Length: > 0 } name || n.Children.Count == 0)
        {
            problem(n, "a configuration needs a name and the binders it uses: configuration \"server\" { use \"api\" }");
            return null;
        }
        if (!name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) problem(n, $"configuration '{name}': a name is letters, digits, - and _");
        var parts = new List<PartUse>();
        foreach (var c in n.Children)
        {
            var args = c.StringArgs().ToList();
            if (c.Name != "use" || args.Count == 0 || c.Props.Count > 0 || c.Children.Count > 0) problem(c, $"configuration '{name}': it holds use \"binder\" and the actions it serves there, if not all, not '{KdlWriter.Line(c)}'");
            else if (binders.FirstOrDefault(b => b.Name == args[0]) is not { } binder) problem(c, $"configuration '{name}' uses '{args[0]}', which is no binder of this file");
            else if (parts.Any(p => p.Binder == binder)) problem(c, $"configuration '{name}' uses '{args[0]}' twice");
            else if (args.Skip(1).FirstOrDefault(p => !model.Actions.Concat(model.BrowserSteps).Any(a => BinderDef.Names(p, a) && binder.CanPerform(a))) is { } odd) problem(c, $"configuration '{name}': binder '{args[0]}' performs no '{odd}'");
            else if (args.Skip(1).FirstOrDefault(p => model.Actions.Concat(model.BrowserSteps).Where(a => BinderDef.Names(p, a) && binder.CanPerform(a)).All(a => parts.Any(x => x.Serves(a)))) is { } late)
                problem(c, $"configuration '{name}': '{late}' never gets to binder '{args[0]}', since a binder before it serves that; put this use first");
            else parts.Add(new PartUse(binder, [.. args.Skip(1)]));
        }
        if (parts.Count == 0) return null;
        var made = BinderDef.Of(name, parts, model) with { Level = level };
        if (made.Performs.Count == 0) problem(n, $"configuration '{name}': none of its binders performs anything");
        return made;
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
        if (Obligation.KindNamed(text) is not { } kind || kind == ObligationKind.Pair)
        {
            problem(n, $"place: '{text}' is no kind of obligation that is placed ({string.Join(", ", Obligation.KindNames.Where(k => k != Obligation.KindNames[(int)ObligationKind.Pair]))})");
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
