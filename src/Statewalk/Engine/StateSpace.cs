using Statewalk.Model;

namespace Statewalk.Engine;

/// <summary>One step of a path: an action performed on an instance, by an actor when one is chosen.</summary>
public sealed record Step(ActionDef Action, string Instance, string? Actor = null)
{
    public override string ToString() => $"{Action.Name} on {Instance}{(Actor == null ? "" : $" as {Actor}")}{(Action.Bound == null || Actor != null && Action.BoundActor != null && Action.Bound.Count == 1 ? "" : $" with {Action.Bound}")}";

    /// <summary>The local transition this step makes: the acting instance's machine-level move.</summary>
    public string Label(Model.Model model, World before) =>
        $"{Action.Machine}.{Action.Name}({Instance}): {before[model.IndexOf(Instance)]} -> {Semantics.MoveIn(model, before, Action, Instance)?.To}";
}

/// <summary>One action taken within a step, by the move it made: the one performed, or one that follows it (<see cref="ActionDef.Follows"/>).</summary>
public sealed record Taken(World Before, Step Step, Move Move, World After);

/// <summary>A step the model allows in a world, with its whole outcome (<see cref="Semantics.Take"/>): its own action, then each that followed.</summary>
public sealed class Edge(World from, Step step, Move move, World to, IReadOnlyList<Taken>? taken = null)
{
    public World From { get; } = from;

    public Step Step { get; } = step;

    /// <summary>The move of the step's own action.</summary>
    public Move Move { get; } = move;

    public World To { get; internal set; } = to;

    /// <summary>Whether other actions followed the step's own.</summary>
    public bool Brought => taken is { Count: > 1 };

    public IReadOnlyList<Taken> Taken => taken ?? [new Taken(From, Step, Move, To)];
}

/// <summary>The transition rules of a model: which steps are enabled and what they produce.</summary>
public static class Semantics
{
    /// <summary>The declared move from a state; null for an action with cases, which has none.</summary>
    public static Move? MoveFor(ActionDef action, string state) => Find(action.Moves, state);

    private static Move? Find(IReadOnlyList<Move> moves, string state)
    {
        for (var i = 0; i < moves.Count; i++)
            if (moves[i].From == state) return moves[i];
        return null;
    }

    /// <summary>False only when the move from the state declares its surfaces and the adapter is none of them.</summary>
    public static bool HasSurface(ActionDef action, string state, string? adapter) => MoveFor(action, state)?.HasSurface(adapter) != false;

    /// <summary>
    /// What the action does to the instance in this world, whether its requires holds or not: the move from its state, or the
    /// first case that holds. Null when there is none, or when a case before it depends on something nobody has said. With
    /// cases, an instance that is not born yet takes only the action that creates it.
    /// </summary>
    public static Move? MoveIn(Model.Model model, World world, ActionDef action, string instance) => MoveIn(model, world, action, instance, world[model.IndexOf(instance)]);

    internal static Move? MoveIn(Model.Model model, World world, ActionDef action, string instance, string state)
    {
        if (action.Cases.Count == 0) return MoveFor(action, state);
        if (model.Machine(action.Machine).Unborn(state) != action.Creates) return null;
        var env = Env(model, world, action, instance);
        for (var i = 0; i < action.Cases.Count; i++)
        {
            var c = action.Cases[i];
            switch (c.When?.Eval(env) ?? true)
            {
                case true: return new Move(state, c.To ?? state, c.DataOps) { Effects = c.Effects, Case = i + 1 };
                case false: continue;
                default: return null;
            }
        }
        return null;
    }

    private static WorldEnv Env(Model.Model model, World world, ActionDef action, string instance) => new(model, world, null, instance, action.Bound);

    /// <summary>The world with the state of each instance whose states are views of its fields: "?" where not exactly one holds.</summary>
    public static World Viewed(Model.Model model, World world)
    {
        for (var i = 0; i < model.Instances.Count; i++)
            if (model.Machine(model.Instances[i].Machine) is { IsView: true } m)
                world = world.With(i, TheOne(model, m, world, i) ?? "?");
        return world;
    }

    private static string? TheOne(Model.Model model, MachineDef m, World world, int i)
    {
        var env = new WorldEnv(model, world, null, model.Instances[i].Name);
        string? only = null;
        for (var s = 0; s < m.States.Count; s++)
        {
            if (!m.States[s].When!.Holds(env)) continue;
            if (only != null) return null;
            only = m.States[s].Name;
        }
        return only;
    }

    private static List<string> Holding(Model.Model model, MachineDef m, World world, int i)
    {
        var env = new WorldEnv(model, world, null, model.Instances[i].Name);
        return [.. m.States.Where(s => s.When!.Holds(env)).Select(s => s.Name)];
    }

    /// <summary>
    /// What makes a world one the model cannot mean, so that nothing goes on from it: an instance in no state or in two, or a
    /// field outside its range or its words. Null when there is nothing.
    /// </summary>
    public static (string Kind, string Rule)? Unfit(Model.Model model, World world)
    {
        if (world.Facts == null) return null;
        for (var i = 0; i < model.DataSlots.Count; i++)
            if (world.Facts[i] is long n && model.DataSlots[i].Field is { Min: not null } f && (n < f.Min || n > f.Max))
                return ("range", $"{f.Machine}.{f.Name} stays within {f.Min} to {f.Max}");
            else if (world.Facts[i] is string && model.DataSlots[i].Field is { Type: "choice" or "set" } of && !of.Takes(world.Facts[i]))
                return ("range", $"{of.Machine}.{of.Name} {(of.Type == "set" ? "holds only" : "is one of")} {string.Join(", ", of.OneOf)}");
        for (var i = 0; i < world.Count; i++)
            if (world[i] == "?" && model.Machine(model.Instances[i].Machine) is { IsView: true } m)
                return ("view", Holding(model, m, world, i) is { Count: > 1 } several ? $"{m.Name} is in one state, not in {string.Join(" and ", several)}" : $"{m.Name} is always in one of its states");
        return null;
    }

    /// <summary>What reads through a reference that is none in this world: what it would mean, nobody has said. Null when nothing does.</summary>
    public static string? ReadsNone(Model.Model model, World world)
    {
        if (!model.ReadsThrough) return null;
        static bool None(Expr? e, WorldEnv env) => ReferenceEquals(e?.Eval(env), Unknown.None);
        foreach (var inv in model.Invariants)
        foreach (var subject in inv.Machine == null ? [null] : model.Machine(inv.Machine) is var m ? m.Instances.Where(i => !m.Unborn(world[model.IndexOf(i.Name)])).Select(i => (string?)i.Name) : [])
            if (None(inv.Expr, new WorldEnv(model, world, null, subject))) return $"invariant {inv.Name} reads through a reference that is none";
        foreach (var bound in model.BoundActions)
        for (var i = 0; i < bound.Steps.Length; i++)
        {
            var (a, inst, state) = (bound.Action, bound.Steps[i].Instance, world[bound.At[i]]);
            if (a.Cases.Count > 0 ? bound.Machine.Unborn(state) != a.Creates : MoveFor(a, state) == null) continue;
            var env = Env(model, world, a, inst);
            var met = None(a.Requires, env);
            if (!met && a.Requires?.Holds(env) != false)
            {
                foreach (var c in a.Cases)
                    if (met = None(c.When, env)) break;
                    else if (c.When?.Holds(env) != false) break;
                if (!met && MoveIn(model, world, a, inst, state) is { } move)
                    met = a.DataOps.Concat(move.DataOps).Any(o => None(o.When, env) || o.When?.Holds(env) != false && model.IsFact(model.SlotOf(o.Instance ?? inst, o.Field)) && None(o.Value, env))
                          || a.Effects.Concat(move.Effects).Any(e => None(e.When, env));
            }
            if (met) return $"{a.Machine}.{a.Name} reads through a reference that is none{(a.Changes.Concat(a.Cases.SelectMany(c => c.Changes)).Any() ? ", or changes through one that is none or names the acting record itself" : "")}";
        }
        return null;
    }

    /// <summary>True when the model lets this action act on the instance in this world (ignoring who acts).</summary>
    public static bool Enabled(Model.Model model, World world, ActionDef action, string instance) => At(model, action, instance) is >= 0 and var i && AllowedMove(model, world, action, instance, i) != null;

    /// <summary>Where the instance stands in a world; -1 when there is none for this action.</summary>
    private static int At(Model.Model model, ActionDef action, string instance) => model.IndexOf(instance) is >= 0 and var i && model.Instances[i].Machine == action.Machine ? i : -1;

    /// <summary>The move the model lets the action make here (ignoring who acts); null when it does not enable it.</summary>
    private static Move? AllowedMove(Model.Model model, World world, ActionDef action, string instance, int at) =>
        MoveIn(model, world, action, instance, world[at]) is { } move && Allowed(model, world, action, instance) ? move : null;

    /// <summary>Whether the action's requires holds.</summary>
    public static bool Allowed(Model.Model model, World world, ActionDef action, string instance) =>
        action.Requires == null || action.Requires.Holds(Env(model, world, action, instance));

    public static bool ActorAllowed(Model.Model model, ActionDef action, string actor) =>
        model.Actor(actor) is { } a && action.AllowsRole(a.Role) && (action.BoundActor ?? actor) == actor;

    /// <summary>The actors that may perform an action, in declaration order: only the one it is bound to, where it reads who acts.</summary>
    public static IEnumerable<ActorDef> ActorsFor(Model.Model model, ActionDef action) =>
        model.Actors.Where(a => action.AllowsRole(a.Role) && (action.BoundActor ?? a.Name) == a.Name);

    /// <summary>The world after the step and all that follows it, or null when the model does not enable it.</summary>
    public static World? Apply(Model.Model model, World world, ActionDef action, string instance) => EdgeOf(model, world, action, instance)?.To;

    /// <summary>
    /// The whole outcome of a step: its action, then each that follows, one at a time in declaration order, until none is
    /// enabled. Each reads the world the one before it left. A chain that comes back to a world it has been in ends there:
    /// it would never end, and <see cref="FollowOrders"/> says so. Empty when the model does not enable the step.
    /// </summary>
    public static IReadOnlyList<Taken> Take(Model.Model model, World world, ActionDef action, string instance) => EdgeOf(model, world, action, instance)?.Taken ?? [];

    /// <summary>The step with its outcome (<see cref="Take"/>); null when the model does not enable it.</summary>
    public static Edge? EdgeOf(Model.Model model, World world, ActionDef action, string instance) => At(model, action, instance) is >= 0 and var i ? EdgeOf(model, world, new Step(action, instance), i) : null;

    private static Edge? EdgeOf(Model.Model model, World world, Step step, int at, KnownWorlds? known = null)
    {
        if (AllowedMove(model, world, step.Action, step.Instance, at) is not { } move) return null;
        var after = known != null && world.Facts == null && step.Action.Effects.Count == 0 && move.Effects.Count == 0 && known.Find(world, at, move.To) is { } found
            ? found : After(model, world, step.Action, step.Instance, at, move);
        if (!model.HasFollows) return new Edge(world, step, move, after);
        var taken = new List<Taken> { new(world, step, move, after) };
        var been = new HashSet<World> { after };
        while (GoesOn(model, taken[^1].After) && Following(model, taken[^1].After).FirstOrDefault() is { } next)
        {
            taken.Add(next);
            if (!been.Add(next.After)) break;
        }
        return new Edge(world, step, move, taken[^1].After, taken);
    }

    /// <summary>False where the search ends: a field is past its range or its bound.</summary>
    private static bool GoesOn(Model.Model model, World world) => world.Facts == null || Unfit(model, world) == null && DataSemantics.InBound(model, world.Facts);

    /// <summary>The actions that would follow in a world, in declaration order. None in a world a step ends in.</summary>
    public static IEnumerable<Taken> Following(Model.Model model, World world)
    {
        foreach (var m in model.Machines)
        foreach (var a in m.Actions.Where(a => a.Follows))
        foreach (var inst in m.Instances)
        {
            var at = model.IndexOf(inst.Name);
            if (AllowedMove(model, world, a, inst.Name, at) is { } move)
                yield return new Taken(world, new Step(a, inst.Name), move, After(model, world, a, inst.Name, at, move));
        }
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
            while (Following(model, w).FirstOrDefault(t => t.Step != left) is { } next)
            {
                (w, d) = (next.After, DataSemantics.Move(model, w, d, next.Step.Action, next.Step.Instance, null, null));
                if (!been.Add(w)) break;
            }
            return (w, d);
        }
        var (all, less) = (End(null), End(taken[at].Step));
        string Looks(World w, int i) => model.Machine(model.Instances[i].Machine).State(w[i]).ObserveAs;
        return Enumerable.Range(0, model.Instances.Count).Any(i => seesInstance(i) && Looks(all.World, i) != Looks(less.World, i))
            || Enumerable.Range(0, model.DataSlots.Count).Any(i => seesSlot(i) && !Values.Agree(model.DataSlots[i].Field, all.Data[i], less.Data[i]));
    }

    /// <summary>The world after the action alone, by the move it makes, whether or not the model allows it.</summary>
    internal static World After(Model.Model model, World world, ActionDef action, string instance, Move move) => After(model, world, action, instance, model.IndexOf(instance), move);

    private static World After(Model.Model model, World world, ActionDef action, string instance, int i, Move move)
    {
        var next = world.With(i, move.To);
        if (action.Effects.Count > 0) next = With(action.Effects);
        if (move.Effects.Count > 0) next = With(move.Effects);
        return world.Facts is { } facts ? Viewed(model, next.With(DataSemantics.Move(model, world, facts, action, instance, action.Bound, null))) : next;

        World With(IReadOnlyList<Effect> effects)
        {
            var env = Env(model, world, action, instance);
            foreach (var e in effects)
            {
                if (e.Instance != null)
                {
                    var j = model.IndexOf(e.Instance);
                    if (j != i && (e.When == null ? world[j] == e.From : e.When.Holds(env))) next = next.With(j, e.To);
                }
                else
                {
                    for (var j = 0; j < model.Instances.Count; j++)
                        if (j != i && model.Instances[j].Machine == e.Machine && world[j] == e.From) next = next.With(j, e.To);
                }
            }
            return next;
        }
    }

    /// <summary>Every step the model enables in a world, in declaration order (machines, actions, instances). What only follows is no step.</summary>
    public static IEnumerable<Step> EnabledSteps(Model.Model model, World world) => EdgesFrom(model, world).Select(e => e.Step);

    /// <summary>The <see cref="EnabledSteps"/> of a world, each with its outcome.</summary>
    public static IEnumerable<Edge> EdgesFrom(Model.Model model, World world) => EdgesFrom(model, world, null);

    /// <param name="known">Worlds found already: a step that leads to one of them is given that one.</param>
    internal static IEnumerable<Edge> EdgesFrom(Model.Model model, World world, KnownWorlds? known)
    {
        foreach (var a in model.BoundActions)
        {
            if (a.Action.Follows || a.Actors.Length == 0) continue;
            for (var i = 0; i < a.Steps.Length; i++)
                if (EdgeOf(model, world, a.Steps[i], a.At[i], known) is { } edge) yield return edge;
        }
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
        action.Moves.Select(m => m.From).Concat(action.Cases.Count > 0 ? [""] : []).SelectMany(from => Touches(model, action, from)).Append(action.Machine).ToHashSet(StringComparer.Ordinal);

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
/// The worlds a search has found, each with its number. Most steps lead to one of them, so it can be asked for a world with one
/// change without making it first.
/// </summary>
internal sealed class KnownWorlds
{
    private readonly record struct Changed(World World, int At, string State);

    private sealed class Comparer : IEqualityComparer<World>, IAlternateEqualityComparer<Changed, World>
    {
        public bool Equals(World? x, World? y) => x is null ? y is null : x.Equals(y);

        public int GetHashCode(World w) => w.GetHashCode();

        public bool Equals(Changed change, World other) => other.IsWith(change.World, change.At, change.State);

        public int GetHashCode(Changed change) => change.World.HashWith(change.At, change.State);

        public World Create(Changed change) => change.World.With(change.At, change.State);
    }

    private readonly Dictionary<World, int> _numbers = new(new Comparer());
    private readonly Dictionary<World, int>.AlternateLookup<Changed> _changed;

    public KnownWorlds() => _changed = _numbers.GetAlternateLookup<Changed>();

    public void Add(World world, int number) => _numbers.Add(world, number);

    public bool TryGetValue(World world, out int number) => _numbers.TryGetValue(world, out number);

    /// <summary>The known world that <paramref name="world"/>, which has no facts, is with the change; null when it is not known.</summary>
    public World? Find(World world, int at, string state) => _changed.TryGetValue(new Changed(world, at, state), out var known, out _) ? known : null;
}

/// <summary>
/// The reachable state graph of a model, found breadth-first from the initial world, so the path kept
/// to every state is a shortest one. Steps are tried in declaration order, so the graph is deterministic.
/// </summary>
public sealed class StateSpace
{
    public const int DefaultLimit = 200_000;

    /// <summary>Every world that was found, by its place in <see cref="_found"/>. All that is kept of the graph points to these.</summary>
    private readonly KnownWorlds _known = new();
    private readonly List<(World World, Edge? By, int Parent)> _found = [];
    /// <summary>Where the edges out of each state begin in <see cref="Edges"/>, which has them state after state; and where each edge leads.</summary>
    private readonly List<int> _out = [], _to = [];

    public Model.Model Model { get; }
    public List<World> States { get; } = [];
    public List<Edge> Edges { get; } = [];
    public List<Violation> Violations { get; } = [];
    public bool Truncated { get; private set; }

    /// <summary>Worlds a field's <c>bound</c> ended the search at.</summary>
    public int OutOfBound { get; private set; }

    private StateSpace(Model.Model model) => Model = model;

    /// <summary>Explores the model; with <paramref name="can"/>, only by the steps it lets through (what one binder is able to do).</summary>
    /// <param name="seen">Told now and then how many states were explored.</param>
    /// <exception cref="SearchBoundException">It needs more memory than <see cref="SearchBound.Current"/>.</exception>
    public static StateSpace Explore(Model.Model model, int limit = DefaultLimit, Func<World, Step, bool>? can = null, Action<int>? seen = null)
    {
        var bound = SearchBound.Current;
        var space = new StateSpace(model);
        space._known.Add(model.Initial, 0);
        space._found.Add((model.Initial, null, -1));
        var brokenSeen = new HashSet<string>();
        var orders = model.HasFollows ? new FollowOrders(model, limit) : null;
        for (var at = 0; at < space._found.Count; at++)
        {
            bound.Check(model, space._found.Count, at);
            var w = space._found[at].World;
            space.States.Add(w);
            space._out.Add(space.Edges.Count);
            if (space.States.Count % 256 == 0) seen?.Invoke(space.States.Count);
            if (Semantics.Unfit(model, w) is { } unfit)
            {
                if (brokenSeen.Add(unfit.Rule)) space.Violations.Add(new Violation(unfit.Kind, unfit.Rule, w, space.PathTo(w)));
                continue;
            }
            if (Semantics.ReadsNone(model, w) is { } none)
            {
                if (brokenSeen.Add(none)) space.Violations.Add(new Violation("none", none, w, space.PathTo(w)));
                continue;
            }
            foreach (var inv in model.Invariants)
                if (Semantics.BrokenFor(model, inv, w, null) != null && brokenSeen.Add(inv.Name)) space.Violations.Add(new Violation("invariant", inv.Name, w, space.PathTo(w)));
            if (w.Facts != null && !DataSemantics.InBound(model, w.Facts))
            {
                space.OutOfBound++;
                continue;
            }
            var any = false;
            foreach (var edge in Semantics.EdgesFrom(model, w, space._known))
            {
                var step = edge.Step;
                any = true;
                if (can?.Invoke(w, step) == false) continue;
                // Whether the order decides over data as well is for DataSpace to find, which has the data.
                if (orders != null && edge.Taken[0].After is var moved
                    && orders.Undecided(moved, null) is { } kind && brokenSeen.Add(kind))
                    space.Violations.Add(new Violation(kind, kind, moved, [.. space.PathTo(w), step]));
                space.Edges.Add(edge);
                if (space._known.TryGetValue(edge.To, out var to)) edge.To = space._found[to].World;
                else if (space._found.Count >= limit) (space.Truncated, to) = (true, -1);
                else
                {
                    space._known.Add(edge.To, to = space._found.Count);
                    space._found.Add((edge.To, edge, at));
                }
                space._to.Add(to);
                // One state can have so many steps that asking once for each state would be too late.
                bound.Check(model, space._found.Count, at);
            }
            if (!any && !Semantics.Settled(model, w) && !Semantics.AtCapacity(model, w))
                space.Violations.Add(new Violation("deadlock", "NoDeadlock", w, space.PathTo(w)));
        }
        space.Truncated |= orders?.Truncated == true;
        return space;
    }

    public bool Reachable(World w) => _known.TryGetValue(w, out _);

    /// <summary>The shortest path from the initial world to a reachable world.</summary>
    public IReadOnlyList<Step> PathTo(World w) => [.. WayTo(w).Select(e => e.Step)];

    /// <summary>The same with where each step leads.</summary>
    public IReadOnlyList<Edge> WayTo(World w)
    {
        if (!_known.TryGetValue(w, out var end)) return [];
        var steps = 0;
        for (var at = end; _found[at].Parent >= 0; at = _found[at].Parent) steps++;
        var way = new Edge[steps];
        for (var at = end; steps > 0; at = _found[at].Parent) way[--steps] = _found[at].By!;
        return way;
    }

    private IReadOnlyList<LocalTransition>? _transitions;

    /// <summary>The local transitions of the model that some reachable world enables: (machine.action, from, to).</summary>
    public IReadOnlyList<LocalTransition> LocalTransitions() => _transitions ??= [.. Shown().Select(s => s.Of)];

    /// <summary>The same, each with the first step of the search that shows it: its own, or one it follows.</summary>
    public IEnumerable<(Edge By, LocalTransition Of)> Shown()
    {
        if (!Model.HasFollows) return Own().Shown;
        var seen = new HashSet<LocalTransition>();
        return Edges.SelectMany(e => LocalTransition.All(Model, e.Taken).Where(seen.Add).Select(t => (e, t)));
    }

    private (int[] Of, List<(Edge By, LocalTransition Of)> Shown)? _own;

    /// <summary>The steps' own transitions, numbered as the search came to them: the number of each edge's, and the first edge that shows each.</summary>
    private (int[] Of, List<(Edge By, LocalTransition Of)> Shown) Own()
    {
        if (_own is { } done) return done;
        var (of, shown) = (new int[Edges.Count], new List<(Edge By, LocalTransition Of)>());
        var numbers = new Dictionary<LocalTransition, int>();
        // The search takes the same few steps from every world, so what a step led to before is compared with first.
        var byStep = new Dictionary<Step, (int At, List<(string From, string To, int Case, int Number)> Known)>(ReferenceEqualityComparer.Instance);
        for (var e = 0; e < of.Length; e++)
        {
            var edge = Edges[e];
            if (!byStep.TryGetValue(edge.Step, out var step)) byStep[edge.Step] = step = (Model.IndexOf(edge.Step.Instance), []);
            // The state it is in after, and not where the move says: the state of a view follows from its data.
            var (from, to) = (edge.From[step.At], (edge.Brought ? edge.Taken[0].After : edge.To)[step.At]);
            var number = -1;
            foreach (var k in step.Known)
                if (k.From == from && k.To == to && k.Case == edge.Move.Case) number = k.Number;
            if (number < 0)
            {
                var t = LocalTransition.Of(Model, edge);
                if (!numbers.TryGetValue(t, out number))
                {
                    numbers[t] = number = shown.Count;
                    shown.Add((edge, t));
                }
                step.Known.Add((from, to, edge.Move.Case, number));
            }
            of[e] = number;
        }
        _own = (of, shown);
        return (of, shown);
    }

    /// <summary>The first two steps, in the order of the search, that take each pair of transitions one after the other.</summary>
    public IEnumerable<(Edge First, Edge Second)> Pairs()
    {
        var (of, shown) = Own();
        // A table of all there can be is quickest, but grows with the square; past a size only those there are, are kept.
        var table = shown.Count <= 4096 ? new System.Collections.BitArray(shown.Count * shown.Count) : null;
        var set = new HashSet<(int, int)>();
        for (var first = 0; first < of.Length; first++)
        {
            if (_to[first] is not (>= 0 and var at)) continue;
            var end = at + 1 < _out.Count ? _out[at + 1] : Edges.Count;
            for (var second = _out[at]; second < end; second++)
            {
                if (!IsNew(of[first], of[second])) continue;
                yield return (Edges[first], Edges[second]);
            }
        }

        bool IsNew(int first, int second)
        {
            if (table == null) return set.Add((first, second));
            var pair = first * shown.Count + second;
            if (table[pair]) return false;
            return table[pair] = true;
        }
    }

    /// <summary>Declared moves no reachable world enables: dead model text worth a look.</summary>
    public IEnumerable<string> UnreachableMoves()
    {
        var all = LocalTransitions();
        var seen = all.Select(t => (t.Machine, t.Action, t.From)).ToHashSet();
        var taken = all.Select(t => (t.Machine, t.Action, t.Case)).ToHashSet();
        foreach (var m in Model.Machines)
        foreach (var a in m.Actions)
        foreach (var mv in a.Moves)
            if (!seen.Contains((m.Name, a.Name, mv.From)))
                yield return $"{m.Name}.{a.Name}: {mv.From} -> {mv.To}";
        foreach (var m in Model.Machines)
        foreach (var a in m.Actions)
        for (var i = 0; i < a.Cases.Count; i++)
            if (!taken.Contains((m.Name, a.Name, i + 1)))
                yield return $"{m.Name}.{a.Name}: {a.Cases[i]}";
    }
}

/// <summary>A transition at the level a reader thinks in: an action taking one instance from a state to a state.</summary>
public sealed record LocalTransition(string Machine, string Action, string Instance, string From, string To)
{
    /// <summary>What the action's deciding parameters were bound to; empty when none decides.</summary>
    public string With { get; init; } = "";

    /// <summary>The number of the case taken, from 1; 0 for a move.</summary>
    public int Case { get; init; }

    public static LocalTransition Of(Model.Model model, Taken taken)
    {
        var (action, i) = (taken.Step.Action, model.IndexOf(taken.Step.Instance));
        return new LocalTransition(action.Machine, action.Name, taken.Step.Instance, taken.Before[i], taken.After[i]) { With = action.Bound?.ToString() ?? "", Case = taken.Move.Case };
    }

    /// <summary>The step's own transition, without those that follow it.</summary>
    public static LocalTransition Of(Model.Model model, Edge edge) => Of(model, edge.Taken[0]);

    /// <summary>The step's own transition, then those that follow it.</summary>
    public static IReadOnlyList<LocalTransition> All(Model.Model model, IReadOnlyList<Taken> taken) => [.. taken.Select(t => Of(model, t))];

    public static IReadOnlyList<LocalTransition> All(Model.Model model, World before, Step step) => All(model, Semantics.Take(model, before, step.Action, step.Instance));

    public override string ToString() => $"{Action} {Instance}{(With.Length == 0 ? "" : $" with {With}")}: {From} -> {To}{(Case == 0 ? "" : $" (case {Case})")}";
}
