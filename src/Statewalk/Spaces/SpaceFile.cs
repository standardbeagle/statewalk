using System.Globalization;
using Statewalk.Kdl;
using Statewalk.Model;

namespace Statewalk.Spaces;

/// <summary>What is known about a state space (docs/design/state-spaces.md). A project claims one per space; nothing ever changes it.</summary>
public enum EvidenceKind
{
    /// <summary>Every reachable state, move and refusal was driven.</summary>
    Complete,
    /// <summary>Chosen moves, pairs and refusals were driven, and the rest is named.</summary>
    Partial,
    /// <summary>Seeded random walks were driven.</summary>
    Fuzzed,
    /// <summary>The rules hold in the model for every value and every length of path. About the model.</summary>
    Proved,
    /// <summary>A design was checked. Never a test of the application.</summary>
    Concept,
}

/// <summary>One step of the driven model that a scout's step stands for. <paramref name="With"/> has its parameters, where <c>{n}</c> is the scout's own.</summary>
public sealed record MappedDo(string Action, string? On, string? With);

/// <summary>Where a partial space takes its paths from, and how the scout's steps and instances are called in the driven model.</summary>
/// <param name="Steps">By <c>Machine.action</c> of the scout; an empty list is a step of the scout's own, for which nothing is sent.</param>
public sealed record ScoutDef(string Space, IReadOnlyDictionary<string, IReadOnlyList<MappedDo>> Steps, IReadOnlyDictionary<string, string> Instances);

public sealed record SpaceDef(string Name, string ModelPath, EvidenceKind Evidence, string Covers, int Line)
{
    public const int DefaultWalkRequests = 5000;

    public string? Driver { get; init; }

    /// <summary>No scenario starts once this many requests were sent; null for no such limit.</summary>
    public int? Requests { get; init; }

    public double? Minutes { get; init; }

    public ulong Seed { get; init; } = 1;

    /// <summary>How long a walk is.</summary>
    public int Steps { get; init; } = 30;

    public ScoutDef? Scout { get; init; }

    /// <summary>The percentage of a scouted space's budget that goes to walks outside the scout's choice.</summary>
    public int Fuzz { get; init; } = 25;

    public string Word => Evidence.ToString().ToLowerInvariant();
}

/// <summary>A rule that spans spaces: its expression is the invariant of the same name in the model of its home.</summary>
/// <param name="Same">States the home does not tell apart: <c>Machine.State</c> of a spanned space, and the home's state for it.</param>
public sealed record RuleDef(string Name, string? Home, IReadOnlyList<string> Spans, IReadOnlyDictionary<string, string> Same, int Line);

/// <summary>The state spaces of a project and the rules that span them (<c>spaces.kdl</c>).</summary>
public sealed record SpaceFile(string Path, IReadOnlyList<SpaceDef> Spaces, IReadOnlyList<RuleDef> Rules)
{
    public SpaceDef? Space(string name) => Spaces.FirstOrDefault(s => s.Name == name);

    public static SpaceFile Load(string path) => Parse(File.ReadAllText(path), path);

    /// <summary>Reads the file and collects every problem. That a rule has no home is a finding about the project, not a problem of the file: <see cref="SpanningRules"/> reports it.</summary>
    public static SpaceFile Parse(string text, string path)
    {
        IReadOnlyList<KdlNode> nodes;
        try
        {
            nodes = KdlParser.Parse(text, path);
        }
        catch (KdlException e)
        {
            throw new ModelException([e.Message]);
        }
        var problems = new List<string>();
        void P(KdlNode n, string what) => problems.Add($"{path}:{n.Line}: {what}");
        void Only(KdlNode n, string[] props, string[] children)
        {
            foreach (var p in n.Props.Keys.Where(p => !props.Contains(p))) P(n, $"{n.Name} has no property '{p}'");
            foreach (var c in n.Children.Where(c => !children.Contains(c.Name))) P(c, $"'{c.Name}' does not belong in {n.Name}");
        }
        T? Whole<T>(KdlNode n, string key, long least, long most) where T : struct, IConvertible
        {
            if (n.Prop(key) is not { } value) return null;
            if (long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var v) && v >= least && v <= most) return (T)Convert.ChangeType(v, typeof(T), CultureInfo.InvariantCulture);
            P(n, $"{key}= takes a whole number from {least} to {most}");
            return null;
        }
        ScoutDef? Scout(KdlNode n)
        {
            if (n.Arg(0) is not { Length: > 0 } of)
            {
                P(n, "scout names the concept space its paths come from");
                return null;
            }
            Only(n, [], ["step", "instance"]);
            var steps = new Dictionary<string, IReadOnlyList<MappedDo>>(StringComparer.Ordinal);
            var instances = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var c in n.Children)
                if (c.Name == "instance")
                {
                    if (c.Arg(0) is not { } from || c.Arg(1) is not { } to || !instances.TryAdd(from, to)) P(c, "instance takes the scout's instance and the driven model's, each of the scout's once");
                }
                else if (c.Name == "step")
                {
                    Only(c, [], ["do"]);
                    foreach (var d in c.Children) Only(d, ["on", "with"], []);
                    if (c.Children.Any(d => d.Arg(0) is null)) P(c, "do names a step of the driven model: do \"Machine.action\"");
                    else if (c.Arg(0) is not { } step || !steps.TryAdd(step, [.. c.Children.Select(d => new MappedDo(d.Arg(0)!, d.Prop("on"), d.Prop("with")))])) P(c, "step names a step of the scout, \"Machine.action\", once");
                }
            return new ScoutDef(of, steps, instances);
        }

        var folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!;
        var spaces = new List<SpaceDef>();
        var rules = new List<RuleDef>();
        foreach (var n in nodes)
            switch (n.Name)
            {
                case "space":
                    Only(n, ["model", "evidence", "covers", "driver", "requests", "minutes", "seed", "steps", "fuzz"], ["scout"]);
                    var name = n.Arg(0) ?? "";
                    if (name.Length == 0 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) P(n, "a space has a name of letters, digits, - and _");
                    if (spaces.Any(s => s.Name == name)) P(n, $"there are two spaces '{name}'");
                    if (n.Prop("model") is not { Length: > 0 } file) P(n, $"space '{name}' names no model=");
                    else if (!File.Exists(System.IO.Path.Combine(folder, file))) P(n, $"space '{name}': no model file '{file}'");
                    if (n.Prop("covers") is not { Length: > 0 }) P(n, $"space '{name}' does not say what it covers=");
                    if (!Enum.TryParse<EvidenceKind>(n.Prop("evidence"), ignoreCase: true, out var kind) || n.Prop("evidence") != kind.ToString().ToLowerInvariant())
                    {
                        P(n, $"space '{name}': evidence= is one of {string.Join(", ", Enum.GetNames<EvidenceKind>().Select(k => k.ToLowerInvariant()))}");
                        continue;
                    }
                    double? minutes = null;
                    if (n.Prop("minutes") is { } m)
                        if (double.TryParse(m, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 && double.IsFinite(v)) minutes = v;
                        else P(n, "minutes= takes a number above 0");
                    var scouts = n.Children.Where(c => c.Name == "scout").ToList();
                    if (scouts.Count > 1) P(scouts[1], "a space has one scout");
                    if (scouts.Count > 0 && kind != EvidenceKind.Partial) P(scouts[0], "what a scout chooses is partial evidence: only a partial space has one");
                    if (n.Props.ContainsKey("fuzz") && scouts.Count == 0) P(n, "fuzz= is the share of a scouted space's budget: there is no scout here");
                    if (kind == EvidenceKind.Concept && n.Prop("driver") != null) P(n, $"space '{name}': a concept is about a design and has no driver");
                    spaces.Add(new SpaceDef(name, System.IO.Path.Combine(folder, n.Prop("model") ?? ""), kind, n.Prop("covers") ?? "", n.Line)
                    {
                        Driver = n.Prop("driver"),
                        Requests = Whole<int>(n, "requests", 1, int.MaxValue),
                        Minutes = minutes,
                        Seed = Whole<ulong>(n, "seed", 0, long.MaxValue) ?? 1,
                        Steps = Whole<int>(n, "steps", 1, 10_000) ?? 30,
                        Fuzz = Whole<int>(n, "fuzz", 1, 99) ?? 25,
                        Scout = scouts.Count == 0 ? null : Scout(scouts[0]),
                    });
                    break;
                case "rule":
                    Only(n, ["home"], ["spans", "state"]);
                    var same = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var c in n.Children.Where(c => c.Name == "state"))
                        if (c.Arg(0) is not { } from || !from.Contains('.') || c.Prop("as") is not { } to || !same.TryAdd(from, to)) P(c, "state takes \"Machine.State\" of a spanned space, once, and as=\"State\" of the home");
                    if (n.Arg(0) is not { Length: > 0 } rule) P(n, "a rule has the name of an invariant of its home");
                    else if (rules.Any(r => r.Name == rule)) P(n, $"there are two rules '{rule}': one rule is declared once");
                    else rules.Add(new RuleDef(rule, n.Prop("home"), [.. n.Children.Where(c => c.Name == "spans").SelectMany(c => c.StringArgs()).Distinct()], same, n.Line));
                    break;
                default:
                    P(n, $"'{n.Name}' is not a node of a spaces file (space, rule)");
                    break;
            }
        foreach (var s in spaces.Where(s => s.Scout != null && spaces.All(x => x.Name != s.Scout.Space || x.Evidence != EvidenceKind.Concept)))
            problems.Add($"{path}:{s.Line}: space '{s.Name}': its scout '{s.Scout!.Space}' is not a concept space of this file");
        foreach (var r in rules)
        {
            if (r.Spans.Count < 2) problems.Add($"{path}:{r.Line}: rule '{r.Name}' spans two spaces or more; an invariant of one space stands in its model");
            foreach (var s in r.Spans.Where(s => spaces.All(x => x.Name != s))) problems.Add($"{path}:{r.Line}: rule '{r.Name}' spans '{s}', which is no space of this file");
        }
        if (spaces.Count == 0 && problems.Count == 0) problems.Add($"{path}: no space is declared");
        if (problems.Count > 0) throw new ModelException(problems);
        return new SpaceFile(path, spaces, rules);
    }
}
