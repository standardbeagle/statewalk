using Statewalk.Engine;
using Statewalk.Model;

namespace Statewalk.Gen;

/// <summary>A browser step that is to be shown, by the name coverage gives it (<see cref="BrowserSteps.KeyOf"/>), and the way to it.</summary>
internal sealed record BrowserPath(string Key, IReadOnlyList<Edge> Way, Edge Step);

/// <summary>
/// Where each browser step is tried: once in each state that supports it and once for each sending action. The search of the model does not
/// take these steps, so their ways are found here, over the worlds it reached.
/// </summary>
internal static class BrowserPaths
{
    /// <summary>How many states are searched, with their data, for a way after which the fields a step keeps are not as the record starts.</summary>
    private const int SearchLimit = 20_000;

    /// <summary>The steps of the model that something reachable makes possible, by key.</summary>
    public static IReadOnlyList<string> Targets(StateSpace space) =>
        [.. OfStates(space).Select(t => BrowserSteps.KeyOf(t.Step, t.Move.From)), .. OfSends(space).Select(s => KeyOf(s.Step))];

    private static string KeyOf(Edge step) => BrowserSteps.KeyOf(step.Step.Action, step.Move.From);

    /// <param name="can">The steps a way may take; null for all.</param>
    public static IReadOnlyList<BrowserPath> Of(StateSpace space, Func<World, Step, bool>? can = null)
    {
        var wanted = OfStates(space).ToList();
        if (wanted.Count == 0 && !space.Model.BrowserSteps.Any()) return [];
        var ways = new Search(space.Model, can).For([.. wanted.Select(w => (w.Step.Machine, w.Move)).Distinct()]);
        var paths = new List<BrowserPath>();
        foreach (var (step, move) in wanted)
            if (ways.TryGetValue((step.Machine, move), out var found))
                paths.Add(new BrowserPath(BrowserSteps.KeyOf(step, move.From), found.Way, At(space.Model, found.World, step, found.Instance, found.Way.LastOrDefault()?.Step)));
        foreach (var s in OfSends(space))
        {
            paths.Add(new BrowserPath(KeyOf(s.Step), s.After == null ? space.WayTo(s.Step.From) : [.. space.WayTo(s.After.From), s.After], s.Step));
        }
        return paths;
    }

    /// <summary>Each browser step with every step that can come right before or after it.</summary>
    public static IEnumerable<(string Name, IReadOnlyList<Edge> Way)> Pairs(StateSpace space)
    {
        var model = space.Model;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string Name(Edge first, Edge second) => $"{LocalTransition.Of(model, first)}, then {LocalTransition.Of(model, second)}";
        foreach (var p in Of(space))
        foreach (var next in Semantics.EdgesFrom(model, p.Step.To).Concat(StatesSteps(model, p.Step.To, p.Step.Step)))
            if (seen.Add(Name(p.Step, next))) yield return (Name(p.Step, next), [.. p.Way, p.Step, next]);
        foreach (var first in space.Edges)
        foreach (var next in StatesSteps(model, first.To, first.Step).Concat(Semantics.EdgesFrom(model, first.To).SelectMany(e => Sends(model, e, BrowserSteps.Twice))))
            if (seen.Add(Name(first, next))) yield return (Name(first, next), [.. space.WayTo(first.From), first, next]);
    }

    /// <summary>The steps of states possible in a world, by whoever made the step before.</summary>
    private static IEnumerable<Edge> StatesSteps(Model.Model model, World world, Step? before) =>
        from a in model.BrowserSteps
        where a.Browser!.IsOfState
        from i in model.InstancesOf(a.Machine)
        where Semantics.Enabled(model, world, a, i)
        select At(model, world, a, i, before);

    /// <summary>The browser steps of one kind that send what this step does, at the world it is taken in.</summary>
    private static IEnumerable<Edge> Sends(Model.Model model, Edge e, string kind) =>
        from a in model.BrowserSteps
        where a.Browser is { } b && b.Step == kind && b.Of == e.Step.Action.Name && a.Machine == e.Step.Action.Machine
        let edge = Semantics.EdgeOf(model, kind == BrowserSteps.Twice ? e.From : e.To, a with { Bound = e.Step.Action.Bound }, e.Step.Instance)
        where edge != null
        select edge;

    private static Edge At(Model.Model model, World world, ActionDef action, string instance, Step? before)
    {
        // The browser is that of whoever acted last, where they may.
        var actor = before == null ? null : before.Actor ?? Semantics.ActorsFor(model, before.Action).FirstOrDefault()?.Name;
        var taken = Semantics.EdgeOf(model, world, action, instance)!;
        return new Edge(world, new Step(action, instance, actor != null && Semantics.ActorAllowed(model, action, actor) ? actor : null), taken.Move, taken.To, taken.Taken);
    }

    private static IEnumerable<(ActionDef Step, Move Move)> OfStates(StateSpace space)
    {
        var model = space.Model;
        foreach (var a in model.BrowserSteps.Where(a => a.Browser!.IsOfState))
        {
            var at = model.InstancesOf(a.Machine).Select(model.IndexOf).ToList();
            foreach (var mv in a.Moves)
                if (space.States.Any(w => at.Any(i => w[i] == mv.From))) yield return (a, mv);
        }
    }

    /// <summary>Each step that sends, at the first step of the search that takes its action and leaves it possible. <c>After</c> is that step, when the sending comes after it.</summary>
    private static IEnumerable<(Edge Step, Edge? After)> OfSends(StateSpace space)
    {
        foreach (var a in space.Model.BrowserSteps.Where(a => !a.Browser!.IsOfState))
        {
            var twice = a.Browser!.Step == BrowserSteps.Twice;
            foreach (var e in space.Edges.Where(e => e.Step.Action.Machine == a.Machine && e.Step.Action.Name == a.Browser.Of))
            {
                if (Sends(space.Model, e, a.Browser.Step).FirstOrDefault() is not { } edge) continue;
                yield return (edge, twice ? null : e);
                break;
            }
        }
    }

    /// <summary>Breadth-first over the worlds with their data, each parameter that a data op reads at the values <c>check</c> tries.</summary>
    private sealed class Search(Model.Model model, Func<World, Step, bool>? can)
    {
        private sealed record Node(World World, DataValues Data, Node? Parent, Edge? By);

        /// <summary>For each move: the nearest place where most of the fields it keeps are not as the record starts, so that one the product forgets is seen.</summary>
        public Dictionary<(string Machine, Move Move), (World World, string Instance, IReadOnlyList<Edge> Way)> For(IReadOnlyList<(string Machine, Move Move)> wanted)
        {
            var best = new Dictionary<(string Machine, Move Move), (int Changed, Node At, string Instance)>();
            var open = wanted.ToList();
            var seen = new HashSet<DataNode> { new(model.Initial, model.InitialData) };
            var queue = new Queue<Node>([new Node(model.Initial, model.InitialData, null, null)]);
            var bound = SearchBound.Current;
            while (open.Count > 0 && queue.TryDequeue(out var n))
            {
                bound.Check(model, seen.Count, seen.Count - queue.Count - 1);
                if (Semantics.Unfit(model, n.World) != null) continue;
                foreach (var w in open.ToList())
                foreach (var instance in model.Machine(w.Machine).Instances.Where(i => n.World[model.IndexOf(i.Name)] == w.Move.From))
                {
                    var changed = w.Move.Keeps.Count(f => n.Data[model.SlotOf(instance.Name, f)] is var v and not Unknown && !Equals(v, model.InitialData[model.SlotOf(instance.Name, f)]));
                    if (best.TryGetValue(w, out var known) && known.Changed >= changed) continue;
                    best[w] = (changed, n, instance.Name);
                    if (changed == w.Move.Keeps.Count) open.Remove(w);
                }
                if (!DataSemantics.InBound(model, n.Data)) continue;
                foreach (var next in From(n))
                    if (seen.Count < SearchLimit && seen.Add(new DataNode(next.World, next.Data))) queue.Enqueue(next);
            }
            return best.ToDictionary(b => b.Key, b => (b.Value.At.World, b.Value.Instance, WayTo(b.Value.At)));
        }

        private IEnumerable<Node> From(Node n)
        {
            foreach (var e in Semantics.EdgesFrom(model, n.World))
            {
                if (can?.Invoke(n.World, e.Step) == false) continue;
                foreach (var values in Values(e.Step.Action))
                {
                    // Bound to all its values, the step carries them into the scenario's text.
                    var step = e.Step with { Action = e.Step.Action with { Bound = values } };
                    var data = DataSemantics.Apply(model, n.World, n.Data, step.Action, step.Instance, values, null);
                    yield return new Node(e.To, data, n, new Edge(e.From, step, e.Move, e.To, e.Taken));
                }
            }
        }

        private static IEnumerable<ArgValues?> Values(ActionDef a)
        {
            if (a.Params.Count == 0) return [a.Bound];
            var tried = DataSpace.Domains(a).Where(d => !d.Reported).ToDictionary(d => d.Name, d => d.Values);
            var typed = Params.Typed(a, null);
            IEnumerable<List<(string, object)>> all = [[.. (a.Bound ?? new ArgValues([])).Where(b => a.Params.All(p => p.Name != b.Key)).Select(b => (b.Key, b.Value))]];
            foreach (var p in a.Params)
            {
                IReadOnlyList<object> values = a.Bound?[p.Name] is { } bound ? [bound] : tried.GetValueOrDefault(p.Name) ?? [typed[p.Name]];
                all = all.SelectMany(sofar => values.Select(v => sofar.Append((p.Name, v)).ToList()));
            }
            return all.Select(v => new ArgValues(v));
        }

        private static IReadOnlyList<Edge> WayTo(Node n)
        {
            var way = new List<Edge>();
            for (var at = n; at.By != null; at = at.Parent!) way.Add(at.By);
            way.Reverse();
            return way;
        }
    }
}
