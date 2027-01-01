using System.Globalization;
using Statewalk.Engine;
using Statewalk.Kdl;

namespace Statewalk.Model;

public sealed class ModelException(IReadOnlyList<string> problems) : Exception(string.Join(Environment.NewLine, problems))
{
    public IReadOnlyList<string> Problems { get; } = problems;
}

/// <summary>
/// Reads a model file. Every problem is collected and reported at once (file:line: what is wrong),
/// so an author fixes a model in one pass.
/// </summary>
public static class ModelLoader
{
    public static Model Load(string path, string? variant = null) => Parse(File.ReadAllText(path), path, variant);

    /// <summary>
    /// The model, or with <paramref name="variant"/> that variant of it. Every variant of the file is expanded and validated
    /// either way, so one that no longer fits its model is a problem whenever the model is read.
    /// </summary>
    public static Model Parse(string text, string file = "<model>", string? variant = null)
    {
        var all = ReadNodes(text, file);
        var nodes = all.Where(n => n.Name != "variant").ToList();
        var model = FromNodes(nodes, file);
        var problems = new List<string>();
        void Problem(KdlNode n, string message) => problems.Add($"{file}:{n.Line}: {message}");
        var names = new List<string>();
        var variants = new List<VariantDef>();
        // A variant is there to break a rule. Its edits may take away what a page names, and nobody works on a page of it.
        var withoutPages = nodes.Where(n => n.Name != "page").ToList();
        Model? wanted = null;
        foreach (var n in all.Where(n => n.Name == "variant"))
        {
            if (Variants.Read(n, Problem) is not { } def) continue;
            names.Add(def.Name);
            if (Variants.Apply(withoutPages, n, Problem) is not { } edited) continue;
            Model expanded;
            try
            {
                expanded = FromNodes(Renamed(edited, $"{model.Name}-{def.Name}"), file);
            }
            catch (ModelException e)
            {
                problems.AddRange(e.Problems.Select(p => $"{p} (in variant '{def.Name}')"));
                continue;
            }
            // A rule's name may hold spaces: the whole text is one name when the variant has a rule of that name.
            if (n.Prop("expect") is { } whole && expanded.HasRule(whole)) def = def with { Expect = [whole] };
            if (def.Expect.Contains(VariantDef.Deadlock) && expanded.HasRule(VariantDef.Deadlock))
                Problem(n, $"variant '{def.Name}': expect=\"{VariantDef.Deadlock}\" could mean the rule of that name or a deadlock; rename the rule");
            variants.Add(def);
            foreach (var rule in def.Expect.Where(r => r != VariantDef.Deadlock && !expanded.HasRule(r)))
                Problem(n, $"variant '{def.Name}': expect names '{rule}', which is no invariant and no eventually of it (or {VariantDef.Deadlock})");
            if (def.Name == variant) wanted = expanded;
        }
        Duplicates(names, "variant", problems, file);
        if (problems.Count > 0) throw new ModelException(problems);
        if (variant == null) return model with { Variants = variants };
        return wanted ?? throw new ModelException([$"{file}: the model has no variant '{variant}' ({(variants.Count == 0 ? "it declares none" : "it has " + string.Join(", ", variants.Select(v => v.Name)))})"]);
    }

    /// <summary>The nodes a model or a variant of it is read from, with no variant in them and the browser steps written out: what <c>expand</c> prints.</summary>
    public static IReadOnlyList<KdlNode> Expand(string path, string? variant = null) => ExpandText(File.ReadAllText(path), path, variant);

    public static IReadOnlyList<KdlNode> ExpandText(string text, string path, string? variant = null)
    {
        var model = Parse(text, path, variant);
        var all = ReadNodes(text, path);
        var nodes = all.Where(n => n.Name != "variant").ToList();
        if (variant == null) return BrowserSteps.Expand(nodes, path);
        return BrowserSteps.Expand(Renamed(Variants.Apply([.. nodes.Where(n => n.Name != "page")], all.First(n => n.Name == "variant" && n.Arg(0) == variant), (_, _) => { })!, model.Name), path);
    }

    private static List<KdlNode> Renamed(IReadOnlyList<KdlNode> nodes, string name) =>
        [.. nodes.Select(n => n.Name == "model" ? n with { Args = [name] } : n)];

    private static IReadOnlyList<KdlNode> ReadNodes(string text, string file)
    {
        try
        {
            return [.. KdlParser.Parse(text, file).SelectMany(n => n.Name == "include" ? Included(n, file) : [n])];
        }
        catch (KdlException e)
        {
            throw new ModelException([e.Message]);
        }
    }

    /// <summary>The records of a file that models share (<c>include "notice.kdl"</c>), beside the model's own file. A life is never shared: it is each model's to tell.</summary>
    private static IReadOnlyList<KdlNode> Included(KdlNode n, string file)
    {
        ModelException No(string message) => new([$"{file}:{n.Line}: {message}"]);
        if (n.Arg(0) is not { Length: > 0 } name || n.Args.Count > 1 || n.Props.Count > 0 || n.Children.Count > 0) throw No("an include takes one file: include \"notice.kdl\"");
        if (Path.IsPathRooted(name) || name.Split('/', '\\').Contains("..")) throw No($"include: '{name}' is not beside the model or in a folder there");
        var path = Path.Combine(Path.GetDirectoryName(file) ?? "", name);
        if (!File.Exists(path)) throw No($"include: there is no file '{path}'");
        var nodes = KdlParser.Parse(File.ReadAllText(path), path);
        if (nodes.FirstOrDefault(x => x.Name != "record") is { } other) throw new ModelException([$"{path}:{other.Line}: models share records, so an included file holds only record, not '{other.Name}'"]);
        return [.. nodes.Select(x => x.From(path))];
    }

    private static Model FromNodes(IReadOnlyList<KdlNode> nodes, string file)
    {
        var problems = new List<string>();
        void Problem(KdlNode n, string message) => problems.Add($"{n.File ?? file}:{n.Line}: {message}");
        nodes = BrowserSteps.Expand(nodes, file);

        string? name = null;
        var kind = ModelKind.Application;
        string? fixture = null;
        KdlNode? levels = null;
        var machines = new List<MachineDef>();
        var actors = new List<ActorDef>();
        var invariantNodes = new List<(KdlNode Node, string? Machine)>();
        var eventually = new List<EventuallyDef>();
        var pageNodes = new List<KdlNode>();
        foreach (var n in nodes)
        {
            switch (n.Name)
            {
                case "model":
                    name = n.Arg(0);
                    if (n.Props.ContainsKey("kind"))
                    {
                        if (n.Prop("kind") == "concept") kind = ModelKind.Concept;
                        else if (n.Prop("kind") != "application") Problem(n, $"model: kind '{n.Prop("kind")}' is neither application nor concept");
                    }
                    break;
                case "fixture":
                    fixture = n.Arg(0);
                    break;
                case "levels":
                    if (levels != null) Problem(n, $"levels: the model names its levels already in line {levels.Line}");
                    levels = n;
                    if (n.Args.Count == 0 || n.Props.Count > 0 || n.Children.Count > 0 || n.Args.Any(x => x is not string)) Problem(n, "levels takes the names of the levels the model has to run at: levels \"classes\" \"api\" \"ui\"");
                    foreach (var odd in n.StringArgs().Where(x => !Level.All.Contains(x))) Problem(n, $"levels: '{odd}' is no level (expected {string.Join(", ", Level.All)})");
                    foreach (var twice in n.StringArgs().GroupBy(x => x).Where(g => g.Count() > 1)) Problem(n, $"levels: '{twice.Key}' is named twice");
                    break;
                case "actor":
                    var role = n.Prop("role");
                    if (n.Arg(0) is not { } actorName || role == null) Problem(n, "an actor needs a name and role=\"...\"");
                    else actors.Add(new ActorDef(actorName, role));
                    break;
                case "invariant":
                    invariantNodes.Add((n, null));
                    break;
                case "eventually":
                    if (ReadEventually(n, Problem) is { } rule) eventually.Add(rule);
                    break;
                case "page":
                    pageNodes.Add(n);
                    break;
                case "machine" or "record":
                    machines.Add(ReadMachine(n, Problem, invariantNodes));
                    break;
                default:
                    Problem(n, $"unknown node '{n.Name}' (expected model, fixture, levels, include, machine, record, actor, invariant, eventually, page or variant)");
                    break;
            }
        }
        if (name == null) problems.Add($"{file}: the model needs a name: model \"...\"");
        if (machines.Count == 0) problems.Add($"{file}: the model declares no machine");
        if (levels != null && kind == ModelKind.Concept) Problem(levels, "levels: a concept model is of no application, so it has no levels to run at");

        Duplicates(machines.Select(m => m.Name), "machine", problems, file);
        Duplicates(machines.SelectMany(m => m.Instances).Select(i => i.Name), "instance", problems, file);
        Duplicates(actors.Select(a => a.Name), "actor", problems, file);

        var invariants = new List<InvariantDef>();
        foreach (var (n, machine) in invariantNodes)
        {
            var invName = n.Arg(0);
            var text2 = n.Arg(1);
            if (invName == null || text2 == null)
            {
                Problem(n, "an invariant needs a name and an expression: invariant \"name\" \"expression\"");
                continue;
            }
            try
            {
                invariants.Add(new InvariantDef(invName, text2, ExprParser.Parse(text2), machine));
            }
            catch (ExprException e)
            {
                Problem(n, $"invariant '{invName}': {e.Message}");
            }
        }
        Duplicates(invariants.Select(i => i.Name), "invariant", problems, file);
        var pages = pageNodes.Select(n => ReadPage(n, machines, Problem)).OfType<PageDef>().ToList();
        Duplicates(pages.Select(p => p.Name), "page", problems, file);
        Duplicates(eventually.Select(e => e.Name).Concat(invariants.Select(i => i.Name).Distinct()), "rule", problems, file);

        machines = [.. machines.Select(m => Referring(m, machines, actors, file, problems))];
        var model = new Model(name ?? "", fixture, machines, actors, invariants, file) { Kind = kind, Levels = [.. Level.All.Where(l => levels?.StringArgs().Contains(l) == true)], Eventually = eventually, Pages = pages };
        if (problems.Count == 0) model = new Resolver(model, problems).Run();
        if (problems.Count == 0) Validate(model, problems);
        // An expression over records is written out once for each: what is wrong with it is wrong once.
        if (problems.Count > 0) throw new ModelException([.. problems.Distinct()]);
        return model;
    }

    /// <summary>The machine with the records its references may name, now that every machine is read.</summary>
    private static MachineDef Referring(MachineDef m, IReadOnlyList<MachineDef> machines, IReadOnlyList<ActorDef> actors, string file, List<string> problems)
    {
        var known = m.Fields.Select(f =>
        {
            if (f.Type == "set") return f with { OneOf = Members(f) };
            if (f.Ref == null) return f;
            // Who acts is no record: the field holds a name to compare, and has nothing to read through.
            if (f.Ref == ActionDef.Actor) return f with { Ref = null, NamesActors = true, OneOf = [None, .. actors.Select(a => a.Name)] };
            if (machines.FirstOrDefault(x => x.Name == f.Ref) is not { } of)
            {
                problems.Add($"{file}: field '{m.Name}.{f.Name}' refers to machine '{f.Ref}', which the model does not declare");
                return f;
            }
            if (of.Instances.Any(i => i.Name == None)) problems.Add($"{file}: machine '{f.Ref}' has an instance named '{None}', which is what a reference to nothing says");
            if (machines.Any(x => x.Instances.Any(i => i.Name == f.Name))) problems.Add($"{file}: field '{m.Name}.{f.Name}' is a reference with the name of an instance, so '{f.Name} is ...' could mean either; rename one");
            return f with { OneOf = [None, .. of.Instances.Select(i => i.Name)] };
        }).ToList();
        // What a set may hold: who acts, the records of a machine, or the words themselves.
        IReadOnlyList<string> Members(FieldDef f)
        {
            IReadOnlyList<string> of = f.OneOf is not [var one] ? f.OneOf
                : one == ActionDef.Actor ? [.. actors.Select(a => a.Name)]
                : machines.FirstOrDefault(x => x.Name == one) is { } machine ? [.. machine.Instances.Select(i => i.Name)] : [];
            if (of.Count == 0) problems.Add($"{file}: field '{m.Name}.{f.Name}': set-of= names actor, a machine or two or more words, not '{string.Join(" ", f.OneOf)}'");
            if (of.FirstOrDefault(x => x == None || x.Contains(',')) is { } bad) problems.Add($"{file}: field '{m.Name}.{f.Name}': a set cannot hold '{bad}'; {(bad == None ? "that is the empty set" : "a comma stands between its members")}");
            return of;
        }
        foreach (var f in known.Where(f => f.Type is "choice" or "set" && f.OneOf.Count > 0))
        {
            if (!f.Takes(f.Initial)) problems.Add($"{file}: field '{m.Name}.{f.Name}': initial '{f.Initial}' is none of {string.Join(", ", f.OneOf)}");
            foreach (var i in m.Instances)
                if (i.Initials.TryGetValue(f.Name, out var v) && !f.Takes(v)) problems.Add($"{file}: instance '{i.Name}': set \"{f.Name}\" '{v}', which is none of {string.Join(", ", f.OneOf)}");
        }
        ParamDef Param(ActionDef a, ParamDef p)
        {
            if (p.Ref == null) return p;
            if (p.Ref != ActionDef.Actor && machines.Any(x => x.Instances.Any(i => i.Name == p.Name))) problems.Add($"{file}: action '{m.Name}.{a.Name}': param '{p.Name}' names a record and has the name of an instance, so '{p.Name} is ...' could mean either; rename one");
            if (p.Ref == ActionDef.Actor) return p with { Ref = null, NamesActors = true, Choices = [.. actors.Select(a => a.Name)], Default = p.Default ?? actors.FirstOrDefault()?.Name };
            if (machines.FirstOrDefault(x => x.Name == p.Ref) is { } of) return p with { Choices = [.. of.Instances.Select(i => i.Name)], Default = p.Default ?? of.Instances.FirstOrDefault()?.Name };
            problems.Add($"{file}: action '{m.Name}.{a.Name}': param '{p.Name}' refers to machine '{p.Ref}', which the model does not declare");
            return p;
        }
        List<ActionDef> Read(IReadOnlyList<ActionDef> actions) => [.. actions.Select(a => a.Params.All(p => p.Ref == null) ? a : a with { Params = [.. a.Params.Select(p => Param(a, p))] })];
        return m with { Fields = known, Actions = Read(m.Actions), BrowserSteps = Read(m.BrowserSteps) };
    }

    private const string None = "none";

    /// <summary><c>page "my-order" { starts "Order.Draft"; actions "Order.submit" "Order.cancel"; }</c></summary>
    private static PageDef? ReadPage(KdlNode n, IReadOnlyList<MachineDef> machines, Action<KdlNode, string> problem)
    {
        if (n.Arg(0) is not { Length: > 0 } name || n.Args.Count > 1 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            problem(n, "a page needs a name of letters, digits, - and _: page \"my-order\" { starts \"Order.Draft\"; actions \"Order.submit\"; }");
            return null;
        }
        if (n.Props.Keys.FirstOrDefault(k => k != "description") is { } odd) problem(n, $"page '{name}': unknown property '{odd}' (expected description)");
        var (starts, actions) = (new List<string>(), new List<string>());
        foreach (var c in n.Children)
        {
            if (c.Name is not ("starts" or "actions") || c.Args.Count == 0 || c.Props.Count > 0 || c.Children.Count > 0) problem(c, $"page '{name}': it holds starts with states and actions with actions, not '{KdlWriter.Line(c)}'");
            else if (c.Name == "starts")
                foreach (var s in c.StringArgs())
                    if (machines.Any(m => m.States.Any(x => s == $"{m.Name}.{x.Name}"))) starts.Add(s);
                    else problem(c, $"page '{name}' starts from '{s}', which names no state of the model (Machine.State)");
            else
                foreach (var a in c.StringArgs())
                    if (machines.Any(m => m.Actions.Any(x => !x.Follows && Binders.BinderDef.Names(a, x)))) actions.Add(a);
                    else problem(c, $"page '{name}' has '{a}', which names no action somebody does (Machine.action or Machine.*)");
        }
        foreach (var missing in new[] { "starts", "actions" }.Where(k => n.Children.All(c => c.Name != k))) problem(n, $"page '{name}' names no {missing}");
        return new PageDef(name, starts, actions);
    }

    private static EventuallyDef? ReadEventually(KdlNode n, Action<KdlNode, string> problem)
    {
        if (n.Arg(0) is not { Length: > 0 } name || n.Arg(1) is not { } text || n.Args.Count > 2)
        {
            problem(n, "an eventually needs a name and an expression: eventually \"name\" \"expression\", with within=6 for the most steps it may take");
            return null;
        }
        if (n.Props.Keys.FirstOrDefault(k => k is not ("within" or "description")) is { } odd) problem(n, $"eventually '{name}': unknown property '{odd}' (expected within or description)");
        var within = Long(n, "within", problem);
        if (n.Props.ContainsKey("within") && within is null or < 1)
        {
            problem(n, $"eventually '{name}': within=N is the most steps it may take (1 or more); without it, it has to come true in the end");
            return null;
        }
        try
        {
            return new EventuallyDef(name, text, ExprParser.Parse(text), within);
        }
        catch (ExprException e)
        {
            problem(n, $"eventually '{name}': {e.Message}");
            return null;
        }
    }

    private static IReadOnlyList<string> List(string? text) =>
        text == null ? [] : text.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static long? Long(KdlNode n, string key, Action<KdlNode, string> problem)
    {
        if (!n.Props.TryGetValue(key, out var v) || v == null) return null;
        if (v is long l) return l;
        if (v is string s && long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var p)) return p;
        problem(n, $"{key}= must be a whole number, not '{v}'");
        return null;
    }

    /// <summary>What <c>fair=</c> of a machine or an action says; none without it.</summary>
    private static Fairness ReadFair(KdlNode n, string of, Action<KdlNode, string> problem)
    {
        if (!n.Props.ContainsKey("fair")) return Fairness.None;
        switch (n.Prop("fair"))
        {
            case "weak": return Fairness.Weak;
            case "strong": return Fairness.Strong;
            default:
                problem(n, $"{of}: fair= is \"weak\" (a step that stays possible is taken in the end) or \"strong\" (one that is possible again and again is), not '{n.Props["fair"] ?? "#null"}'");
                return Fairness.None;
        }
    }

    private static MachineDef ReadMachine(KdlNode n, Action<KdlNode, string> problem, List<(KdlNode, string?)> invariantNodes)
    {
        var machineName = n.Arg(0) ?? "";
        if (machineName.Length == 0) problem(n, "a machine needs a name");
        var states = new List<StateDef>();
        var instanceNodes = new List<KdlNode>();
        var actions = new List<ActionDef>();
        var fields = new List<FieldDef>();
        var lets = new List<LetDef>();
        string? initial = null;
        // What only holds data has no life to tell: it is there, and actions of others change it.
        var record = n.Name == "record";
        if (record)
        {
            if (n.Children.FirstOrDefault(c => c.Name is "state" or "action") is { } living) problem(living, $"record '{machineName}' only holds data, so it has no {living.Name}; one with a life is a machine");
            if (machineName.Length > 0 && n.Children.All(c => c.Name != "instance")) instanceNodes.Add(new KdlNode("instance", [char.ToLowerInvariant(machineName[0]) + machineName[1..]], new Dictionary<string, object?>(), [], n.Line) { File = n.File });
            states.Add(new StateDef("There", Terminal: true, Unborn: false, "There", null) { When = new BoolLit(true), WhenText = "true" });
        }
        foreach (var c in n.Children)
        {
            switch (c.Name)
            {
                case "state" or "action" when record:
                    break;
                case "state":
                    var sn = c.Arg(0);
                    if (sn == null)
                    {
                        problem(c, "a state needs a name");
                        break;
                    }
                    if (c.Flag("initial"))
                    {
                        if (initial != null) problem(c, $"machine '{machineName}' marks more than one state initial");
                        initial = sn;
                    }
                    states.Add(new StateDef(sn, c.Flag("terminal"), c.Flag("unborn"), c.Prop("observe-as") ?? sn, c.Prop("description"), c.Prop("observe"))
                    {
                        WhenText = c.Prop("when"),
                        When = c.Prop("when") is { } when ? Condition(when, c, $"state '{sn}'", problem) : null,
                        SaysSupport = c.Children.Any(x => x.Name is "supports" or "unsupported"),
                    });
                    break;
                case "instance":
                    instanceNodes.Add(c);
                    break;
                case "action":
                    actions.Add(ReadAction(c, machineName, problem));
                    break;
                case "field":
                    if (ReadField(c, machineName, problem) is { } f) fields.Add(f);
                    break;
                case "let":
                    if (c.Arg(0) is not { } let || c.Arg(1) is not { } means || c.Args.Count > 2) problem(c, "a let needs a name and an expression: let \"fits\" \"have + units <= 3\"");
                    else
                        try
                        {
                            lets.Add(new LetDef(let, means, ExprParser.ParseAny(means), c.Line));
                        }
                        catch (ExprException e)
                        {
                            problem(c, $"let '{let}': {e.Message}");
                        }
                    break;
                case "invariant":
                    invariantNodes.Add((c, machineName));
                    break;
                default:
                    problem(c, $"unknown node '{c.Name}' in machine '{machineName}' (expected state, field, let, instance, action or invariant)");
                    break;
            }
        }
        var fair = ReadFair(n, $"{n.Name} '{machineName}'", problem);
        if (fair != Fairness.None)
        {
            // What follows has no turn of its own, and a fault is never owed one.
            static bool HasTurn(ActionDef a) => !a.Follows && !a.Fault && a.Browser == null;
            if (!actions.Any(HasTurn)) problem(n, $"{n.Name} '{machineName}': fair= has no meaning, since it has no action that somebody takes and that is no fault");
            actions = [.. actions.Select(a => a.Fair == Fairness.None && HasTurn(a) ? a with { Fair = fair } : a)];
        }
        initial ??= states.FirstOrDefault()?.Name;
        var instances = new List<InstanceDef>();
        foreach (var c in instanceNodes)
        {
            var iname = c.Arg(0);
            if (iname == null)
            {
                problem(c, "an instance needs a name");
                continue;
            }
            var init = c.Prop("initial") ?? initial ?? "";
            if (!states.Any(s => s.Name == init)) problem(c, $"instance '{iname}' starts in '{init}', which machine '{machineName}' does not declare");
            instances.Add(new InstanceDef(iname, machineName, init) { Initials = ReadInitials(c, iname, fields, problem) });
        }
        if (states.Count == 0) problem(n, $"machine '{machineName}' declares no state");
        if (instances.Count == 0) problem(n, $"machine '{machineName}' declares no instance");
        foreach (var dup in states.GroupBy(s => s.Name).Where(g => g.Count() > 1)) problem(n, $"machine '{machineName}' declares state '{dup.Key}' twice");
        foreach (var dup in actions.GroupBy(s => s.Name).Where(g => g.Count() > 1)) problem(n, $"machine '{machineName}' declares action '{dup.Key}' twice");
        foreach (var dup in fields.GroupBy(s => s.Name).Where(g => g.Count() > 1)) problem(n, $"machine '{machineName}' declares field '{dup.Key}' twice");
        foreach (var dup in lets.Select(l => l.Name).Concat(fields.Select(f => f.Name)).GroupBy(s => s).Where(g => g.Count() > 1 && lets.Any(l => l.Name == g.Key))) problem(n, $"machine '{machineName}' declares '{dup.Key}' twice, as a let and as a let or a field");
        // A guard may name the acting instance: self is pA, where pA is an instance of this machine and not one of its states.
        var stateNames = states.Select(st => st.Name).ToHashSet();
        var instanceNames = instances.Select(i => i.Name).ToHashSet();
        Expr? Acting(Expr? e) => e is null ? null : SelfIs.Resolve(e, stateNames.Contains, instanceNames.Contains);
        actions = [.. actions.Select(a => a.Requires is null && a.Cases.Count == 0 ? a : a with { Requires = Acting(a.Requires), Cases = [.. a.Cases.Select(c => c with { When = Acting(c.When) })] })];
        if (states.Any(s => s.When != null))
        {
            foreach (var s in states.Where(s => s.When == null)) problem(n, $"machine '{machineName}': state '{s.Name}' needs when=\"...\", as its other states have: a machine's states are all views of its fields, or none is");
            if (initial != null && states.Any(s => s.Name == initial) && n.Children.Any(c => c.Name == "state" && c.Flag("initial") || c.Name == "instance" && c.Prop("initial") != null))
                problem(n, $"machine '{machineName}': its states are views, so the fields' initial values say where an instance starts, not initial");
        }
        return new MachineDef(machineName, states, instances, [.. actions.Where(a => a.Browser == null)]) { Fields = fields, Lets = lets, BrowserSteps = [.. actions.Where(a => a.Browser != null)] };
    }

    private static Dictionary<string, object> ReadInitials(KdlNode n, string instance, IReadOnlyList<FieldDef> fields, Action<KdlNode, string> problem)
    {
        var values = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var c in n.Children)
        {
            if (c.Name != "set" || c.Arg(0) is not { } name || c.Args.Count != 2 || c.Args[1] is not { } raw)
            {
                problem(c, $"instance '{instance}': it holds the values it starts with, set \"field\" value, not '{KdlWriter.Line(c)}'");
                continue;
            }
            if (fields.FirstOrDefault(f => f.Name == name) is not { } field) problem(c, $"instance '{instance}': its machine has no field '{name}'");
            else if (Values.Parse(field.Type, raw is bool b ? (b ? "true" : "false") : Convert.ToString(raw, CultureInfo.InvariantCulture)) is not { } value) problem(c, $"instance '{instance}': '{raw}' is no value of '{name}', a {field.Type}");
            else if (value is long at && (at < field.Min || at > field.Max)) problem(c, $"instance '{instance}': {name} {at} is outside {field.Min} to {field.Max}");
            else if (!values.TryAdd(name, value)) problem(c, $"instance '{instance}' sets '{name}' twice");
        }
        return values;
    }

    private static Expr? Condition(string text, KdlNode at, string of, Action<KdlNode, string> problem)
    {
        try
        {
            return ExprParser.Parse(text);
        }
        catch (ExprException e)
        {
            problem(at, $"{of}: {e.Message}");
            return null;
        }
    }

    private static FieldDef? ReadField(KdlNode c, string machine, Action<KdlNode, string> problem)
    {
        var name = c.Arg(0);
        if (name == null)
        {
            problem(c, "a field needs a name");
            return null;
        }
        if (c.Prop("ref") is { } of)
        {
            foreach (var p in c.Props.Keys.Where(p => p is not ("ref" or "initial" or "observe" or "description"))) problem(c, $"field '{name}': ref= names the machine it refers to, so {p}= has no meaning beside it");
            return new FieldDef(name, machine, "choice", c.Prop("initial") ?? None, 0, null, c.Prop("observe"), c.Prop("description")) { Ref = of };
        }
        if (List(c.Prop("set-of")) is { Count: > 0 } members)
        {
            foreach (var p in c.Props.Keys.Where(p => p is not ("set-of" or "initial" or "observe" or "description"))) problem(c, $"field '{name}': set-of= names what it may hold, so {p}= has no meaning beside it");
            return new FieldDef(name, machine, "set", Values.Parse("set", c.Prop("initial") ?? None)!, 0, null, c.Prop("observe"), c.Prop("description")) { OneOf = members };
        }
        var oneOf = List(c.Prop("one-of"));
        var type = c.Prop("type") ?? (oneOf.Count > 0 ? "choice" : "string");
        if (type is not ("int" or "minutes" or "string" or "bool") && !(type == "choice" && oneOf.Count > 0))
        {
            problem(c, $"field '{name}' has type '{type}' (expected int, minutes, string or bool, or one-of=\"a b c\", ref=\"Machine\" or set-of=\"Machine\")");
            return null;
        }
        if (oneOf.Count > 0 && type != "choice") problem(c, $"field '{name}': one-of= names the values, so it takes no type=");
        foreach (var dup in oneOf.GroupBy(v => v).Where(g => g.Count() > 1)) problem(c, $"field '{name}': one-of names '{dup.Key}' twice");
        var isInt = type is "int" or "minutes";
        var (min, max) = (Long(c, "min", problem), Long(c, "max", problem));
        if (!isInt && (min != null || max != null)) problem(c, $"field '{name}': min= and max= apply to int and minutes fields only");
        if ((min == null) != (max == null)) problem(c, $"field '{name}': a range needs both min= and max=");
        if (min > max) problem(c, $"field '{name}': min is above max");
        object initial = isInt ? Math.Clamp(0L, min ?? 0, Math.Max(min ?? 0, max ?? 0)) : type switch { "bool" => false, "choice" => oneOf[0], _ => "" };
        if (c.Props.TryGetValue("initial", out var iv) && iv is string quoted && !isInt && Unquoted(quoted) is { } bare)
        {
            // Quotes mark a string inside an expression (set's value, a requires); a field's initial is the value itself,
            // so quotes here would be compared as part of it and every observation would differ by them.
            problem(c, $"field '{name}': initial={Kdl(quoted)} is quoted, so the quotes would be part of the value; write initial={Kdl(bare)}");
        }
        if (type == "bool" && c.Props.TryGetValue("initial", out iv) && iv is bool flag) initial = flag;
        else if (c.Props.TryGetValue("initial", out iv) && iv != null && !(iv is string q && !isInt && Unquoted(q) is not null))
        {
            var parsed = iv is long l ? (isInt ? l : l.ToString(CultureInfo.InvariantCulture)) : Values.Parse(type, iv.ToString());
            if (parsed == null) problem(c, $"field '{name}': initial '{iv}' is not a {type}");
            else initial = parsed;
        }
        var tolerance = Long(c, "tolerance", problem) ?? 0;
        var bound = Long(c, "bound", problem);
        if (initial is long start && (start < min || start > max)) problem(c, $"field '{name}': initial {start} is outside {min} to {max}");
        if (bound != null && min != null) problem(c, $"field '{name}': it has a range, which bound= has no meaning beside");
        if (!isInt && (tolerance != 0 || bound != null)) problem(c, $"field '{name}': tolerance= and bound= apply to int and minutes fields only");
        if (tolerance < 0) problem(c, $"field '{name}': tolerance= cannot be negative");
        return new FieldDef(name, machine, type, initial, tolerance, bound, c.Prop("observe"), c.Prop("description")) { OneOf = oneOf, Min = min, Max = max };
    }

    /// <summary>The text inside a value wholly wrapped in one kind of quote (<c>'inbox'</c>, <c>"inbox"</c>); null otherwise.</summary>
    private static string? Unquoted(string value) =>
        value.Length >= 2 && value[0] is '\'' or '"' && value[^1] == value[0] ? value[1..^1] : null;

    private static string Kdl(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static DataOp? ReadDataOp(KdlNode c, string action, Action<KdlNode, string> problem)
    {
        var target = c.Arg(0);
        if (target == null)
        {
            problem(c, $"action '{action}': {c.Name} needs a field: {c.Name} \"field\" or {c.Name} \"instance.field\"");
            return null;
        }
        var dot = target.IndexOf('.');
        var (inst, field) = dot < 0 ? ((string?)null, target) : (target[..dot], target[(dot + 1)..]);
        if (inst == "self") inst = null;
        Expr? value = null;
        string? valueText = null;
        if (c.Name != "keep")
        {
            var raw = c.Args.Count > 1 ? c.Args[1] : null;
            if (raw == null)
            {
                problem(c, $"action '{action}': {c.Name} {target} needs a value");
                return null;
            }
            valueText = raw is string s ? s : raw is bool b ? (b ? "true" : "false") : Convert.ToString(raw, CultureInfo.InvariantCulture);
            try
            {
                value = raw is long l ? new IntLit(l) : ExprParser.ParseValue(valueText!);
            }
            catch (ExprException e)
            {
                problem(c, $"action '{action}': {c.Name} {target}: {e.Message}");
                return null;
            }
        }
        else if (c.Args.Count > 1) problem(c, $"action '{action}': keep takes no value");
        var cap = Long(c, "cap", problem);
        if (cap != null && c.Name != "add") problem(c, $"action '{action}': cap= applies to add only");
        return new DataOp(c.Name, inst, field, value, valueText, cap, c.Line);
    }

    private static ActionDef ReadAction(KdlNode n, string machine, Action<KdlNode, string> problem)
    {
        var name = n.Arg(0) ?? "";
        if (name.Length == 0) problem(n, "an action needs a name");
        var moves = new List<Move>();
        var roles = new List<string>();
        var effects = new List<Effect>();
        var parameters = new List<ParamDef>();
        var dataOps = new List<DataOp>();
        var reports = new List<ReportDef>();
        var refusals = new List<RefusalDef>();
        var controls = new List<ControlDef>();
        var cases = new List<CaseDef>();
        var changes = new List<ChangeDef>();
        var noRoute = new List<string>();
        Expr? requires = null;
        string? requiresText = null;
        var requiresParts = new List<string>();
        var requiresIsBound = false;
        var requiresWaits = false;
        ClockDef? clock = null;
        foreach (var c in n.Children)
        {
            switch (c.Name)
            {
                case "move":
                    var from = c.Prop("from");
                    var to = c.Prop("to");
                    var moveOps = new List<DataOp>();
                    var moveEffects = new List<Effect>();
                    foreach (var d in c.Children)
                    {
                        if (d.Name is "set" or "add" or "keep")
                        {
                            if (ReadDataOp(d, name, problem) is { } op) moveOps.Add(op);
                        }
                        else if (d.Name == "effect")
                        {
                            if (ReadEffect(d, name, problem) is { } me) moveEffects.Add(me);
                        }
                        else problem(d, $"action '{name}': a move holds only set, add, keep and effect, not '{d.Name}'");
                    }
                    var surface = c.Prop("surface") is { } sf ? List(sf) : null;
                    if (surface is { Count: 0 }) problem(c, $"action '{name}': surface names the adapters that can perform the move (surface=\"api\")");
                    if (from == null || to == null) problem(c, $"action '{name}': a move needs from=\"...\" and to=\"...\"");
                    else moves.Add(new Move(from, to, moveOps) { Effects = moveEffects, Surface = surface, Keeps = BrowserSteps.Words(c.Prop("keeps")) });
                    break;
                case "case" or "else":
                    if (cases.Count > 0 && cases[^1].WhenText == null) problem(c, $"action '{name}': nothing is tried after else");
                    if (ReadCase(c, name, problem) is { } read) cases.Add(read);
                    break;
                case "change":
                    if (ReadChange(c, name, problem) is { } change) changes.Add(change);
                    break;
                case "clock":
                    if (clock != null) problem(c, $"action '{name}': clock is declared twice");
                    clock = new ClockDef(c.Prop("by"), c.Prop("to"));
                    if (clock.By != null && clock.To != null) problem(c, $"action '{name}': a clock moves by=\"P7D\" or to=\"deadline\", not both");
                    break;
                case "roles":
                    roles.AddRange(c.StringArgs());
                    break;
                case "no-route":
                    noRoute.AddRange(c.StringArgs());
                    break;
                case "requires":
                    // Every requires of an action holds: they are one guard, joined with `and`. 1.3.0 kept only the last,
                    // so a guard written in two lines let the action through on states the first excluded.
                    var text = c.Arg(0);
                    if (text == null)
                    {
                        problem(c, $"action '{name}': requires needs an expression");
                        break;
                    }
                    var bound = c.Flag("bound");
                    if (requiresText != null && bound != requiresIsBound)
                    {
                        problem(c, $"action '{name}': its requires are all bound=#true or none is; join them in one requires");
                        break;
                    }
                    var waits = c.Flag("waits");
                    if (requiresText != null && waits != requiresWaits)
                    {
                        problem(c, $"action '{name}': its requires are all waits=#true or none is; join them in one requires");
                        break;
                    }
                    if (bound && waits) problem(c, $"action '{name}': a requires is bound=#true (the model's own limit) or waits=#true (the product waits), not both");
                    requiresIsBound = bound;
                    requiresWaits = waits;
                    requiresParts.Add(text);
                    requiresText = requiresParts.Count == 1 ? text : string.Join(" and ", requiresParts.Select(t => $"({t})"));
                    try
                    {
                        requires = ExprParser.Parse(requiresText);
                    }
                    catch (ExprException e)
                    {
                        problem(c, $"action '{name}': {e.Message}");
                    }
                    break;
                case "effect":
                    if (ReadEffect(c, name, problem) is { } eff) effects.Add(eff);
                    break;
                case "param":
                    var pn = c.Arg(0);
                    if (pn == null)
                    {
                        problem(c, $"action '{name}': a param needs a name");
                        break;
                    }
                    var choices = c.Children.Where(x => x.Name == "choice").Select(x => x.Arg(0) ?? "").Concat(List(c.Prop("one-of"))).ToList();
                    var type = c.Prop("type") ?? (c.Prop("one-of") != null || c.Prop("ref") != null ? "choice" : "string");
                    if (c.Prop("ref") != null && (choices.Count > 0 || c.Prop("type") != null)) problem(c, $"action '{name}': param '{pn}': ref= names the machine whose records are its values, so it takes no type= and no choices");
                    if (c.Prop("one-of") != null && type != "choice") problem(c, $"action '{name}': param '{pn}': one-of= names the values, so it takes no type=");
                    if (type is not ("string" or "int" or "minutes" or "bool" or "choice")) problem(c, $"action '{name}': param '{pn}' has type '{type}' (expected string, int, minutes, bool or choice)");
                    parameters.Add(new ParamDef(pn, type, c.Prop("default") ?? (c.Prop("one-of") != null ? choices.FirstOrDefault() : null), choices, Long(c, "min", problem), Long(c, "max", problem),
                        Long(c, "min-length", problem), Long(c, "max-length", problem), c.Prop("refusal"), c.Prop("description")) { Ref = c.Prop("ref") });
                    break;
                case "report":
                    var rn = c.Arg(0);
                    if (rn == null)
                    {
                        problem(c, $"action '{name}': a report needs a name");
                        break;
                    }
                    var rtype = c.Prop("type") ?? "int";
                    if (rtype is not ("int" or "minutes" or "string")) problem(c, $"action '{name}': report '{rn}' has type '{rtype}' (expected int, minutes or string)");
                    reports.Add(new ReportDef(rn, rtype, Long(c, "min", problem), Long(c, "max", problem), c.Prop("default"), c.Prop("description")));
                    break;
                case "set" or "add" or "keep":
                    if (ReadDataOp(c, name, problem) is { } dop) dataOps.Add(dop);
                    break;
                case "refusal":
                    var code = c.Arg(0);
                    if (code == null)
                    {
                        problem(c, $"action '{name}': a refusal needs its code: refusal \"code\"");
                        break;
                    }
                    var reason = c.Prop("reason");
                    if (reason is not (null or "state" or "guard" or "role" or "param")) problem(c, $"action '{name}': refusal '{code}' has reason '{reason}' (expected state, guard, role or param)");
                    refusals.Add(new RefusalDef(code, List(c.Prop("from")), reason, c.Prop("role"), c.Prop("text"), c.Prop("description"))
                    {
                        WhenText = c.Prop("when"),
                        When = c.Prop("when") is { } told ? Condition(told, c, $"action '{name}': refusal '{code}'", problem) : null,
                    });
                    break;
                case "unsupported":
                    // Read where the browser steps are written out (BrowserSteps.Expand).
                    break;
                case "control":
                    var names = c.StringArgs().ToList();
                    if (names.Count == 0) problem(c, $"action '{name}': a control needs the accessible name of at least one control");
                    else controls.Add(new ControlDef(names, c.Prop("adapter"), List(c.Prop("from")), c.Prop("description")));
                    break;
                default:
                    problem(c, $"unknown node '{c.Name}' in action '{name}' (expected move, case, else, roles, requires, effect, change, param, report, set, add, keep, refusal, control, no-route, clock or unsupported)");
                    break;
            }
        }
        if (moves.Count > 0 && cases.Count > 0) problem(n, $"action '{name}': it has moves or cases, not both; a case can say \"self is Open\" and to \"Closed\"");
        if (moves.Count == 0 && cases.Count == 0)
        {
            if (dataOps.Count == 0 && effects.Count == 0 && changes.Count == 0) problem(n, $"action '{name}' has no move");
            else cases.Add(new CaseDef(null, null, null, [], []));
        }
        return new ActionDef(name, machine, moves, roles, requires, requiresText, effects, parameters, n.Flag("creates"), n.Flag("environment"), n.Prop("description"), requiresIsBound, requiresWaits)
        {
            DataOps = dataOps,
            Cases = cases,
            Changes = changes,
            Reports = reports,
            RefusalCodes = refusals,
            Controls = controls,
            NoRoute = noRoute,
            Clock = clock,
            Follows = n.Flag("follows"),
            Fault = n.Flag("fault"),
            Sends = n.Props.TryGetValue("sends", out var sends) ? sends as bool? : null,
            Browser = BrowserSteps.Read(n, problem),
            Fair = ReadFair(n, $"action '{name}'", problem),
        };
    }

    private static CaseDef? ReadCase(KdlNode c, string action, Action<KdlNode, string> problem)
    {
        var text = c.Arg(0);
        if (c.Name == "case" ? text == null || c.Args.Count > 1 : c.Args.Count > 0)
        {
            problem(c, $"action '{action}': a case needs one condition, case \"looks >= 1\" {{ ... }}, and else takes none");
            return null;
        }
        if (c.Props.Count > 0) problem(c, $"action '{action}': a {c.Name} takes no properties; what it does goes in its block (to, set, add, keep, effect)");
        string? to = null;
        var ops = new List<DataOp>();
        var effects = new List<Effect>();
        var changes = new List<ChangeDef>();
        foreach (var d in c.Children)
        {
            switch (d.Name)
            {
                case "set" or "add" or "keep":
                    if (ReadDataOp(d, action, problem) is { } op) ops.Add(op);
                    break;
                case "effect":
                    if (ReadEffect(d, action, problem) is { } effect) effects.Add(effect);
                    break;
                case "change":
                    if (ReadChange(d, action, problem) is { } change) changes.Add(change);
                    break;
                case "to" when to == null && d.Arg(0) is { } state:
                    to = state;
                    break;
                default:
                    problem(d, $"action '{action}': a {c.Name} holds one to \"State\", and set, add, keep, effect and change, not '{KdlWriter.Line(d)}'");
                    break;
            }
        }
        return new CaseDef(text == null ? null : Condition(text, c, $"action '{action}'", problem) ?? new BoolLit(false), text, to, ops, effects) { Changes = changes };
    }

    private static ChangeDef? ReadChange(KdlNode c, string action, Action<KdlNode, string> problem)
    {
        if (c.Arg(0) is not { } target || c.Args.Count > 1 || c.Children.Count == 0 || c.Props.Keys.Any(k => k != "where"))
        {
            problem(c, $"action '{action}': a change names a reference, change \"item\" {{ ... }}, or a machine and which of its records, change \"Copy\" where=\"of == self\" {{ ... }}, and holds what becomes of them");
            return null;
        }
        string? to = null;
        var ops = new List<DataOp>();
        foreach (var d in c.Children)
        {
            if (d.Name is "set" or "add")
            {
                if (ReadDataOp(d, action, problem) is not { } op) continue;
                if (op.Instance != null) problem(d, $"action '{action}': change \"{target}\" sets fields of the records it names, not '{op.Target}'");
                ops.Add(op);
            }
            else if (d.Name == "to" && to == null && d.Arg(0) is { } state) to = state;
            else problem(d, $"action '{action}': a change holds one to \"State\", and set and add, not '{KdlWriter.Line(d)}'");
        }
        Expr? where = null;
        if (c.Prop("where") is { } text)
            try
            {
                where = ExprParser.ParseWhere(text);
            }
            catch (ExprException e)
            {
                problem(c, $"action '{action}': change \"{target}\": {e.Message}");
                return null;
            }
        return new ChangeDef(target, where, c.Prop("where"), to, ops, c.Line);
    }

    private static Effect? ReadEffect(KdlNode c, string action, Action<KdlNode, string> problem)
    {
        var ef = c.Prop("from");
        var et = c.Prop("to");
        var inst = c.Prop("instance");
        var mach = c.Prop("machine");
        if (c.Children.Count > 0) problem(c, $"action '{action}': an effect holds no data ops; write set/add on the action naming instance.field");
        if (ef == null || et == null || (inst == null) == (mach == null))
        {
            problem(c, $"action '{action}': an effect needs from, to, and exactly one of instance=\"...\" or machine=\"...\"");
            return null;
        }
        return new Effect(inst, mach, ef, et);
    }

    private static void Duplicates(IEnumerable<string> names, string kind, List<string> problems, string file)
    {
        foreach (var g in names.GroupBy(x => x).Where(g => g.Count() > 1)) problems.Add($"{file}: {kind} '{g.Key}' is declared {g.Count()} times");
    }

    /// <summary>What is wrong with a model made from one that was read (a row's starting values), as reading it would tell.</summary>
    internal static IReadOnlyList<string> ProblemsOf(Model model)
    {
        var problems = new List<string>();
        Validate(model, problems);
        return [.. problems.Distinct()];
    }

    private static void Validate(Model model, List<string> problems)
    {
        var file = model.SourceFile;
        var roles = model.Actors.Select(a => a.Role).ToHashSet();
        foreach (var m in model.Machines)
        foreach (var a in m.Actions) ValidateAction(model, m, a, roles, problems);
        // What is wrong with an action is wrong with the browser steps made from it, and is told once.
        if (problems.Count == 0)
            foreach (var m in model.Machines)
            foreach (var a in m.BrowserSteps) ValidateAction(model, m, a, roles, problems);
        foreach (var m in model.Machines)
        foreach (var s in m.States.Where(s => s.When != null))
        {
            var where = $"{file}: state '{m.Name}.{s.Name}'";
            CheckNames(model, s.When!, where, problems, m.Name, null);
            if (s.When!.Names().Any(x => x.Kind != "field" || x.Scope != null)) problems.Add($"{where}: when reads the machine's own fields only");
        }
        foreach (var inv in model.Invariants)
        {
            var where = $"{file}: invariant '{inv.Name}'";
            CheckNames(model, inv.Expr, where, problems, inv.Machine, null);
            if (inv.Expr.Names().Any(x => x.Kind is "param" or "reported" || x.Kind == "self" && inv.Machine == null))
                problems.Add($"{where}: an invariant reads states and fields only, not param., reported. or $instance");
            if (inv.Machine == null && inv.Expr.Names().Any(x => x.Kind == "field" && x.Scope is null or "self"))
                problems.Add($"{where}: a top-level invariant names each field's instance (entryA.minutes); declare it inside a machine to mean every instance");
            if (inv.Machine == null && inv.Expr.Names().Any(x => x.Kind == "instance" && x.Name == "self"))
                problems.Add($"{where}: 'self' means an instance only inside a machine's invariant");
            if (Values.TypeOf(inv.Expr, model, inv.Machine, null) is { } t && t != "bool")
                problems.Add($"{where}: the expression is a {t}, not a rule");
        }
        foreach (var e in model.Eventually)
        {
            var where = $"{file}: eventually '{e.Name}'";
            CheckNames(model, e.Expr, where, problems, null, null);
            var names = e.Expr.Names().ToList();
            if (names.Any(x => x.Kind is "param" or "reported" or "self"))
                problems.Add($"{where}: it reads states and fields only, not param., reported. or $instance");
            if (names.Any(x => x.Kind == "field" && x.Scope is null or "self"))
                problems.Add($"{where}: it names each field's instance (entryA.minutes)");
            if (names.Any(x => x.Kind == "instance" && x.Name == "self"))
                problems.Add($"{where}: 'self' means an instance only inside a machine");
            if (Values.TypeOf(e.Expr, model, null, null) is { } t && t != "bool")
                problems.Add($"{where}: the expression is a {t}, not a rule");
        }
        if (problems.Count > 0) return;
        if (model.Decides)
            foreach (var (inst, at) in model.Instances.Select((inst, i) => (inst, i)).Where(x => !model.Machine(x.inst.Machine).HasState(model.Initial[x.i])))
                problems.Add($"{file}: instance '{inst.Name}' starts in no one state: {Semantics.Unfit(model, model.Initial)!.Value.Rule}");
        if (problems.Count > 0) return;
        foreach (var s in Semantics.Following(model, model.Initial).Select(t => t.Step))
            problems.Add($"{file}: action '{s.Action.Machine}.{s.Action.Name}' follows=#true, but {s.Instance} could take it from the start, before any step it could follow");
    }

    private static void ValidateAction(Model model, MachineDef m, ActionDef a, IReadOnlySet<string> roles, List<string> problems)
    {
        var where = $"{model.SourceFile}: action '{m.Name}.{a.Name}'";
        BrowserSteps.Validate(m, a, where, problems);
        foreach (var mv in a.Moves)
        {
            if (!m.HasState(mv.From)) problems.Add($"{where}: move from '{mv.From}', which the machine does not declare");
            if (!m.HasState(mv.To)) problems.Add($"{where}: move to '{mv.To}', which the machine does not declare");
        }
        foreach (var dup in a.Moves.GroupBy(x => x.From).Where(g => g.Count() > 1))
            problems.Add($"{where}: two moves leave '{dup.Key}', so the action is not deterministic");
        foreach (var r in a.Roles.Where(r => !roles.Contains(r)))
            problems.Add($"{where}: role '{r}' is held by no actor");
        if (a.Fault && a.Fair != Fairness.None) problems.Add($"{where}: fault=#true, and a fault is never owed a turn, so fair= has no meaning");
        if (a.Follows) ValidateFollows(a, where, problems);
        else if (a.Roles.Count == 0 && model.Actors.Count == 0)
            problems.Add($"{where}: the model declares no actor to perform it");
        foreach (var c in a.Cases)
        {
            if (c.To != null && !m.HasState(c.To)) problems.Add($"{where}: {c}: to '{c.To}', which the machine does not declare");
            if (c.To != null && m.IsView) problems.Add($"{where}: {c}: to '{c.To}', but the machine's states are views; set the fields");
            if (c.When != null) ValidateCondition(model, m, a, c.When, $"{where}: {c}", problems);
        }
        if (m.IsView && a.Browser == null && a.Moves.Count > 0) problems.Add($"{where}: it moves, but the machine's states are views; use cases that set the fields");
        foreach (var p in model.DecidingParams(a).Where(p => p.IsInt ? p.Min == null || p.Max == null : p.Type == "string"))
            problems.Add($"{where}: param '{p.Name}' decides what happens, so every value of it is tried: name them with one-of=, or give an int min= and max=");
        foreach (var op in a.AllDataOps.Where(o => o.Value?.Names().Any(n => n.Kind == "reported") == true && model.SlotOf(o.Instance ?? m.Instances.FirstOrDefault()?.Name ?? "", o.Field) is >= 0 and var slot && model.Decides && model.IsFact(slot)))
            problems.Add($"{where} line {op.Line}: {op.Kind} {op.Target}: a guard or a rule depends on this field, so it cannot come from what the driver reports; make it a param");
        if (a.Creates && a.Cases.Count > 0)
        {
            if (!m.States.Any(s => s.Unborn)) problems.Add($"{where}: creates=#true but the machine has no unborn state");
        }
        else if (a.Creates && !a.Moves.Any(mv => m.HasState(mv.From) && m.State(mv.From).Unborn))
            problems.Add($"{where}: creates=#true but no move leaves an unborn state");
        foreach (var e in a.AllEffects)
        {
            MachineDef? target = null;
            if (e.Instance != null)
            {
                var idx = model.IndexOf(e.Instance);
                if (idx < 0) problems.Add($"{where}: effect on unknown instance '{e.Instance}'");
                else target = model.MachineOf(e.Instance);
            }
            else
            {
                target = model.Machines.FirstOrDefault(x => x.Name == e.Machine);
                if (target == null) problems.Add($"{where}: effect on unknown machine '{e.Machine}'");
            }
            if (target != null)
            {
                if (target.IsView) problems.Add($"{where}: effect on '{target.Name}', whose states are views of its fields; set the fields");
                if (e.When == null && !target.HasState(e.From)) problems.Add($"{where}: effect from '{e.From}', which machine '{target.Name}' does not declare");
                if (!target.HasState(e.To)) problems.Add($"{where}: effect to '{e.To}', which machine '{target.Name}' does not declare");
            }
        }
        foreach (var p in a.Params) ValidateParam(p, where, problems);
        foreach (var dup in a.Params.GroupBy(p => p.Name).Where(g => g.Count() > 1)) problems.Add($"{where}: param '{dup.Key}' is declared twice");
        foreach (var r in a.Reports.Where(r => r.Min != null && r.Max != null && r.Min > r.Max)) problems.Add($"{where}: report '{r.Name}' has min above max");
        if (a.Requires != null)
        {
            ValidateCondition(model, m, a, a.Requires, where, problems);
            if (a.Creates && a.Requires.Names().Any(x => x.Kind == "instance" && x.Name == "self"))
                problems.Add($"{where}: requires names self, but a creating action's instance does not exist yet");
        }
        if (a.RequiresWaits && a.Environment)
            problems.Add($"{where}: requires waits=#true, but nobody attempts what the world does, so nobody waits");
        foreach (var rf in a.RefusalCodes.Where(r => a.RequiresWaits && r.Reason == "guard"))
            problems.Add($"{where}: refusal '{rf.Code}' has reason 'guard', but the requires is waits=#true: the product waits there and refuses nothing");
        if (a.Clock != null && !a.Environment)
            problems.Add($"{where}: clock is time passing, so the action must be environment=#true");
        foreach (var mv in a.Moves.Where(mv => mv.Surface != null && a.Environment))
            problems.Add($"{where}: move from '{mv.From}' declares a surface, but an environment action has no adapter surface");
        ValidateDataOps(model, m, a, where, problems);
        foreach (var rf in a.RefusalCodes)
        {
            if (rf.When != null) ValidateCondition(model, m, a, rf.When, $"{where}: refusal '{rf.Code}'", problems);
            foreach (var s in rf.From.Where(s => !m.HasState(s))) problems.Add($"{where}: refusal '{rf.Code}' from '{s}', which the machine does not declare");
            if (rf.Role != null && !roles.Contains(rf.Role)) problems.Add($"{where}: refusal '{rf.Code}' names role '{rf.Role}', which no actor holds");
        }
        foreach (var c in a.Controls)
        foreach (var s in c.From.Where(s => !m.HasState(s)))
            problems.Add($"{where}: control '{string.Join(" → ", c.Names)}' from '{s}', which the machine does not declare");
        foreach (var r in a.NoRoute)
        {
            if (!roles.Contains(r)) problems.Add($"{where}: no-route names role '{r}', which no actor holds");
            else if (a.Roles.Count > 0 && a.Roles.Contains(r)) problems.Add($"{where}: no-route names role '{r}', which the action allows; no-route is for roles the model forbids");
        }
    }

    /// <summary>A guard or a case: it decides before the step, on what is known then.</summary>
    private static void ValidateCondition(Model model, MachineDef m, ActionDef a, Expr e, string where, List<string> problems)
    {
        CheckNames(model, e, where, problems, m.Name, a);
        if (e.Names().Any(x => x.Kind == "reported"))
            problems.Add($"{where}: it reads what the driver reports, which is known only after the step; make it a param");
        foreach (var (_, field, scope) in e.Names().Where(x => x.Kind == "field"))
        {
            var of = scope is null or "self" ? m : model.IndexOf(scope) < 0 ? null : model.MachineOf(scope);
            if (of?.Field(field) is { Tolerance: > 0 }) problems.Add($"{where}: it reads '{field}', which has a tolerance: a value known only roughly decides nothing");
        }
        if (Values.TypeOf(e, model, m.Name, a) is { } t && t != "bool") problems.Add($"{where}: the expression is a {t}, not a condition");
    }

    /// <summary>Nobody performs what follows, so nothing about who asks, with what, or how it is answered applies to it.</summary>
    private static void ValidateFollows(ActionDef a, string where, List<string> problems)
    {
        void No(bool has, string what)
        {
            if (has) problems.Add($"{where}: follows=#true, so nobody performs it, and {what} has no meaning");
        }
        No(a.Roles.Count > 0, "roles");
        No(a.Params.Count > 0, "param");
        No(a.Reports.Count > 0, "report");
        No(a.RefusalCodes.Count > 0, "refusal");
        No(a.Controls.Count > 0, "control");
        No(a.NoRoute.Count > 0, "no-route");
        No(a.Clock != null, "clock");
        No(a.Environment, "environment=#true");
        No(a.Fault, "fault=#true");
        No(a.Fair != Fairness.None, "fair=");
        No(a.Creates, "creates=#true");
        No(a.RequiresWaits, "waits=#true");
        No(a.RequiresIsBound, "bound=#true");
        No(a.Cases.Any(c => c.When == null), "else");
        No(a.Moves.Any(m => m.Surface != null), "surface");
        if (a.Requires == null) problems.Add($"{where}: follows=#true needs a requires: what has to become true for it");
    }

    private static void ValidateParam(ParamDef p, string where, List<string> problems)
    {
        if (p.Type == "choice" && p.Choices.Count == 0) problems.Add($"{where}: param '{p.Name}' is a choice with no choice listed");
        if (p.Default == null) problems.Add($"{where}: param '{p.Name}' needs default=\"...\" so generated scenarios can perform it");
        else if (!Params.InDomain(p, p.Default)) problems.Add($"{where}: param '{p.Name}' has default '{p.Default}' outside its own domain");
        if (!p.IsInt && (p.Min != null || p.Max != null)) problems.Add($"{where}: param '{p.Name}': min= and max= apply to int and minutes params");
        if (p.Type != "string" && (p.MinLength != null || p.MaxLength != null)) problems.Add($"{where}: param '{p.Name}': min-length= and max-length= apply to string params");
        if (p.Min != null && p.Max != null && p.Min > p.Max) problems.Add($"{where}: param '{p.Name}' has min above max");
        if (p.Refusal != null && p.Type is "string" && p.MinLength == null && p.MaxLength == null || p.Refusal != null && p.IsInt && p.Min == null && p.Max == null)
            problems.Add($"{where}: param '{p.Name}' names refusal '{p.Refusal}' but no bound a value could fall outside");
    }

    private static void ValidateDataOps(Model model, MachineDef m, ActionDef a, string where, List<string> problems)
    {
        foreach (var (own, on) in a.Moves.Select(mv => (mv.DataOps, $"on the move from '{mv.From}'")).Concat(a.Cases.Select(c => (c.DataOps, $"in {c}"))))
        {
            foreach (var g in a.DataOps.Concat(own).GroupBy(o => o.Target).Where(g => g.Any(o => o.Kind == "keep") && g.Any(o => o.Kind != "keep")))
                problems.Add($"{where}: '{g.Key}' is both kept and changed {on}");
        }
        foreach (var op in a.AllDataOps)
        {
            var at = $"{where} line {op.Line}: {op.Kind} {op.Target}";
            FieldDef? field;
            if (op.Instance == null) field = m.Field(op.Field);
            else if (model.IndexOf(op.Instance) < 0)
            {
                problems.Add($"{at}: unknown instance '{op.Instance}'");
                continue;
            }
            else field = model.MachineOf(op.Instance).Field(op.Field);
            if (field == null)
            {
                problems.Add($"{at}: no field '{op.Field}' on {(op.Instance == null ? $"machine '{m.Name}'" : $"'{op.Instance}'")}");
                continue;
            }
            if (op.Value == null) continue;
            CheckNames(model, op.Value, at, problems, m.Name, a);
            if (op.When != null) CheckNames(model, op.When, at, problems, m.Name, a);
            var vt = Values.TypeOf(op.Value, model, m.Name, a);
            var ft = field.ValueType;
            if (op.Kind == "add" && field.Type == "set" && op.Cap != null) problems.Add($"{at}: cap= is for an int; a set holds each member once");
            else if (op.Kind == "add" && !field.IsInt && field.Type != "set") problems.Add($"{at}: add needs an int, minutes or set-of field, and '{op.Field}' is a {field.Type}");
            else if (vt != null && vt != ft) problems.Add($"{at}: the value '{op.ValueText}' is a {vt}, and the field is a {ft}");
            if (op.Kind == "add" && field.Type != "set" && op.Cap == null && field.Bound == null && field.Max == null)
                problems.Add($"{at}: the field grows without bound; declare bound= on the field or cap= on the add, so model checking ends");
        }
    }

    private static void CheckNames(Model model, Expr expr, string where, List<string> problems, string? selfMachine, ActionDef? action)
    {
        foreach (var (kind, name, scope) in expr.Names())
        {
            switch (kind)
            {
                case "instance" when name == "self":
                    break;
                case "instance" when model.IndexOf(name) < 0:
                    problems.Add($"{where}: unknown instance '{name}'");
                    break;
                case "state" when scope == "self" && selfMachine != null && !model.Machine(selfMachine).HasState(name):
                    problems.Add($"{where}: machine '{selfMachine}' has no state or instance '{name}'");
                    break;
                case "self-instance" when selfMachine == null:
                    problems.Add($"{where}: 'self' names the acting instance, and only an action's guard has one");
                    break;
                case "self-instance" when model.Machine(selfMachine!).Instances.All(i => i.Name != name):
                    problems.Add($"{where}: machine '{selfMachine}' has no instance '{name}'");
                    break;
                case "state" when scope != null && scope != "self" && model.IndexOf(scope) >= 0 && !model.MachineOf(scope).HasState(name):
                    problems.Add($"{where}: '{scope}' has no state '{name}'");
                    break;
                case "machine" when model.Machines.All(m => m.Name != name):
                    problems.Add($"{where}: unknown machine '{name}'");
                    break;
                case "machine-state" when scope != null && model.Machines.FirstOrDefault(m => m.Name == scope) is { } mm && !mm.HasState(name):
                    problems.Add($"{where}: machine '{scope}' has no state '{name}'");
                    break;
                case "field" when scope == "it":
                    problems.Add($"{where}: no field, let or param is named '{name}' there");
                    break;
                case "field" when scope is null or "self":
                    if (selfMachine != null && model.Machine(selfMachine).Field(name) == null)
                        problems.Add($"{where}: machine '{selfMachine}' has no field '{name}'");
                    break;
                case "field":
                    if (model.IndexOf(scope!) < 0) problems.Add($"{where}: unknown instance '{scope}'");
                    else if (model.MachineOf(scope!).Field(name) == null) problems.Add($"{where}: '{scope}' has no field '{name}'");
                    break;
                case "param" when action is { Follows: false } && name == ActionDef.Actor:
                    break;
                case "param" when action != null && action.Params.All(p => p.Name != name):
                    problems.Add($"{where}: action '{action.Name}' has no param '{name}'");
                    break;
                case "reported" when action != null && action.Reports.All(r => r.Name != name):
                    problems.Add($"{where}: action '{action.Name}' declares no report '{name}'");
                    break;
            }
        }
    }
}
