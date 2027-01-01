using Statewalk.Kdl;

namespace Statewalk.Model;

/// <summary>Marks an action as a browser step (<c>browser="reload"</c>): which one and, for the two that send, the action it sends (<c>of="place"</c>).</summary>
public sealed record BrowserStep(string Step, string? Of)
{
    /// <summary>It promises the state and the fields its move keeps, and nothing else: what a state supports. A sending step promises all that the model says.</summary>
    public bool IsOfState => Of == null;
}

/// <summary>
/// What a screen supports of the browser it runs in (docs/design/browser-steps.md): a state says which steps it <c>supports</c> and which fields
/// they keep, an action that it <c>sends</c> something. Both are written out as ordinary actions that carry the mark <see cref="BrowserStep"/>.
/// The model keeps those apart from its own (<see cref="MachineDef.BrowserSteps"/>), so nothing that explores or refuses actions meets them.
/// </summary>
public static class BrowserSteps
{
    public const string Twice = "twice", AgainAfterBack = "again-after-back";

    /// <summary>The steps a state can support. The names are fixed: one driver performs them for every app.</summary>
    public static readonly IReadOnlyList<string> OfStates = ["reload", "back", "forward", "second-tab", "idle", "click-away"];

    /// <summary>The steps every sending action has, unless it names them <c>unsupported</c>: <c>place-twice</c>, <c>place-again-after-back</c>.</summary>
    public static readonly IReadOnlyList<string> OfSends = [Twice, AgainAfterBack];

    /// <summary>What the coverage and the placement call a step: once for each state that supports it, or once for each sending action.</summary>
    public static string KeyOf(ActionDef step, string state) => $"{step.Machine}.{step.Name}{(step.Browser!.IsOfState ? $" in {state}" : "")}";

    /// <summary>A step back to an action has to come right after it: anywhere else there is nothing to go back to.</summary>
    internal static bool IsOutOfPlace(ActionDef action, string instance, ActionDef? last, string? lastInstance) =>
        action.Browser is { Step: AgainAfterBack } b && (last?.Name != b.Of || last?.Machine != action.Machine || lastInstance != instance);

    /// <summary>The model states something about the browser.</summary>
    public static bool Declares(Model model) =>
        model.Machines.Any(m => m.BrowserSteps.Count > 0 || m.States.Any(s => s.SaysSupport) || m.Actions.Any(a => a.Sends != null));

    /// <summary>The states that neither support a step nor say that they do not, as <c>Machine.State</c>.</summary>
    public static IReadOnlyList<string> SilentStates(Model model) =>
        [.. model.Machines.Where(m => m.Actions.Count > 0).SelectMany(m => m.States.Where(s => !s.Unborn && !s.SaysSupport).Select(s => $"{m.Name}.{s.Name}"))];

    /// <summary>The actions somebody performs that do not say whether they send something, as <c>Machine.action</c>.</summary>
    public static IReadOnlyList<string> SilentActions(Model model) =>
        [.. model.Actions.Where(a => a.Sends == null && !a.Environment && !a.Follows && !a.Fault).Select(a => $"{a.Machine}.{a.Name}")];

    /// <summary>
    /// The nodes with every declaration written out as an action at the end of its machine; the same nodes when there is none. What is written out
    /// already is left as it stands, so the result can be read again.
    /// </summary>
    internal static IReadOnlyList<KdlNode> Expand(IReadOnlyList<KdlNode> nodes, string file)
    {
        static bool Says(KdlNode c) => c.Name == "state" && c.Children.Any(x => x.Name is "supports" or "unsupported") || c.Name == "action" && (c.Props.ContainsKey("sends") || c.Children.Any(x => x.Name == "unsupported"));
        if (!nodes.Any(n => n.Name == "machine" && n.Children.Any(Says))) return nodes;
        var problems = new List<string>();
        var follows = nodes.Any(n => n.Children.Any(c => c.Name == "action" && c.Flag("follows")));
        var expanded = nodes.Select(n => n.Name == "machine" ? Expand(n, follows, (at, message) => problems.Add($"{at.File ?? file}:{at.Line}: {message}")) : n).ToList();
        return problems.Count > 0 ? throw new ModelException(problems) : expanded;
    }

    private static KdlNode Expand(KdlNode machine, bool follows, Action<KdlNode, string> problem)
    {
        var steps = new Dictionary<string, List<(KdlNode At, KdlNode Move)>>(StringComparer.Ordinal);
        var fields = machine.Children.Where(c => c.Name == "field").Select(c => c.Arg(0)).ToHashSet();
        foreach (var state in machine.Children.Where(c => c.Name == "state" && c.Arg(0) != null))
            OfState(state, fields, problem, (step, at, move) =>
            {
                if (!steps.TryGetValue(step, out var moves)) steps[step] = moves = [];
                moves.Add((at, move));
            });
        var children = machine.Children.ToList();
        foreach (var step in OfStates.Where(steps.ContainsKey))
        {
            var moves = steps[step];
            var there = children.FindIndex(c => c.Name == "action" && c.Arg(0) == step);
            if (there >= 0 && !children[there].Props.ContainsKey("browser"))
                problem(moves[0].At, $"supports \"{step}\": machine '{machine.Arg(0)}' has an action of that name in line {children[there].Line}, and the driver could not tell the two apart; rename the action");
            else if (there < 0)
                children.Add(new KdlNode("action", [step], new Dictionary<string, object?> { ["browser"] = step }, [.. moves.Select(m => m.Move)], moves[0].At.Line) { File = machine.File });
            else
                children[there] = children[there] with { Children = [.. children[there].Children, .. moves.Select(m => m.Move).Where(m => children[there].Children.All(c => c.Prop("from") != m.Prop("from")))] };
        }
        foreach (var action in machine.Children.Where(c => c.Name == "action" && c.Arg(0) != null))
            foreach (var made in OfAction(action, machine, follows, problem))
            {
                var there = children.FirstOrDefault(c => c.Name == "action" && c.Arg(0) == made.Arg(0));
                if (there == null) children.Add(made);
                else if (!there.Props.ContainsKey("browser")) problem(action, $"action '{action.Arg(0)}' sends, which makes a browser step '{made.Arg(0)}', and machine '{machine.Arg(0)}' has an action of that name in line {there.Line}; rename it");
            }
        return machine with { Children = children };
    }

    private static void OfState(KdlNode state, IReadOnlySet<string?> fields, Action<KdlNode, string> problem, Action<string, KdlNode, KdlNode> supports)
    {
        var name = state.Arg(0)!;
        var said = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in state.Children)
        {
            var where = $"state '{name}': {c.Name}";
            if (c.Name is not ("supports" or "unsupported"))
            {
                problem(c, $"unknown node '{c.Name}' in state '{name}' (expected supports or unsupported)");
                continue;
            }
            if (state.Flag("unborn")) problem(c, $"{where}: an unborn state is no screen");
            Named(c, where, OfStates, said, problem);
            foreach (var p in c.Props.Keys.Where(p => p != (c.Name == "supports" ? "keeps" : "reason"))) problem(c, $"{where}: unknown property '{p}' (expected {(c.Name == "supports" ? "keeps" : "reason")})");
            if (c.Name == "unsupported") continue;
            foreach (var f in Words(c.Prop("keeps")).Where(f => !fields.Contains(f))) problem(c, $"{where}: keeps '{f}', which is no field of the machine");
            foreach (var step in c.StringArgs().Where(OfStates.Contains))
            {
                var props = new Dictionary<string, object?> { ["from"] = name, ["to"] = name };
                if (c.Prop("keeps") is { } keeps) props["keeps"] = keeps;
                supports(step, c, new KdlNode("move", [], props, [], c.Line) { File = c.File });
            }
        }
    }

    private static IEnumerable<KdlNode> OfAction(KdlNode action, KdlNode machine, bool follows, Action<KdlNode, string> problem)
    {
        var name = action.Arg(0)!;
        var not = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in action.Children.Where(c => c.Name == "unsupported"))
        {
            var where = $"action '{name}': unsupported";
            if (!action.Flag("sends")) problem(c, $"{where}: only an action that sends (sends=#true) has steps to leave out");
            if (string.IsNullOrWhiteSpace(c.Prop("reason"))) problem(c, $"{where}: an action that sends is pressed twice and sent again unless there is a reason=\"...\" not to");
            foreach (var p in c.Props.Keys.Where(p => p != "reason")) problem(c, $"{where}: unknown property '{p}' (expected reason)");
            Named(c, where, OfSends, not, problem);
        }
        if (!action.Props.TryGetValue("sends", out var sends)) yield break;
        if (sends is not bool) problem(action, $"action '{name}': sends= is #true or #false");
        if (sends is not true) yield break;
        if (new[] { "environment", "follows", "fault", "browser" }.FirstOrDefault(action.Props.ContainsKey) is { } odd && action.Props[odd] is not false)
        {
            problem(action, $"action '{name}': nobody presses it ({odd}=), so sends= has no meaning");
            yield break;
        }
        // Left out: what says that it sends, and what only the model checker reads.
        if (!not.Contains(Twice))
            yield return action with { Args = [$"{name}-{Twice}"], Props = Marked(Twice, action.Flag("creates")), Children = [.. action.Children.Where(c => c.Name != "unsupported")] };
        if (!not.Contains(AgainAfterBack))
            yield return action with
            {
                Args = [$"{name}-{AgainAfterBack}"],
                Props = Marked(AgainAfterBack, false),
                Children = [.. action.Children.Where(c => c.Name is "roles" or "param"), .. EndsOf(action, machine, follows).Select(s => new KdlNode("move", [], new Dictionary<string, object?> { ["from"] = s, ["to"] = s }, [], action.Line) { File = action.File })],
            };

        Dictionary<string, object?> Marked(string step, bool creates)
        {
            var props = new Dictionary<string, object?> { ["browser"] = step, ["of"] = name };
            if (creates) props["creates"] = true;
            return props;
        }
    }

    /// <summary>The states the action can leave its instance in. Where something else decides that (a view, what follows, a case that stays), it is any state.</summary>
    private static IEnumerable<string> EndsOf(KdlNode action, KdlNode machine, bool follows)
    {
        var states = machine.Children.Where(c => c.Name == "state").ToList();
        var ways = action.Children.Where(c => c.Name is "move" or "case" or "else").ToList();
        return follows || ways.Count == 0 || ways.Any(w => w.Prop("to") == null) || states.Any(s => s.Props.ContainsKey("when"))
            ? states.Where(s => !s.Flag("unborn")).Select(s => s.Arg(0)).OfType<string>()
            : ways.Select(w => w.Prop("to")!).Distinct();
    }

    private static void Named(KdlNode c, string where, IReadOnlyList<string> known, HashSet<string> said, Action<KdlNode, string> problem)
    {
        if (c.Args.Count == 0) problem(c, $"{where} takes the names of the steps ({string.Join(", ", known)})");
        if (c.Children.Count > 0) problem(c, $"{where} takes no block");
        foreach (var step in c.StringArgs())
            if (!known.Contains(step)) problem(c, $"{where}: '{step}' is no step {(known == OfStates ? "a state can support" : "of an action that sends")} (expected {string.Join(", ", known)})");
            else if (!said.Add(step)) problem(c, $"{where}: '{step}' is named twice");
    }

    internal static IReadOnlyList<string> Words(string? text) => (text ?? "").Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The mark on an action that is read, which a file can also hold written out (<c>expand</c>).</summary>
    internal static BrowserStep? Read(KdlNode action, Action<KdlNode, string> problem)
    {
        if (action.Prop("browser") is not { } step) return null;
        var of = action.Prop("of");
        if (!(OfStates.Contains(step) && of == null && action.Arg(0) == step || OfSends.Contains(step) && of != null && action.Arg(0) == $"{of}-{step}"))
            problem(action, $"action '{action.Arg(0)}': a browser step is called as its step is (action \"reload\" browser=\"reload\") or, for one that sends, after its action (action \"place-twice\" browser=\"twice\" of=\"place\")");
        return new BrowserStep(step, of);
    }

    /// <summary>What only a browser step has to be, beside what every action has to.</summary>
    internal static void Validate(MachineDef m, ActionDef a, string where, List<string> problems)
    {
        if (a.Browser is not { } b) return;
        if (b.Of != null && m.Actions.All(x => x.Name != b.Of)) problems.Add($"{where}: of='{b.Of}', which is no action of the machine");
        if (a.Environment || a.Follows || a.Fault) problems.Add($"{where}: a browser step is somebody's, so environment=, follows= and fault= have no meaning");
        if (b.Step == Twice) return;
        if (a.Cases.Count > 0 || a.AllDataOps.Any() || a.AllEffects.Any() || a.Requires != null) problems.Add($"{where}: this browser step changes nothing, so it has only moves that stay where they are");
        foreach (var mv in a.Moves)
        {
            if (mv.From != mv.To) problems.Add($"{where}: move from '{mv.From}' to '{mv.To}', but this browser step ends where it started");
            foreach (var f in mv.Keeps.Where(f => m.Field(f) == null)) problems.Add($"{where}: keeps '{f}', which is no field of the machine");
        }
    }
}
