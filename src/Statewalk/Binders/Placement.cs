using Statewalk.Engine;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;

namespace Statewalk.Binders;

public enum ObligationKind { Transition, Refusal, Param, Invariant, Wait, Pair, Browser }

/// <summary>
/// Something the model says that a run has to show: a transition, a refusal, a parameter's value, an invariant, a wait, a browser step
/// (<see cref="BrowserSteps"/>) or, at a level (<see cref="Level"/>), two transitions one after the other.
/// <see cref="Key"/> is the name coverage gives it; <see cref="Reason"/> and
/// <see cref="Code"/> (null when the model names none) are a refusal's. A value that is refused has the reason <c>param</c>.
/// </summary>
public sealed record Obligation(ObligationKind Kind, string Key, string? Reason = null, string? Code = null)
{
    public static readonly string[] KindNames = ["transition", "refusal", "param", "invariant", "wait", "pair", "browser"];

    public static ObligationKind? KindNamed(string name) => Array.IndexOf(KindNames, name) is >= 0 and var i ? (ObligationKind)i : null;

    public string KindName => KindNames[(int)Kind];

    /// <summary>Kind and key: unique over a model.</summary>
    public string Id => IdOf(Kind, Key);

    public static string IdOf(ObligationKind kind, string key) => $"{KindNames[(int)kind]} {key}";
}

/// <summary>What one binder can check: the model explored with only the actions it performs, on the machines it observes.</summary>
public sealed class BinderSpace
{
    public BinderDef Binder { get; }
    public Model.Model Model { get; }
    public StateSpace Space { get; }

    /// <summary>The transitions it can take and see the whole result of, by key, each with the first step that takes it.</summary>
    public IReadOnlyDictionary<string, Edge> Transitions { get; }

    public IReadOnlyDictionary<string, Probe> Refusals { get; }
    public IReadOnlyDictionary<string, Probe> Waits { get; }
    public IReadOnlySet<string> Params { get; }

    /// <summary>
    /// Per invariant it can judge: the transitions here that touch a machine the rule reads, each with the first step that
    /// takes it and leaves the rule something to hold for. The rule is checked once it was judged after every one of them; a rule
    /// nothing here can disturb is not checked here at all.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, Edge>> Invariants { get; }

    private IReadOnlyDictionary<string, (Edge First, Edge Second)>? _pairs;

    /// <summary>The transitions of <see cref="Transitions"/> it can take one after the other, by key, each with the first steps that do. Found when asked for: only a level runs them.</summary>
    public IReadOnlyDictionary<string, (Edge First, Edge Second)> Pairs => _pairs ??= PairsIn(Space, e => Transitions.ContainsKey(LocalTransition.Of(Model, e).ToString()));

    /// <summary>The browser steps it can perform and see the record of.</summary>
    internal IReadOnlyList<Gen.BrowserPath> BrowserPaths => _browser ??= [.. Gen.BrowserPaths.Of(Space, (w, s) => Semantics.HasSurface(s.Action, w[Model.IndexOf(s.Instance)], Binder.Adapter)).Where(p => Semantics.Touches(Model, p.Step.Step.Action).All(Binder.CanObserve))];

    private IReadOnlyList<Gen.BrowserPath>? _browser;

    public static string PairKey(LocalTransition first, LocalTransition second) => $"{first}, then {second}";

    internal static Dictionary<string, (Edge First, Edge Second)> PairsIn(StateSpace space, Func<Edge, bool>? wanted = null)
    {
        // Whether a step is wanted is a matter of its transition, so the first two that are wanted are the first two of their pair.
        var pairs = new Dictionary<string, (Edge, Edge)>(StringComparer.Ordinal);
        foreach (var (first, second) in space.Pairs())
            if (wanted == null || wanted(first) && wanted(second)) pairs.Add(PairKey(LocalTransition.Of(space.Model, first), LocalTransition.Of(space.Model, second)), (first, second));
        return pairs;
    }

    /// <summary>A scenario is a binder's when it performs every step of it and observes every machine it speaks of.</summary>
    public bool Takes(Scenario s) =>
        ScenarioParser.Validate(Model, s).Count == 0 &&
        s.Steps.Select(x => x switch
        {
            GivenStep g => g.Instance,
            NavigateStep n => n.Instance,
            DoStep d => d.Instance,
            ExpectStateStep e => e.Instance,
            _ => null,
        }).All(i => i == null || Binder.CanObserve(Model.MachineOf(i).Name));

    public BinderSpace(BinderDef binder, Model.Model model, SearchBound? bound = null)
    {
        Binder = binder;
        Model = binder.Narrow(model);
        // A move its adapter has no surface for stays in the model (it is allowed, so no refusal is asked), and leads nowhere here.
        Space = StateSpace.Explore(Model, can: (w, s) => Semantics.HasSurface(s.Action, w[Model.IndexOf(s.Instance)], binder.Adapter), bound: bound);
        var taken = new Dictionary<string, Edge>(StringComparer.Ordinal);
        var touches = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var edges = new List<(Edge Edge, string Key)>();
        var follows = Model.HasFollows;
        var shown = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in Space.Edges)
        {
            if (!follows)
            {
                var own = LocalTransition.Of(Model, e);
                edges.Add((e, own.ToString()));
                if (taken.TryAdd(edges[^1].Key, e)) touches[edges[^1].Key] = Semantics.Touches(Model, e.Step.Action, own.From);
                continue;
            }
            // What follows a step is shown by that step, and seen only by who observes all that the step changes. The first
            // such step is kept, or a later one that shows more of the transition.
            var all = e.Taken;
            var changed = Semantics.Touches(Model, all);
            var sees = changed.All(binder.CanObserve);
            DataValues? moved = null;
            for (var at = 0; at < all.Count; at++)
            {
                var key = LocalTransition.Of(Model, all[at]).ToString();
                edges.Add((e, key));
                if (shown.Contains(key)) continue;
                var shows = sees && (at == 0 || Semantics.Shows(Model, all, at, moved ??= Moved(e), i => binder.CanObserve(Model.Instances[i].Machine), i => binder.CanObserve(Model.DataSlots[i].Instance.Machine)));
                if (shows) shown.Add(key);
                if (taken.TryAdd(key, e) || shows || sees && !touches[key].All(binder.CanObserve)) (taken[key], touches[key]) = (e, changed);
            }
        }
        Transitions = taken.Where(t => touches[t.Key].All(binder.CanObserve)).ToDictionary(StringComparer.Ordinal);
        Refusals = Coverage.RefusalProbes(Space).Where(p => !p.NoRoute && Semantics.Touches(Model, p.Step.Action).All(binder.CanObserve)).ToDictionary(p => p.Key, StringComparer.Ordinal);
        Waits = Coverage.WaitProbes(Space).Where(p => Semantics.HasSurface(p.Step.Action, p.InstanceState, binder.Adapter) && Semantics.Touches(Model, p.Step.Action).All(binder.CanObserve)).ToDictionary(p => p.Key, StringComparer.Ordinal);
        var able = Transitions.Values.Select(e => e.Step.Action).ToHashSet();
        Params = able.Where(a => Semantics.Touches(Model, a).All(binder.CanObserve)).SelectMany(a => a.Params.SelectMany(p => Statewalk.Model.Params.Variants(p).Select(v => Coverage.ParamKey(a, p, v.Value)))).ToHashSet(StringComparer.Ordinal);
        var invariants = new Dictionary<string, IReadOnlyDictionary<string, Edge>>(StringComparer.Ordinal);
        foreach (var inv in Model.Invariants)
        {
            var reads = inv.Reads(Model);
            if (!reads.All(binder.CanObserve)) continue;
            var disturb = taken.Keys.Where(t => touches[t].Overlaps(reads)).ToHashSet(StringComparer.Ordinal);
            var after = new Dictionary<string, Edge>(StringComparer.Ordinal);
            foreach (var (e, key) in edges)
                if (disturb.Contains(key) && !after.ContainsKey(key) && Semantics.HasSubject(Model, inv, e.To)) after[key] = e;
            if (after.Count > 0) invariants[inv.Name] = after;
        }
        Invariants = invariants;
    }

    /// <summary>The data the step's action alone leaves on the shortest path, with every parameter at its default: as the scenario for it has it.</summary>
    private DataValues Moved(Edge e)
    {
        var (w, d) = (Model.Initial, Model.InitialData);
        foreach (var s in Space.PathTo(e.From))
        {
            d = DataSemantics.Apply(Model, w, d, s.Action, s.Instance, Defaults(s), null);
            w = Semantics.Apply(Model, w, s.Action, s.Instance)!;
        }
        return DataSemantics.Move(Model, w, d, e.Step.Action, e.Step.Instance, Defaults(e.Step), null);

        static IReadOnlyDictionary<string, object> Defaults(Step s) => Statewalk.Model.Params.Typed(s.Action, Statewalk.Model.Params.Full(s.Action, null));
    }

    public bool CanCheck(Obligation o) => o.Kind switch
    {
        ObligationKind.Transition => Transitions.ContainsKey(o.Key),
        ObligationKind.Refusal => Refusals.ContainsKey(o.Key),
        ObligationKind.Param => Params.Contains(o.Key),
        ObligationKind.Wait => Waits.ContainsKey(o.Key),
        ObligationKind.Pair => Pairs.ContainsKey(o.Key),
        ObligationKind.Browser => BrowserPaths.Any(p => p.Key == o.Key),
        _ => Invariants.ContainsKey(o.Key),
    };
}

/// <summary>An obligation and the binder it goes to; null when no binder can reach it, and then <see cref="Why"/>.</summary>
public sealed record Placed(Obligation Obligation, BinderSpace? At, string? Why = null);

/// <summary>
/// A later binder's own wiring: an action it performs, once allowed and once refused, where no obligation placed there
/// shows it already. <see cref="Obligation"/> is null when the binder never gets to a state that allows the action.
/// </summary>
public sealed record Wiring(BinderSpace At, string Action, bool Refused, Obligation? Obligation);

/// <summary>All that a model says a run has to show, whichever binder shows it.</summary>
public sealed class ModelObligations
{
    private readonly StateSpace _space;
    private readonly Dictionary<string, LocalTransition> _transitions;
    private readonly Dictionary<string, Probe> _refusals, _waits;
    private readonly Lazy<Dictionary<string, (Edge First, Edge Second)>> _pairs;

    public Model.Model Model { get; }
    public IReadOnlyList<Obligation> All { get; }

    /// <summary>The exploration stopped at the state limit: what lies past it is not listed.</summary>
    public bool Truncated => _space.Truncated;

    public ModelObligations(Model.Model model, SearchBound? bound = null)
    {
        Model = model;
        _space = StateSpace.Explore(model, bound: bound);
        _transitions = _space.LocalTransitions().ToDictionary(t => t.ToString(), StringComparer.Ordinal);
        _refusals = Coverage.RefusalProbes(_space).ToDictionary(p => p.Key, StringComparer.Ordinal);
        _waits = Coverage.WaitProbes(_space).ToDictionary(p => p.Key, StringComparer.Ordinal);
        All =
        [
            .. _transitions.Keys.Select(k => new Obligation(ObligationKind.Transition, k)),
            .. _refusals.Values.Select(p => new Obligation(ObligationKind.Refusal, p.Key, p.Reason, p.ExpectedCode())),
            .. Values(model),
            .. _waits.Keys.Select(k => new Obligation(ObligationKind.Wait, k)),
            .. model.Invariants.Select(i => new Obligation(ObligationKind.Invariant, i.Name)),
            .. Coverage.BrowserTargets(_space).Select(k => new Obligation(ObligationKind.Browser, k)),
        ];
        _pairs = new(() => BinderSpace.PairsIn(_space));
    }

    private static IEnumerable<Obligation> Values(Model.Model model) => model.Actions
        .SelectMany(a => a.Params.SelectMany(p => Params.Variants(p).Select(v => new Obligation(ObligationKind.Param, Coverage.ParamKey(a, p, v.Value), v.InDomain ? null : "param"))))
        .DistinctBy(o => o.Key);

    /// <summary>What one level has to show (<see cref="Level.Depth"/>).</summary>
    public IEnumerable<Obligation> At(string level) => level == Level.Ui
        ? All.Where(o => o.Kind is ObligationKind.Transition or ObligationKind.Refusal or ObligationKind.Browser || o is { Kind: ObligationKind.Param, Reason: not null })
        : All.Where(o => o.Kind != ObligationKind.Browser).Concat(_pairs.Value.Keys.Select(k => new Obligation(ObligationKind.Pair, k)));

    /// <summary>Why none of these binders can check the obligation.</summary>
    public string WhyNot(Obligation o, IReadOnlyList<BinderSpace> spaces)
    {
        var binders = spaces.Select(s => s.Binder).ToList();
        string Action(ActionDef a, IReadOnlySet<string> machines)
        {
            var performing = binders.Where(b => b.CanPerform(a)).ToList();
            if (performing.Count == 0) return $"no binder performs {a.Machine}.{a.Name}";
            return performing.Any(b => machines.All(b.CanObserve))
                ? $"no binder that performs {a.Machine}.{a.Name} gets there"
                : $"no binder performs {a.Machine}.{a.Name} and observes {string.Join(", ", machines.Order(StringComparer.Ordinal))}";
        }
        // With what follows it, wherever the action (or this transition of it) is taken.
        HashSet<string> Changed(ActionDef a, HashSet<string> own, LocalTransition? only = null) => !Model.HasFollows ? own :
            [.. own, .. _space.Edges.Where(e => e.Step.Action == a && (only == null || LocalTransition.Of(Model, e) == only))
                .SelectMany(e => Semantics.Touches(Model, e.Taken))];
        ActionDef Def(string machine, string action) => Model.Machine(machine).Actions.First(a => a.Name == action);
        switch (o.Kind)
        {
            case ObligationKind.Transition:
                var t = _transitions[o.Key];
                var a = Def(t.Machine, t.Action);
                if (a.Follows) return $"{a.Machine}.{a.Name} follows by itself, and no binder that gets to what it follows observes all that changes";
                var changed = Changed(a, Semantics.Touches(Model, a, t.From), t);
                // As the binder has it: in a configuration the part that serves the action says whether it has a surface.
                return spaces.Where(s => s.Binder.CanPerform(a) && changed.All(s.Binder.CanObserve)).ToList() is { Count: > 0 } able
                       && able.All(s => !Semantics.HasSurface(s.Model.Machine(a.Machine).Actions.First(x => x.SameAs(a)), t.From, s.Binder.Adapter))
                    ? $"the model gives it no surface on {string.Join(", ", able.Select(s => $"'{s.Binder.Adapter}'"))}"
                    : Action(a, changed);
            case ObligationKind.Refusal:
                var p = _refusals[o.Key];
                return p.NoRoute ? $"the model gives role '{p.Role}' no route to it" : Action(p.Step.Action, Semantics.Touches(Model, p.Step.Action));
            case ObligationKind.Wait:
                var held = _waits[o.Key].Step.Action;
                return Action(held, Semantics.Touches(Model, held));
            case ObligationKind.Pair:
                var both = _pairs.Value[o.Key];
                var lacks = new[] { both.First, both.Second }.Select(e => new Obligation(ObligationKind.Transition, LocalTransition.Of(Model, e).ToString())).FirstOrDefault(x => !spaces.Any(s => s.CanCheck(x)));
                return lacks == null ? "no binder that performs both gets from the one to the other" : $"{lacks.Key}: {WhyNot(lacks, spaces)}";
            case ObligationKind.Param:
                var of = Model.Actions.First(x => o.Key.StartsWith($"{x.Machine}.{x.Name} ", StringComparison.Ordinal));
                return Action(of, Changed(of, Semantics.Touches(Model, of)));
            case ObligationKind.Browser:
                var browser = Model.BrowserSteps.First(x => o.Key == $"{x.Machine}.{x.Name}" || o.Key.StartsWith($"{x.Machine}.{x.Name} in ", StringComparison.Ordinal));
                return binders.Any(b => (b.Level ?? b.Name) == Statewalk.Model.Level.Ui) ? Action(browser, Semantics.Touches(Model, browser)) : "no binder is at the level ui, where the browser is (level=\"ui\")";
            default:
                var reads = Model.Invariants.First(i => i.Name == o.Key).Reads(Model);
                return binders.Any(b => reads.All(b.CanObserve))
                    ? "no binder that observes what it reads does anything to it"
                    : $"no binder observes {string.Join(", ", reads.Order(StringComparer.Ordinal))}";
        }
    }
}

/// <summary>
/// Which binder checks what. Each obligation goes to the first binder of the file that can check it, so a fault that
/// does not exist in domain code moves to the next binder by itself: the domain's binder does not list the action.
/// </summary>
public sealed class Placement
{
    /// <summary>All there is to place, whatever the level asks of it.</summary>
    public ModelObligations Of { get; }

    public Model.Model Model => Of.Model;
    public BinderFile File { get; }
    public IReadOnlyList<BinderSpace> Binders { get; }
    public IReadOnlyList<Placed> Obligations { get; }
    public IReadOnlyList<Wiring> Wirings { get; }

    /// <summary>The level this is, when the model names levels: then the one binder here has to show all that is asked there.</summary>
    public string? Level { get; }

    /// <summary>Some exploration stopped at the state limit: what lies past it is not in the report.</summary>
    public bool Truncated { get; }

    /// <summary>The place rules that decide nothing: no obligation is like that, or an earlier rule takes them all.</summary>
    public IReadOnlyList<PlaceRule> IdleRules { get; }

    public Placement(Model.Model model, BinderFile file) : this(new ModelObligations(model), file)
    {
    }

    /// <param name="of">What there is to place. Several placements of one model share it, so the model is explored once.</param>
    /// <param name="bound">How much memory the searches of the binders may hold.</param>
    public Placement(ModelObligations of, BinderFile file, SearchBound? bound = null)
    {
        Of = of;
        File = file;
        Binders = [.. file.Binders.Select(b => new BinderSpace(b, Model, bound))];
        Truncated = of.Truncated || Binders.Any(b => b.Space.Truncated);
        var used = new HashSet<PlaceRule>();
        Placed Place(Obligation o)
        {
            var start = 0;
            if (file.Rules.FirstOrDefault(r => r.Matches(o)) is { } rule)
            {
                used.Add(rule);
                start = Binders.ToList().FindIndex(b => b.Binder.Name == rule.At);
            }
            if (Binders.Skip(start).FirstOrDefault(b => b.CanCheck(o)) is { } at) return new Placed(o, at);
            return new Placed(o, null, start > 0 && Binders.Any(b => b.CanCheck(o)) ? $"a place rule puts it at '{Binders[start].Binder.Name}', and no binder from there on gets to it" : of.WhyNot(o, Binders));
        }
        Level = file.Binders is [var only] ? file.LevelOf(only) : null;
        Obligations = [.. (Level == null ? of.All : of.At(Level)).Select(Place)];
        IdleRules = [.. file.Rules.Where(r => !used.Contains(r))];
        Wirings = [.. Binders.Skip(1).SelectMany(Wire)];
    }

    private IEnumerable<Wiring> Wire(BinderSpace b)
    {
        var here = Obligations.Where(p => p.At == b).Select(p => p.Obligation.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var a in b.Model.Actions.Where(a => !a.Follows))
        {
            var name = $"{a.Machine}.{a.Name}";
            var allowed = b.Transitions.Where(t => t.Value.Step.Action == a).Select(t => new Obligation(ObligationKind.Transition, t.Key)).ToList();
            if (!allowed.Any(o => here.Contains(o.Id))) yield return new Wiring(b, name, false, allowed.FirstOrDefault());
            // Nothing to refuse (time passing, or an action the model always allows) is no gap in the wiring.
            var refused = b.Refusals.Values.Where(p => p.Step.Action == a).Select(p => new Obligation(ObligationKind.Refusal, p.Key, p.Reason, p.ExpectedCode())).ToList();
            if (refused.Count > 0 && !refused.Any(o => here.Contains(o.Id))) yield return new Wiring(b, name, true, refused[0]);
        }
    }

    public BinderSpace Binder(string name) => Binders.First(b => b.Binder.Name == name);

    /// <summary>What a run of this binder has to do: the obligations placed there and its wiring.</summary>
    public IEnumerable<Obligation> For(BinderSpace b) =>
        Obligations.Where(p => p.At == b).Select(p => p.Obligation).Concat(Wirings.Where(w => w.At == b && w.Obligation != null).Select(w => w.Obligation!));
}
