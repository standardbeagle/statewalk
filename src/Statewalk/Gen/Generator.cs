using System.Text;
using Statewalk.Binders;
using Statewalk.Engine;
using Statewalk.Model;

namespace Statewalk.Gen;

/// <summary>
/// Writes coverage scenarios from the model: every local transition, every pair of consecutive local
/// transitions, every refusal in every reachable world and, for an action with parameters, each
/// parameter's boundary and class values (params.feature, only when the model declares a parameter) and every two
/// values of two parameters together (combinations.feature, only when an action has two); and every
/// attempt that waits (waits.feature, only when a guard is marked <c>waits=#true</c>); and each browser step a state or a sending
/// action supports (browser.feature, only when the model declares one, see <see cref="BrowserPaths"/>).
/// Each scenario spells out the model's
/// shortest path as Do lines, so what runs is reviewable text, not a search at run time.
/// A transition, pair or in-domain value whose end looks like another state goes on until the two differ (<see cref="LookAlikes"/>).
/// </summary>
public static class Generator
{
    public sealed record Generated(string FileName, string Text, int Scenarios)
    {
        /// <summary>The same on every system: the files are committed, and compared.</summary>
        public string Text { get; } = Text.ReplaceLineEndings("\n");

        /// <summary>For the file that combines values: what it did not try. Null for the others, which leave nothing out.</summary>
        public NotCombined? NotCombined { get; init; }
    }

    public const int DefaultCombinations = 200, DefaultSeed = 1;

    /// <param name="combinations">The most scenarios that combine the values of one action's parameters.</param>
    /// <param name="seed">Which of the equally good combinations are chosen; the same seed gives the same files.</param>
    /// <param name="bound">How much memory the search may hold.</param>
    /// <param name="browserPairs">Also writes each browser step with every step before and after it.</param>
    public static IReadOnlyList<Generated> Generate(Model.Model model, int combinations = DefaultCombinations, int seed = DefaultSeed, SearchBound? bound = null, bool browserPairs = false)
    {
        var space = StateSpace.Explore(model, bound: bound);
        var alike = new LookAlikes(space);
        var files = new List<Generated> { Transitions(model, space, alike), Pairs(model, space, alike), RefusalsPerState(model, space) };
        if (model.Actions.Any(a => a.RequiresWaits)) files.Add(Waits(model, space));
        if (model.Actions.Any(a => a.Params.Count > 0)) files.Add(ParamValues(model, space, alike));
        if (model.Actions.Any(a => a.Params.Count > 1)) files.Add(Combined(model, space, alike, combinations, seed));
        if (!model.BrowserSteps.Any()) return files;
        files.Add(Browser(model, space, alike));
        if (browserPairs) files.Add(PairsWithBrowser(model, space, alike));
        return files;
    }

    /// <summary>
    /// What one binder has to show, by paths of the actions it performs: the transitions, refusals and parameter values
    /// placed there, its wiring, and every transition after which an invariant placed there has to be judged; at a level, the pairs too.
    /// </summary>
    /// <param name="shown">The obligations (<see cref="Obligation.Id"/>) something else shows already.</param>
    public static Generated ForBinder(Placement placement, BinderSpace b, IReadOnlySet<string>? shown = null)
    {
        var sb = Header(b.Model, $"binder {b.Binder.Name}", placement.Level is { } level ? $"Level {level}: {Level.Depth(level)}, reached by the actions it performs." : "What is placed at this binder, reached by the actions it performs.");
        var wanted = placement.For(b).Where(o => shown?.Contains(o.Id) != true).ToList();
        HashSet<string> Keys(ObligationKind k) => wanted.Where(o => o.Kind == k).Select(o => o.Key).ToHashSet(StringComparer.Ordinal);
        var steps = new HashSet<Edge>(ReferenceEqualityComparer.Instance);
        foreach (var t in Keys(ObligationKind.Transition)) steps.Add(b.Transitions[t]);
        foreach (var rule in Keys(ObligationKind.Invariant)) steps.UnionWith(b.Invariants[rule].Values);
        var names = new HashSet<string>(StringComparer.Ordinal);
        var refusals = Keys(ObligationKind.Refusal);
        var values = Keys(ObligationKind.Param);
        var alike = new LookAlikes(b.Space, b.Binder.CanObserve);
        var count = 0;
        foreach (var e in b.Space.Edges.Where(steps.Contains))
        {
            var name = LocalTransition.Of(b.Model, e).ToString();
            sb.AppendLine($"Scenario: {(names.Add(name) ? name : $"{name} when {e.From.Describe(b.Model)}")}");
            WritePath(sb, b.Model, b.Space.WayTo(e.From).Append(e), b.Binder.CanObserve, alike);
            sb.AppendLine();
            count++;
        }
        foreach (var pair in Keys(ObligationKind.Pair))
        {
            var (first, second) = b.Pairs[pair];
            sb.AppendLine($"Scenario: {pair}");
            WritePath(sb, b.Model, b.Space.WayTo(first.From).Append(first).Append(second), b.Binder.CanObserve, alike);
            sb.AppendLine();
            count++;
        }
        var browser = Keys(ObligationKind.Browser);
        count += WriteBrowser(sb, b.Model, b.BrowserPaths.Where(p => browser.Contains(p.Key)), alike, b.Binder.CanObserve);
        foreach (var w in b.Space.States)
        {
            var probes = Refusals.In(b.Model, w).Where(p => refusals.Remove(p.Key)).ToList();
            if (probes.Count == 0) continue;
            sb.AppendLine($"Scenario: refusals when {w.Describe(b.Model)}");
            WritePath(sb, b.Model, b.Space.WayTo(w), b.Binder.CanObserve);
            foreach (var p in probes) WriteProbe(sb, p);
            sb.AppendLine();
            count++;
        }
        count += WriteWaits(sb, b.Model, b.Space, Keys(ObligationKind.Wait).Contains, b.Binder.CanObserve);
        foreach (var a in b.Model.Actions.Where(a => a.Params.Count > 0))
            if (b.Transitions.Values.FirstOrDefault(e => e.Step.Action.SameAs(a)) is { } edge)
                count += WriteParams(sb, b.Space, alike, a, edge, values.Contains, b.Binder.CanObserve);
        return new Generated($"binder-{b.Binder.Name}.feature", sb.ToString(), count);
    }

    /// <summary>
    /// The path the exploration already found, the one <see cref="Planner.ToWorld"/> would search for again: a search
    /// for every scenario makes a large model's scenarios cost the square of its worlds.
    /// </summary>
    internal static IReadOnlyList<Step> PathTo(StateSpace space, World to) => [.. space.PathTo(to).Select(s => WithActor(space.Model, s))];

    /// <summary>
    /// For each action with parameters, at the first world the model reaches where it is enabled: one
    /// scenario per value of each parameter (<see cref="Params.Variants"/>), the others at their default.
    /// An in-domain value is performed; an out-of-domain one (only for a parameter that names its refusal)
    /// is expected refused with that code.
    /// </summary>
    private static Generated ParamValues(Model.Model model, StateSpace space, LookAlikes alike)
    {
        var sb = Header(model, "parameter values", "One scenario per parameter value: the domain's boundaries and one value of each class, and past each bound when the spec names the refusal.");
        var count = 0;
        foreach (var a in model.Actions.Where(a => a.Params.Count > 0))
        {
            var edge = space.Edges.FirstOrDefault(e => e.Step.Action.SameAs(a));
            if (edge == null) continue;
            count += WriteParams(sb, space, alike, a, edge, _ => true);
        }
        return new Generated("params.feature", sb.ToString(), count);
    }

    /// <summary>
    /// For each action with two parameters or more: every two of their values together at least once, but for those params.feature has
    /// already. Each value is performed or, one per scenario at most, expected refused as there.
    /// </summary>
    private static Generated Combined(Model.Model model, StateSpace space, LookAlikes alike, int budget, int seed)
    {
        var sb = Header(model, "combined parameter values", $"Every two values of an action's parameters together at least once, at most one of them outside its domain (at most {budget} scenarios per action, seed {seed}).");
        var count = 0;
        var not = NotCombined.None;
        foreach (var a in model.Actions.Where(a => a.Params.Count > 1))
        {
            var shown = space.Edges.FirstOrDefault(e => e.Step.Action.SameAs(a)) is { } first ? ParamPayloads(space, a, first).Select(p => p.Payload).ToList() : [];
            var (payloads, missed) = new Combinations(space, a, seed).Choose(shown, budget);
            not += missed;
            count += payloads.Count;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in payloads)
            {
                var unusual = a.Params.Select((x, k) => (Param: x, Value: p.Values[k])).Where(x => x.Value != x.Param.Default).Select(x => $"{x.Param.Name}={Show(x.Value)}").ToList();
                var name = $"{a.Machine}.{a.Name} {(unusual.Count == 0 ? "all at their default" : string.Join(", ", unusual))}{(p.Outside == null ? "" : $" ({p.Outside.Name} refused)")}";
                WritePayload(sb, space, alike, a, p, names.Add(name) ? name : $"{name} ({Evidence.Sha(string.Join('\n', p.Values))[..8]})");
            }
        }
        return new Generated("combinations.feature", sb.ToString(), count) { NotCombined = not };
    }

    /// <summary>One payload per value of each of the action's parameters, at the step's world, or at the first where the model allows it when the value decides that.</summary>
    private static IEnumerable<(ParamDef Param, string Value, string Class, Payload Payload)> ParamPayloads(StateSpace space, ActionDef a, Edge first)
    {
        var deciding = space.Model.DecidingParams(a);
        foreach (var p in a.Params)
        foreach (var (value, cls, inDomain) in Params.Variants(p))
        {
            var edge = !inDomain || !deciding.Contains(p) ? first : space.Edges.FirstOrDefault(e => e.Step.Action.SameAs(a) && Params.TextOf(e.Step.Action, p) == value);
            // Allowed nowhere: its refusals are in refusals.feature.
            if (edge == null) continue;
            yield return (p, value, cls, new Payload(edge, [.. a.Params.Select(x => x == p ? value : Params.TextOf(edge.Step.Action, x))], inDomain ? null : p));
        }
    }

    /// <summary>One scenario per wanted value of each of the action's parameters (<see cref="Runner.Coverage.ParamKey"/>).</summary>
    private static int WriteParams(StringBuilder sb, StateSpace space, LookAlikes alike, ActionDef a, Edge first, Func<string, bool> wanted, Func<string, bool>? observes = null)
    {
        var count = 0;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (p, value, cls, payload) in ParamPayloads(space, a, first).Where(x => wanted(Runner.Coverage.ParamKey(a, x.Param, x.Value))))
        {
            // Two long values can be cut to the same words; the second is told apart by its digest.
            var name = $"{a.Machine}.{a.Name} {p.Name}={Show(value)} ({cls}";
            WritePayload(sb, space, alike, a, payload, names.Add(name) ? $"{name})" : $"{name}, {Evidence.Sha(value)[..8]})", observes);
            count++;
        }
        return count;
    }

    /// <summary>One scenario: the way to the payload's world, the action with its values, and where that leads or how it is refused.</summary>
    private static void WritePayload(StringBuilder sb, StateSpace space, LookAlikes alike, ActionDef a, Payload payload, string name, Func<string, bool>? observes = null)
    {
        var (model, edge) = (space.Model, payload.At);
        var step = WithActor(model, edge.Step);
        sb.AppendLine($"Scenario: {name}");
        WritePath(sb, model, space.WayTo(edge.From), observes);
        sb.AppendLine($"  Do {a.Name} on {step.Instance} as {step.Actor} with {string.Join(", ", a.Params.Zip(payload.Values, (p, v) => $"{p.Name}={v}"))}");
        if (payload.Outside == null)
        {
            sb.AppendLine($"  Expect {step.Instance} is {edge.To[model.IndexOf(step.Instance)]}");
            WriteOn(sb, model, edge.To, alike, observes);
        }
        else sb.AppendLine($"  Expect refused {payload.Outside.Refusal}");
        sb.AppendLine();
    }

    private static string Show(string value) => value.Length == 0 ? "''" : value.Length > 24 ? $"{value[..8]}…({value.Length} chars)" : value;

    private static Generated Transitions(Model.Model model, StateSpace space, LookAlikes alike)
    {
        var sb = Header(model, "every transition", "One scenario per local transition (action, instance, from, to), reached by the shortest path.");
        var count = 0;
        foreach (var (e, t) in space.Shown())
        {
            var own = LocalTransition.Of(model, e);
            sb.AppendLine($"Scenario: {t}{(t == own ? "" : $", follows {own}")}");
            WritePath(sb, model, space.WayTo(e.From).Append(e), alike: alike);
            sb.AppendLine();
            count++;
        }
        return new Generated("transitions.feature", sb.ToString(), count);
    }

    private static Generated Pairs(Model.Model model, StateSpace space, LookAlikes alike)
    {
        var sb = Header(model, "every transition pair", "One scenario per pair of local transitions that can happen one after the other.");
        var count = 0;
        foreach (var (first, second) in space.Pairs())
        {
            sb.AppendLine($"Scenario: {LocalTransition.Of(model, first)}, then {LocalTransition.Of(model, second)}");
            WritePath(sb, model, space.WayTo(first.From).Append(first).Append(second), alike: alike);
            sb.AppendLine();
            count++;
        }
        return new Generated("pairs.feature", sb.ToString(), count);
    }

    private static Generated Browser(Model.Model model, StateSpace space, LookAlikes alike)
    {
        var sb = Header(model, "browser steps", "One scenario per state and browser step it supports, and per action that sends: pressed twice, and sent again after going back.");
        var count = WriteBrowser(sb, model, BrowserPaths.Of(space), alike);
        return new Generated("browser.feature", sb.ToString(), count);
    }

    private static int WriteBrowser(StringBuilder sb, Model.Model model, IEnumerable<BrowserPath> paths, LookAlikes alike, Func<string, bool>? observes = null)
    {
        var count = 0;
        foreach (var p in paths)
        {
            sb.AppendLine($"Scenario: {p.Key}");
            WritePath(sb, model, [.. p.Way, p.Step], observes, alike);
            sb.AppendLine();
            count++;
        }
        return count;
    }

    private static Generated PairsWithBrowser(Model.Model model, StateSpace space, LookAlikes alike)
    {
        var sb = Header(model, "browser steps in pairs", "One scenario per browser step and step that can come right before or after it.");
        var count = 0;
        foreach (var (name, way) in BrowserPaths.Pairs(space))
        {
            sb.AppendLine($"Scenario: {name}");
            WritePath(sb, model, way, alike: alike);
            sb.AppendLine();
            count++;
        }
        return new Generated("browser-pairs.feature", sb.ToString(), count);
    }

    private static Generated RefusalsPerState(Model.Model model, StateSpace space)
    {
        var sb = Header(model, "refusals in every state", "One scenario per reachable world: every attempt the model forbids there is refused and changes nothing.");
        var (count, lines) = (0, new Lines(model));
        foreach (var w in space.States)
        {
            var any = false;
            foreach (var p in Refusals.In(model, w))
            {
                if (!any)
                {
                    sb.AppendLine($"Scenario: refusals when {w.Describe(model)}");
                    foreach (var e in space.WayTo(w)) sb.Append(lines.Of(e));
                }
                any = true;
                sb.Append(lines.Of(p));
            }
            if (!any) continue;
            sb.AppendLine();
            count++;
        }
        return new Generated("refusals.feature", sb.ToString(), count);
    }

    private static Generated Waits(Model.Model model, StateSpace space)
    {
        var sb = Header(model, "every wait", "One scenario per attempt that has to wait, at the first world where it does: it is neither performed nor refused, and changes nothing.");
        var count = WriteWaits(sb, model, space, _ => true);
        return new Generated("waits.feature", sb.ToString(), count);
    }

    /// <summary>One scenario per wanted wait, since each leaves a call open and nothing can follow it.</summary>
    private static int WriteWaits(StringBuilder sb, Model.Model model, StateSpace space, Func<string, bool> wanted, Func<string, bool>? observes = null)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var w in space.States)
        foreach (var p in Refusals.WaitsIn(model, w).Where(p => wanted(p.Key) && seen.Add(p.Key)))
        {
            sb.AppendLine($"Scenario: {p.Step.Action.Machine}.{p.Step.Action.Name} {p.Step.Instance} waits when {w.Describe(model)}");
            WritePath(sb, model, space.WayTo(w), observes);
            sb.AppendLine($"  Do {p.Step.Action.Name} on {p.Step.Instance} as {p.Step.Actor}{Args(p.Step.Action)}");
            sb.AppendLine("  Expect waiting");
            sb.AppendLine();
        }
        return seen.Count;
    }

    /// <summary>
    /// The text of steps and probes, each made once: over all the states of a model the same few come again and again. A search and its refusals share
    /// their <see cref="Step"/>s, so those tell them apart.
    /// </summary>
    private sealed class Lines(Model.Model model)
    {
        private readonly Dictionary<Step, string> _probes = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<Step, List<(string To, string Text)>> _steps = new(ReferenceEqualityComparer.Instance);

        public string Of(Probe p) => _probes.TryGetValue(p.Step, out var known) ? known : _probes[p.Step] = Written(sb => WriteProbe(sb, p));

        public string Of(Edge e)
        {
            // What followed can differ from one world to another.
            if (e.Brought) return Written(sb => WritePath(sb, model, [e]));
            if (!_steps.TryGetValue(e.Step, out var texts)) _steps[e.Step] = texts = [];
            var to = e.To[model.IndexOf(e.Step.Instance)];
            foreach (var t in texts)
                if (t.To == to) return t.Text;
            var text = Written(sb => WritePath(sb, model, [e]));
            texts.Add((to, text));
            return text;
        }

        private static string Written(Action<StringBuilder> write)
        {
            var sb = new StringBuilder();
            write(sb);
            return sb.ToString();
        }
    }

    private static void WriteProbe(StringBuilder sb, Probe p)
    {
        sb.AppendLine($"  Do {p.Step.Action.Name} on {p.Step.Instance} as {p.Step.Actor}{Args(p.Step.Action)}   # forbidden: {p.Reason}");
        sb.AppendLine("  Expect refused");
    }

    private static Step WithActor(Model.Model model, Step s) => s.Actor != null ? s : s with { Actor = Semantics.ActorsFor(model, s.Action).First().Name };

    /// <summary>The steps, each with where it led. With <paramref name="observes"/>, what follows a step is expected only of the machines it lets through; with <paramref name="alike"/>, it goes on from an end that looks like another.</summary>
    private static void WritePath(StringBuilder sb, Model.Model model, IEnumerable<Edge> way, Func<string, bool>? observes = null, LookAlikes? alike = null)
    {
        World? end = null;
        foreach (var e in way)
        {
            end = e.To;
            sb.AppendLine($"  Do {e.Step.Action.Name} on {e.Step.Instance} as {WithActor(model, e.Step).Actor}{Args(e.Step.Action)}");
            Expect(e.Step.Instance);
            if (!e.Brought) continue;
            foreach (var instance in e.Taken.Skip(1).Where(t => observes?.Invoke(t.Step.Action.Machine) != false).Select(t => t.Step.Instance).Distinct().Where(i => i != e.Step.Instance)) Expect(instance);
        }
        if (alike != null) WriteOn(sb, model, end!, alike, observes);

        void Expect(string instance) => sb.AppendLine($"  Expect {instance} is {end[model.IndexOf(instance)]}");
    }

    /// <summary>The further steps that show the product is in the state the scenario ended in, and not in one that looks the same.</summary>
    private static void WriteOn(StringBuilder sb, Model.Model model, World end, LookAlikes alike, Func<string, bool>? observes)
    {
        var way = alike.From(end);
        if (way.Steps.Count == 0) return;
        sb.AppendLine($"  # goes on, since {string.Join("; ", way.Tells)}");
        WritePath(sb, model, way.Steps, observes);
    }

    private static string Args(ActionDef a) => a.Params.Count == 0 ? "" : " with " + string.Join(", ", a.Params.Select(p => $"{p.Name}={Params.TextOf(a, p)}"));

    private static StringBuilder Header(Model.Model model, string what, string note)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Generated by statewalk gen from {Path.GetFileName(model.SourceFile)}: {note}");
        sb.AppendLine("# Regenerate rather than edit.");
        sb.AppendLine($"Feature: {model.Name}: {what}");
        sb.AppendLine();
        return sb;
    }
}
