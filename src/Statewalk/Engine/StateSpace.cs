using Statewalk.Model;

namespace Statewalk.Engine;

/// <summary>One step of a path: an action performed on an instance, by an actor when one is chosen.</summary>
public sealed record Step(ActionDef Action, string Instance, string? Actor = null)
{
    public override string ToString() => Actor == null ? $"{Action.Name} on {Instance}" : $"{Action.Name} on {Instance} as {Actor}";

    /// <summary>The local transition this step makes: the acting instance's machine-level move.</summary>
    public string Label(Model.Model model, World before) =>
        $"{Action.Machine}.{Action.Name}({Instance}): {before[model.IndexOf(Instance)]} -> {Semantics.MoveFor(Action, before[model.IndexOf(Instance)])?.To}";
}

public sealed record Edge(World From, Step Step, World To);

/// <summary>One action taken within a step: the one performed, or one that follows it (<see cref="ActionDef.Follows"/>).</summary>
public sealed record Taken(World Before, Step Step, World After);

/// <summary>The transition rules of a model: which steps are enabled and what they produce.</summary>
public static class Semantics
{
    public static Move? MoveFor(ActionDef action, string state) => action.Moves.FirstOrDefault(m => m.From == state);

    /// <summary>True when the model lets this action act on the instance in this world (ignoring who acts).</summary>
    public static bool Enabled(Model.Model model, World world, ActionDef action, string instance)
    {
        var i = model.IndexOf(instance);
        if (i < 0 || model.Instances[i].Machine != action.Machine) return false;
        if (MoveFor(action, world[i]) == null) return false;
        return action.Requires == null || action.Requires.Holds(model, world, instance);
    }

    public static bool ActorAllowed(Model.Model model, ActionDef action, string actor) =>
        model.Actor(actor) is { } a && action.AllowsRole(a.Role);

    /// <summary>The actors that may perform an action, in declaration order.</summary>
    public static IEnumerable<ActorDef> ActorsFor(Model.Model model, ActionDef action) => model.Actors.Where(a => action.AllowsRole(a.Role));

    /// <summary>The world after the step and all that follows it, or null when the model does not enable it.</summary>
    public static World? Apply(Model.Model model, World world, ActionDef action, string instance)
    {
        if (!Enabled(model, world, action, instance)) return null;
        return model.HasFollows ? Take(model, world, action, instance)[^1].After : Move(model, world, action, instance);
    }

    /// <summary>
    /// What an enabled step does: its action, then each that follows, one at a time in declaration order, until none is
    /// enabled. Each reads the world the one before it left. A chain that comes back to a world it has been in ends there:
    /// it would never end, and <see cref="FollowOrders"/> says so. Empty when the model does not enable the step.
    /// </summary>
    public static IReadOnlyList<Taken> Take(Model.Model model, World world, ActionDef action, string instance)
    {
        if (!Enabled(model, world, action, instance)) return [];
        var taken = new List<Taken> { new(world, new Step(action, instance), Move(model, world, action, instance)) };
        if (!model.HasFollows) return taken;
        var been = new HashSet<World> { taken[0].After };
        while (Following(model, taken[^1].After).FirstOrDefault() is { } next)
        {
            var before = taken[^1].After;
            taken.Add(new Taken(before, next, Move(model, before, next.Action, next.Instance)));
            if (!been.Add(taken[^1].After)) break;
        }
        return taken;
    }

    /// <summary>The actions that would follow in a world, in declaration order. None in a world a step ends in.</summary>
    public static IEnumerable<Step> Following(Model.Model model, World world)
    {
        foreach (var m in model.Machines)
        foreach (var a in m.Actions.Where(a => a.Follows))
        foreach (var inst in m.Instances)
            if (Enabled(model, world, a, inst.Name)) yield return new Step(a, inst.Name);
    }

    /// <summary>The kinds of <see cref="Violation"/> in which the model does not say how a step ends.</summary>
    public const string Endless = "endless-follow", Ambiguous = "ambiguous-follow";

    /// <summary>
    /// Whether anything that is looked at would differ had the follower at <paramref name="at"/> not been taken: what stands
    /// after all that follows, against what would stand if a product went as far and then never did this one.
    /// <paramref name="moved"/> is the data the action alone left.
    /// </summary>
    public static bool Shows(Model.Model model, IReadOnlyList<Taken> taken, int at, DataValues moved, Func<int, bool> seesInstance, Func<int, bool> seesSlot)
    {
        foreach (var t in taken.Take(at).Skip(1)) moved = DataSemantics.Move(model, t.Before, moved, t.Step.Action, t.Step.Instance, null, null);
        (World World, DataValues Data) End(Step? left)
        {
            var (w, d) = (taken[at].Before, moved);
            var been = new HashSet<World> { w };
            while (Following(model, w).FirstOrDefault(s => s != left) is { } next)
            {
                (w, d) = (Move(model, w, next.Action, next.Instance), DataSemantics.Move(model, w, d, next.Action, next.Instance, null, null));
                if (!been.Add(w)) break;
            }
            return (w, d);
        }
        var (all, less) = (End(null), End(taken[at].Step));
        string Looks(World w, int i) => model.Machine(model.Instances[i].Machine).State(w[i]).ObserveAs;
        return Enumerable.Range(0, model.Instances.Count).Any(i => seesInstance(i) && Looks(all.World, i) != Looks(less.World, i))
            || Enumerable.Range(0, model.DataSlots.Count).Any(i => seesSlot(i) && !Values.Agree(model.DataSlots[i].Field, all.Data[i], less.Data[i]));
    }

    /// <summary>The world after the action alone, which must be enabled.</summary>
    internal static World Move(Model.Model model, World world, ActionDef action, string instance)
    {
        var i = model.IndexOf(instance);
        var next = world.With(i, MoveFor(action, world[i])!.To);
        foreach (var e in action.EffectsFrom(world[i]))
        {
            if (e.Instance != null)
            {
                var j = model.IndexOf(e.Instance);
                if (j != i && world[j] == e.From) next = next.With(j, e.To);
            }
            else
            {
                for (var j = 0; j < model.Instances.Count; j++)
                    if (j != i && model.Instances[j].Machine == e.Machine && world[j] == e.From) next = next.With(j, e.To);
            }
        }
        return next;
    }

    /// <summary>Every step the model enables in a world, in declaration order (machines, actions, instances). What only follows is no step.</summary>
    public static IEnumerable<Step> EnabledSteps(Model.Model model, World world)
    {
        foreach (var m in model.Machines)
        foreach (var a in m.Actions.Where(a => !a.Follows))
        foreach (var inst in m.Instances)
            if (Enabled(model, world, a, inst.Name) && ActorsFor(model, a).Any())
                yield return new Step(a, inst.Name);
    }

    /// <summary>A world where every instance is at an end (<see cref="MachineDef.Ends"/>): having no step out of it is the end, not a deadlock.</summary>
    public static bool Settled(Model.Model model, World world)
    {
        for (var i = 0; i < world.Count; i++)
        {
            var machine = model.Machine(model.Instances[i].Machine);
            if (!machine.Ends(machine.State(world[i]))) return false;
        }
        return true;
    }

    /// <summary>
    /// A world where a creating action is held back only because every instance its machine declares
    /// already exists: the model's bound, not the product's. Such a world is the end of the model, not a deadlock.
    /// </summary>
    /// <param name="faults">False where no fault happens any more, so that a creation which is one waits for nothing.</param>
    public static bool AtCapacity(Model.Model model, World world, bool faults = true)
    {
        foreach (var m in model.Machines)
        foreach (var a in m.Actions.Where(a => a.Creates && (faults || !a.Fault) && ActorsFor(model, a).Any()))
        {
            var anyUnborn = m.Instances.Any(i => m.State(world[model.IndexOf(i.Name)]).Unborn);
            if (!anyUnborn && (a.Requires == null || a.Requires.Holds(model, world))) return true;
        }
        return false;
    }

    /// <summary>The machines an action's move from a state may change, in state or data: its own, and those its effects and data ops name.</summary>
    public static HashSet<string> Touches(Model.Model model, ActionDef action, string from)
    {
        var machines = new HashSet<string>(StringComparer.Ordinal) { action.Machine };
        foreach (var e in action.EffectsFrom(from)) machines.Add(e.Machine ?? model.MachineOf(e.Instance!).Name);
        foreach (var o in action.DataOpsFrom(from))
            if (o.Kind != "keep" && o.Instance != null) machines.Add(model.MachineOf(o.Instance).Name);
        return machines;
    }

    /// <summary>The machines a step may change, with all that follows it.</summary>
    public static HashSet<string> Touches(Model.Model model, IEnumerable<Taken> taken) =>
        taken.SelectMany(t => Touches(model, t.Step.Action, t.Before[model.IndexOf(t.Step.Instance)])).ToHashSet(StringComparer.Ordinal);

    /// <summary>The machines an action may change, whichever of its moves is taken: those a refusal of it has to leave alone.</summary>
    public static HashSet<string> Touches(Model.Model model, ActionDef action) =>
        action.Moves.SelectMany(m => Touches(model, action, m.From)).Append(action.Machine).ToHashSet(StringComparer.Ordinal);

    /// <summary>False when a machine's rule has no instance to hold for in this world: none exists yet.</summary>
    public static bool HasSubject(Model.Model model, InvariantDef inv, World world) =>
        inv.Machine == null || model.Machine(inv.Machine) is var m && m.Instances.Any(i => !m.State(world[model.IndexOf(i.Name)]).Unborn);

    /// <summary>False when the rule had nothing to hold for, or reads something nobody established (a field the driver left out): it neither held nor broke.</summary>
    public static bool Judged(Model.Model model, InvariantDef inv, World world, DataValues? data)
    {
        if (!HasSubject(model, inv, world)) return false;
        if (inv.Machine == null) return inv.Expr.Eval(new WorldEnv(model, world, data)) is bool;
        var m = model.Machine(inv.Machine);
        return m.Instances.All(i => m.State(world[model.IndexOf(i.Name)]).Unborn || inv.Expr.Eval(new WorldEnv(model, world, data, i.Name)) is bool);
    }

    /// <summary>The invariants known to be false in a world (and its data, when given). A rule that reads data nobody has is not judged.</summary>
    public static IEnumerable<InvariantDef> Broken(Model.Model model, World world, DataValues? data = null) =>
        model.Invariants.Where(inv => BrokenFor(model, inv, world, data) != null);

    /// <summary>
    /// Null when the invariant holds (or cannot be judged); otherwise the instance it fails for, or "" for a
    /// top-level rule. A machine's invariant is judged for each of its instances that exists.
    /// </summary>
    public static string? BrokenFor(Model.Model model, InvariantDef inv, World world, DataValues? data)
    {
        if (inv.Machine == null) return inv.Expr.IsBroken(new WorldEnv(model, world, data)) ? "" : null;
        var m = model.Machine(inv.Machine);
        foreach (var inst in m.Instances)
        {
            if (m.State(world[model.IndexOf(inst.Name)]).Unborn) continue;
            if (inv.Expr.IsBroken(new WorldEnv(model, world, data, inst.Name))) return inst.Name;
        }
        return null;
    }
}

public sealed record Violation(string Kind, string Rule, World State, IReadOnlyList<Step> Path);

/// <summary>
/// The reachable state graph of a model, found breadth-first from the initial world, so the path kept
/// to every state is a shortest one. Steps are tried in declaration order, so the graph is deterministic.
/// </summary>
public sealed class StateSpace
{
    public const int DefaultLimit = 200_000;

    private readonly Dictionary<World, (World? Parent, Step? Step)> _parents = new();

    public Model.Model Model { get; }
    public List<World> States { get; } = [];
    public List<Edge> Edges { get; } = [];
    public List<Violation> Violations { get; } = [];
    public bool Truncated { get; private set; }

    private StateSpace(Model.Model model) => Model = model;

    /// <summary>Explores the model; with <paramref name="can"/>, only by the steps it lets through (what one binder is able to do).</summary>
    /// <param name="seen">Told now and then how many states were explored.</param>
    public static StateSpace Explore(Model.Model model, int limit = DefaultLimit, Func<World, Step, bool>? can = null, Action<int>? seen = null)
    {
        var space = new StateSpace(model);
        var start = model.Initial;
        space._parents[start] = (null, null);
        var queue = new Queue<World>();
        queue.Enqueue(start);
        var brokenSeen = new HashSet<string>();
        var orders = model.HasFollows ? new FollowOrders(model, limit) : null;
        while (queue.Count > 0)
        {
            var w = queue.Dequeue();
            space.States.Add(w);
            if (space.States.Count % 256 == 0) seen?.Invoke(space.States.Count);
            foreach (var inv in Semantics.Broken(model, w))
                if (brokenSeen.Add(inv.Name)) space.Violations.Add(new Violation("invariant", inv.Name, w, space.PathTo(w)));
            var any = false;
            foreach (var step in Semantics.EnabledSteps(model, w))
            {
                var next = Semantics.Apply(model, w, step.Action, step.Instance)!;
                any = true;
                if (can?.Invoke(w, step) == false) continue;
                // Whether the order decides over data as well is for DataSpace to find, which has the data.
                if (orders != null && Semantics.Move(model, w, step.Action, step.Instance) is var moved
                    && orders.Undecided(moved, null) is { } kind && brokenSeen.Add(kind))
                    space.Violations.Add(new Violation(kind, kind, moved, [.. space.PathTo(w), step]));
                space.Edges.Add(new Edge(w, step, next));
                if (space._parents.ContainsKey(next)) continue;
                if (space._parents.Count >= limit)
                {
                    space.Truncated = true;
                    continue;
                }
                space._parents[next] = (w, step);
                queue.Enqueue(next);
            }
            if (!any && !Semantics.Settled(model, w) && !Semantics.AtCapacity(model, w))
                space.Violations.Add(new Violation("deadlock", "NoDeadlock", w, space.PathTo(w)));
        }
        space.Truncated |= orders?.Truncated == true;
        return space;
    }

    public bool Reachable(World w) => _parents.ContainsKey(w);

    /// <summary>The shortest path from the initial world to a reachable world.</summary>
    public IReadOnlyList<Step> PathTo(World w)
    {
        var path = new List<Step>();
        var cur = w;
        while (_parents.TryGetValue(cur, out var p) && p.Parent != null)
        {
            path.Add(p.Step!);
            cur = p.Parent;
        }
        path.Reverse();
        return path;
    }

    /// <summary>The local transitions of the model that some reachable world enables: (machine.action, from, to).</summary>
    public IReadOnlyList<LocalTransition> LocalTransitions() =>
        Edges.SelectMany(e => LocalTransition.All(Model, e.From, e.Step)).Distinct().ToList();

    /// <summary>Declared moves no reachable world enables: dead model text worth a look.</summary>
    public IEnumerable<string> UnreachableMoves()
    {
        var seen = LocalTransitions().Select(t => (t.Machine, t.Action, t.From)).ToHashSet();
        foreach (var m in Model.Machines)
        foreach (var a in m.Actions)
        foreach (var mv in a.Moves)
            if (!seen.Contains((m.Name, a.Name, mv.From)))
                yield return $"{m.Name}.{a.Name}: {mv.From} -> {mv.To}";
    }
}

/// <summary>A transition at the level a reader thinks in: an action taking one instance from a state to a state.</summary>
public sealed record LocalTransition(string Machine, string Action, string Instance, string From, string To)
{
    public static LocalTransition Of(Model.Model model, World before, Step step)
    {
        var from = before[model.IndexOf(step.Instance)];
        return new LocalTransition(step.Action.Machine, step.Action.Name, step.Instance, from, Semantics.MoveFor(step.Action, from)!.To);
    }

    /// <summary>The step's own transition, then those that follow it.</summary>
    public static IReadOnlyList<LocalTransition> All(Model.Model model, World before, Step step) =>
        !model.HasFollows ? [Of(model, before, step)] : [.. Semantics.Take(model, before, step.Action, step.Instance).Select(t => Of(model, t.Before, t.Step))];

    public override string ToString() => $"{Action} {Instance}: {From} -> {To}";
}
