using System.Text;
using Statewalk.Engine;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;

namespace Statewalk.Spaces;

/// <summary>Scenarios made from attempts. They are text first: what runs is what a file of them says, and <c>run</c> takes it.</summary>
internal static class ScenarioText
{
    public static string Render(string name, IEnumerable<Attempt> attempts, Model.Model model, string? comment = null)
    {
        var sb = new StringBuilder();
        if (comment != null) sb.Append("# ").Append(comment.ReplaceLineEndings(" ")).Append('\n');
        sb.Append("Scenario: ").Append(name.Replace('#', ' ')).Append('\n');
        foreach (var a in attempts)
        {
            var action = a.Step.Action;
            var args = action.Params.Select(p => $"{p.Name}={Params.TextOf(action, p, a.Args)}").ToList();
            sb.Append($"  Do {action.Name} on {a.Step.Instance} as {ActorOf(model, a.Step)}{(args.Count == 0 ? "" : $" with {string.Join(", ", args)}")}\n");
            if (a.Expect == Expected.Refused) sb.Append($"  Expect refused{(a.Code == null ? "" : $" {a.Code}")}\n");
            if (a.Expect == Expected.Waiting) sb.Append("  Expect waiting\n");
        }
        return sb.ToString();
    }

    public static string ActorOf(Model.Model model, Step s) => s.Actor ?? Semantics.ActorsFor(model, s.Action).First().Name;

    public static Scenario Of(string name, IEnumerable<Attempt> attempts, Model.Model model, string file) =>
        ScenarioParser.Parse(Render(name, attempts, model), file).Scenarios[0];

    /// <summary>What a scenario asks for, with the state each attempt is made in. Data the driver reports is not known here.</summary>
    public static IEnumerable<(World At, Attempt Attempt)> Walk(Model.Model model, Scenario s)
    {
        var walk = new ScenarioWalk(model);
        for (var k = 0; k < s.Steps.Count; k++)
            foreach (var a in walk.AttemptsOf(s.Steps[k], k + 1 < s.Steps.Count ? s.Steps[k + 1] : null) ?? [])
            {
                yield return (walk.World, a);
                if (a.Expect == Expected.Done) walk.Take(a.Step, a.Args, null);
            }
    }
}

/// <summary>What scenarios reach in a model: the states, the moves out of them and the refusals in them.</summary>
public sealed class Reach(Model.Model model)
{
    private readonly HashSet<World> _states = [model.Initial];
    private readonly HashSet<(World, string)> _moves = [], _refusals = [];

    public int States => _states.Count;
    public int Moves => _moves.Count;
    public int Refusals => _refusals.Count;

    /// <summary>The moves without the values they were made with: <c>place o1: None -> Placed</c>.</summary>
    public HashSet<string> Transitions { get; } = new(StringComparer.Ordinal);

    /// <summary>The refusals by <see cref="KindOf"/>.</summary>
    public HashSet<string> RefusalKinds { get; } = new(StringComparer.Ordinal);

    public void Add(Scenario s)
    {
        foreach (var (at, a) in ScenarioText.Walk(model, s))
        {
            _states.Add(at);
            if (a.Expect != Expected.Done)
            {
                _refusals.Add((at, ProbeKey(a.Step)));
                if (Engine.Refusals.ReasonFor(model, at, a.Step, a.Args) is { } reason) RefusalKinds.Add(KindOf(model, at, a.Step, reason));
                continue;
            }
            _moves.Add((at, MoveKey(a.Step)));
            var edge = new Edge(Semantics.Take(model, at, a.Step.Action, a.Step.Instance));
            Transitions.Add(TransitionOf(model, edge));
            _states.Add(edge.To);
        }
    }

    public bool HasMove(World at, Step s) => _moves.Contains((at, MoveKey(s)));

    public bool HasRefusal(World at, Step s) => _refusals.Contains((at, ProbeKey(s)));

    private static string MoveKey(Step s) => $"{s.Action.Machine}.{s.Action.Name} {s.Instance} {s.Action.Bound}";

    private static string ProbeKey(Step s) => $"{MoveKey(s)} {s.Actor}";

    internal static string TransitionOf(Model.Model model, Edge edge) => (LocalTransition.Of(model, edge) with { With = "" }).ToString();

    /// <summary>A refusal by action, state, role and reason, whichever instance and values it was tried with.</summary>
    internal static string KindOf(Model.Model model, World at, Step s, string reason) =>
        $"{s.Action.Machine}.{s.Action.Name} at {at[model.IndexOf(s.Instance)]} by {(s.Actor == null ? "" : model.Actor(s.Actor)?.Role)} ({reason})";
}

/// <summary>Scenarios that go through an explored space, strung together so that the way to one state serves the next.</summary>
internal static class Tour
{
    private const int Longest = 40;

    /// <summary>Every edge, and in every state every attempt the model forbids.</summary>
    public static IEnumerable<Scenario> Complete(StateSpace space, string file)
    {
        var seen = new HashSet<Edge>(ReferenceEqualityComparer.Instance);
        var probed = new HashSet<World>();
        return Strung(space, file, "every move", w => probed.Add(w) ? Askable(space.Model, w) : [], (_, e) => !seen.Contains(e), (_, e) => seen.Add(e));
    }

    /// <summary>Every local transition and every pair of them once, and every refusal once by action, state, role and reason.</summary>
    public static IEnumerable<Scenario> Covering(StateSpace space, string file)
    {
        var model = space.Model;
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        var of = new Dictionary<Edge, int>(ReferenceEqualityComparer.Instance);
        foreach (var e in space.Edges)
        {
            var key = Reach.TransitionOf(model, e);
            if (!ids.TryGetValue(key, out var id)) ids[key] = id = ids.Count;
            of[e] = id;
        }
        var single = new HashSet<int>();
        var pairs = new HashSet<(int, int)>();
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        return Strung(space, file, "covering", w => Askable(model, w).Where(p => kinds.Add(Reach.KindOf(model, w, p.Step, p.Reason))),
            (before, e) => !single.Contains(of[e]) || before != null && !pairs.Contains((of[before], of[e])),
            (before, e) =>
            {
                single.Add(of[e]);
                if (before != null) pairs.Add((of[before], of[e]));
            });
    }

    /// <summary>The refusals a driver can be asked for: a role with no route has none.</summary>
    public static IEnumerable<Probe> Askable(Model.Model model, World w) => Refusals.In(model, w).Where(p => !p.NoRoute);

    /// <summary>All a product has to hold back in a state: the refusals, and the attempts that wait.</summary>
    public static IEnumerable<Probe> Forbidden(Model.Model model, World w) => Askable(model, w).Concat(Engine.Refusals.WaitsIn(model, w));

    /// <summary>Every attempt that waits, in every state. Each leaves a call open, so each ends a scenario of its own.</summary>
    public static IEnumerable<Scenario> Waits(StateSpace space, string file) =>
        space.States.SelectMany(w => Engine.Refusals.WaitsIn(space.Model, w).Select(p => (World: w, p.Step)))
            .Select((x, i) => ScenarioText.Of($"every wait {i + 1}", space.PathTo(x.World).Select(s => new Attempt(s, Args(s), Expected.Done)).Append(new Attempt(x.Step, Args(x.Step), Expected.Waiting)), space.Model, file));

    /// <param name="probes">What to try in a state the first time a scenario is there.</param>
    /// <param name="wanted">Whether an edge is still to be taken after the one before it.</param>
    private static IEnumerable<Scenario> Strung(StateSpace space, string file, string what, Func<World, IEnumerable<Probe>> probes, Func<Edge?, Edge, bool> wanted, Action<Edge?, Edge> took)
    {
        var model = space.Model;
        var from = space.Edges.GroupBy(e => e.From).ToDictionary(g => g.Key, g => g.ToList());
        var count = 0;
        var asked = new HashSet<World>();
        Scenario? Go(World start, Edge? before)
        {
            var attempts = new List<Attempt>();
            void Ask(World w)
            {
                if (!asked.Add(w)) return;
                attempts.AddRange(probes(w).Select(p => new Attempt(p.Step, Args(p.Step), Expected.Refused)));
            }
            var at = model.Initial;
            Ask(at);
            foreach (var step in space.PathTo(start))
            {
                attempts.Add(new Attempt(step, Args(step), Expected.Done));
                at = Semantics.Apply(model, at, step.Action, step.Instance)!;
                Ask(at);
            }
            for (var taken = 0; taken < Longest; taken++)
            {
                var options = from.GetValueOrDefault(at) ?? [];
                if ((before != null && taken == 0 && options.Contains(before) ? before : options.FirstOrDefault(e => wanted(taken == 0 ? null : before, e))) is not { } next) break;
                took(taken == 0 ? null : before, next);
                attempts.Add(new Attempt(next.Step, Args(next.Step), Expected.Done));
                (before, at) = (next, next.To);
                Ask(at);
            }
            return attempts.Count == 0 ? null : ScenarioText.Of($"{what} {++count}", attempts, model, file);
        }
        if (space.Edges.Count == 0 && Go(model.Initial, null) is { } only) yield return only;
        foreach (var e in space.Edges)
            if (wanted(null, e) && Go(e.From, e) is { } s) yield return s;
        // A pair whose first half was taken long ago is gone to by that half.
        foreach (var e in space.Edges)
            while (from.GetValueOrDefault(e.To)?.Any(n => wanted(e, n)) == true && Go(e.From, e) is { } s) yield return s;
        // What only a state nothing else went to refuses.
        foreach (var w in space.States.Where(w => !asked.Contains(w)))
        {
            var left = probes(w).ToList();
            if (left.Count == 0) continue;
            yield return ScenarioText.Of($"{what} {++count}", space.PathTo(w).Select(s => new Attempt(s, Args(s), Expected.Done))
                .Concat(left.Select(p => new Attempt(p.Step, Args(p.Step), Expected.Refused))), model, file);
        }
    }

    internal static IReadOnlyDictionary<string, string> Args(Step s) => Params.Full(s.Action, null);
}
