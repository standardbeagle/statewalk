using Statewalk.Engine;
using Statewalk.Model;

namespace Statewalk.Spaces;

/// <summary>What the check of a spanning rule in its home showed.</summary>
/// <param name="Problems">Why it fails; empty when it holds.</param>
/// <param name="Looked">Per spanned space, over how many of its moves the home was compared with it, and whether those were all.</param>
public sealed record SpanningCheck(IReadOnlyList<string> Problems, IReadOnlyList<(string Space, int Moves, bool All)> Looked);

/// <summary>
/// Rules that span state spaces: each has a home, a small model that holds the parts of every flow the rule depends on. The home has to allow all
/// that the full models allow, so that what holds in it holds in them.
/// </summary>
public static class SpanningRules
{
    /// <param name="home">The home's exploration; null when the rule has no home in the file.</param>
    /// <param name="spans">The spanned spaces, explored as far as was looked.</param>
    public static SpanningCheck Check(RuleDef rule, ModelCheck? home, IReadOnlyList<VariantCheck> variants, IReadOnlyList<(string Space, StateSpace Explored)> spans)
    {
        if (rule.Home == null) return new([$"{rule.Name} spans {string.Join(" and ", rule.Spans)} and has no home: name a small space that has the parts of both (home=)"], []);
        if (home == null) return new([$"{rule.Name}: its home '{rule.Home}' is no space of this file, so nothing checks the rule"], []);
        var model = home.Model;
        if (model.Invariants.FirstOrDefault(i => i.Name == rule.Name) is not { } invariant) return new([$"{rule.Name}: its home '{rule.Home}' has no invariant of that name"], []);

        var problems = new List<string>();
        foreach (var name in ReadBy(model, invariant).Where(n => !spans.Any(s => Has(s.Explored.Model, n))))
            problems.Add($"{rule.Name} reads {name}, which none of {string.Join(", ", rule.Spans)} has");
        // Such a field is in no state, so no state of a full model could be held against the home's.
        foreach (var name in ReadBy(model, invariant).Where(n => n.Contains('.') && model.DataSlots.Where((s, i) => $"{s.Field.Machine}.{s.Field.Name}" == n && !model.IsFact(i)).Any()))
            problems.Add($"{rule.Name} reads {name}, which decides nothing in {rule.Home}: the home cannot be compared with the spaces it stands for");
        var looked = new List<(string, int, bool)>();
        foreach (var (space, explored) in spans)
        {
            var (drifted, moves) = Drift(rule, home.Space, space, explored);
            problems.AddRange(drifted);
            looked.Add((space, moves, !SpaceSize.IsCutOff(explored)));
        }
        foreach (var a in model.Actions.Where(a => !spans.Any(s => Flow(model, s.Explored.Model).Contains(Name(a)))))
            problems.Add($"{rule.Home} has {Name(a)}, which none of {string.Join(", ", rule.Spans)} has");
        var breaking = variants.Where(v => v.Breaking(rule.Name) != null).ToList();
        foreach (var ((space, _), flow) in spans.Zip(Flows(model, [.. spans.Select(s => s.Explored.Model)])))
        {
            if (flow.Count == 0) problems.Add($"'{space}' has no step in {rule.Home} that no other spanned space has: nothing tells its flow apart");
            else if (!breaking.Any(v => Changed(model, v.Check.Model).Any(flow.Contains)))
                problems.Add($"no variant of {rule.Home} changes a step of '{space}' and breaks {rule.Name}: nothing shows that the rule depends on it");
        }
        return new(problems, looked);
    }

    /// <summary>The actions of the home that are a spanned model's.</summary>
    public static IReadOnlySet<string> Flow(Model.Model home, Model.Model spanned) => home.Actions.Select(Name).Intersect(spanned.Actions.Select(Name)).ToHashSet(StringComparer.Ordinal);

    /// <summary>Per spanned model, the actions of the home that are its alone: a step two flows share is a sign of neither.</summary>
    public static IReadOnlyList<IReadOnlySet<string>> Flows(Model.Model home, IReadOnlyList<Model.Model> spanned)
    {
        var all = spanned.Select(m => Flow(home, m)).ToList();
        return [.. all.Select((f, k) => f.Where(a => !all.Where((_, o) => o != k).Any(o => o.Contains(a))).ToHashSet(StringComparer.Ordinal))];
    }

    private static string Name(ActionDef a) => $"{a.Machine}.{a.Name}";

    /// <summary>What a rule reads, as <c>Machine</c> or <c>Machine.field</c>.</summary>
    internal static IEnumerable<string> ReadBy(Model.Model model, InvariantDef rule) =>
        SpaceSize.MachinesIn(model, rule.Expr).Concat(rule.Machine == null ? [] : [rule.Machine])
            .Concat(rule.Expr.Names().Where(n => n.Kind == "field").Select(n => n.Scope is null or "self" ? $"{rule.Machine}.{n.Name}" : model.IndexOf(n.Scope) >= 0 ? $"{model.MachineOf(n.Scope).Name}.{n.Name}" : null).OfType<string>()).Distinct();

    private static bool Has(Model.Model model, string name) =>
        name.Split('.') is var parts && model.Machines.FirstOrDefault(m => m.Name == parts[0]) is { } m && (parts.Length == 1 || m.Fields.Any(f => f.Name == parts[1]));

    /// <summary>The actions a variant has otherwise, or not at all.</summary>
    private static IEnumerable<string> Changed(Model.Model model, Model.Model variant)
    {
        static string Says(ActionDef a) => string.Join('\n', new[] { a.RequiresText ?? "", string.Join(' ', a.Roles) }
            .Concat(a.Moves.Select(m => $"{m.From}>{m.To} {string.Join(';', m.DataOps)} {string.Join(';', m.Effects.Select(e => $"{e.Instance}{e.Machine}{e.From}{e.To}"))}"))
            .Concat(a.Cases.Select(c => $"{c} {c.To} {string.Join(';', c.DataOps)} {string.Join(';', c.Effects.Select(e => $"{e.Instance}{e.Machine}{e.From}{e.To}"))}"))
            .Append(string.Join(';', a.DataOps)).Append(string.Join(';', a.Effects.Select(e => $"{e.Instance}{e.Machine}{e.From}{e.To}"))));
        var there = variant.Actions.ToDictionary(Name, Says);
        return model.Actions.Where(a => !there.TryGetValue(Name(a), out var says) || says != Says(a)).Select(Name);
    }

    /// <summary>
    /// Judges the rule in each state of a spanned space, and makes each of its moves in the home: the acting record and all that both have are as the full model has them, and the home has to allow
    /// the move with the same result, whatever the records are doing that only the home has. A move that changes nothing of the home's needs no counterpart.
    /// </summary>
    private static (IReadOnlyList<string> Problems, int Moves) Drift(RuleDef rule, StateSpace small, string space, StateSpace full)
    {
        var home = small.Model;
        var alone = Alone(small, full.Model);
        var problems = new List<string>();
        var told = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in home.DataSlots.Where((_, i) => home.IsFact(i)).Select(s => s.Field).Distinct())
            if (full.Model.DataSlots.Where((x, i) => x.Field.Machine == s.Machine && x.Field.Name == s.Name && !full.Model.IsFact(i)).Any() && Changes(full.Model, s))
                problems.Add($"{space} changes {s.Machine}.{s.Name} and decides nothing by it, so its states do not show it to {rule.Home}: give {space} a rule that reads it");
        var known = new Dictionary<(World, string), string?>();
        var judged = new HashSet<World>();
        var edges = MovesOf(full);
        foreach (var edge in edges)
        {
            var action = edge.Step.Action;
            // The home may have fewer instances: one that it lacks acts as the first it has.
            var acting = edge.Step.Instance;
            var stand = home.IndexOf(acting) >= 0 && home.MachineOf(acting).Name == action.Machine ? acting : home.Machines.FirstOrDefault(m => m.Name == action.Machine)?.Instances.FirstOrDefault()?.Name;
            World? In(World w, World rest) => Seen(rule, home, full.Model, w, acting, stand, rest);
            if (In(edge.From, home.Initial) is not { } before || In(edge.To, home.Initial) is not { } after)
            {
                if (told.Add($"{Name(action)} state")) problems.Add($"{space} and {rule.Home} have drifted: {edge.Step} is between states {rule.Home} does not have ({edge.From.Describe(full.Model)}); say which it takes them for (state \"Machine.State\" as=)");
                continue;
            }
            if (judged.Add(after) && Semantics.Broken(home, after).Any(i => i.Name == rule.Name) && told.Add("broken"))
                problems.Add($"{rule.Name} breaks in a state of {space}: {edge.To.Describe(full.Model)}, after {edge.Step}");
            if (before.Equals(after)) continue;
            var key = (before, $"{edge.Step with { Instance = stand ?? acting, Actor = null }}|{after}");
            if (!known.TryGetValue(key, out var why)) 
            {
                why = null;
                foreach (var rest in alone.TakeWhile(_ => why == null))
                    if (In(edge.From, rest) is { } from && In(edge.To, rest) is { } to) why = Differs(home, edge.Step, stand, from, to);
                known[key] = why;
            }
            if (why != null && told.Add($"{Name(action)} {why.Split(':')[0]}"))
                problems.Add($"{space} and {rule.Home} have drifted: {space} allows {edge.Step} when {edge.From.Describe(full.Model)}, and {rule.Home} {why}");
        }
        return (problems, edges.Count);
    }

    /// <summary>
    /// The explored moves. The first states of a space that is cut off are the ones near its start, where many records have done little; walks go to where one has done much.
    /// </summary>
    private static IReadOnlyList<Edge> MovesOf(StateSpace full)
    {
        if (!SpaceSize.IsCutOff(full)) return full.Edges;
        const int walks = 200, steps = 40;
        var walking = new Walks(full.Model, 1, steps);
        return [.. full.Edges, .. Enumerable.Range(1, walks).SelectMany(k => ScenarioText.Walk(full.Model, walking.Walk(k, "walk")))
            .Where(a => a.Attempt.Expect == Runner.Expected.Done)
            .Select(a => new Edge(Semantics.Take(full.Model, a.At, a.Attempt.Step.Action, a.Attempt.Step.Instance)))];
    }

    private static bool Changes(Model.Model model, FieldDef field) =>
        model.Actions.Any(a => a.AllDataOps.Any(o => o.Kind != "keep" && o.Field == field.Name && (o.Instance == null ? a.Machine : model.MachineOf(o.Instance).Name) == field.Machine));

    private static string? Differs(Model.Model home, Step step, string? stand, World before, World after)
    {
        if (stand == null || home.Machine(step.Action.Machine).Actions.FirstOrDefault(a => a.Name == step.Action.Name) is not { } own) return $"has no {Name(step.Action)}, though it changes what {home.Name} looks at";
        var args = own.Params.Where(p => step.Action.Params.Any(x => x.Name == p.Name)).ToDictionary(p => p.Name, p => Params.TextOf(step.Action, p));
        // The home may have a smaller range to explore less; the step is judged with the value it has, inside the range or not.
        var decides = home.DecidingParams(own).Select(p => (p.Name, Value: Params.Value(p, args.GetValueOrDefault(p.Name) ?? p.Default!)!)).ToList<(string, object)>();
        if (home.ReadsActor(own)) decides.Insert(0, (ActionDef.Actor, step.Actor ?? step.Action.BoundActor ?? Semantics.ActorsFor(home, own).First().Name));
        var bound = decides.Count == 0 ? own : own with { Bound = new ArgValues(decides) };
        if (!Semantics.Enabled(home, before, bound, stand)) return $"does not: {(own.RequiresText is { } requires && Semantics.MoveIn(home, before, bound, stand) != null ? $"it requires {requires}" : $"it has no such move from {before[home.IndexOf(stand)]}")}";
        var result = Semantics.Apply(home, before, bound, stand)!;
        return result.Equals(after) ? null : $"ends otherwise: {result.Describe(home)}, not {after.Describe(home)}";
    }

    /// <summary>
    /// The states of the home that differ in what the full model lacks, its first state first: one for each way those records and fields can be. What else may be so at the time the full model
    /// does not say, and so the home may not make a step depend on it.
    /// </summary>
    private static List<World> Alone(StateSpace small, Model.Model full)
    {
        var home = small.Model;
        var records = Enumerable.Range(0, home.Instances.Count).Where(i => full.IndexOf(home.Instances[i].Name) is var j && (j < 0 || full.Instances[j].Machine != home.Instances[i].Machine)).ToList();
        var fields = Enumerable.Range(0, home.DataSlots.Count).Where(s => home.IsFact(s) && full.SlotOf(home.DataSlots[s].Instance.Name, home.DataSlots[s].Field.Name) < 0).ToList();
        return [.. small.States.DistinctBy(w => string.Join('|', records.Select(i => w[i]).Concat(fields.Select(s => $"{w.Facts?[s]}"))))];
    }

    /// <summary>
    /// A state of the full model as the home has it: every record and field both have, the acting one in the place of its stand-in. What only the home has
    /// is as in <paramref name="rest"/>. Null when the full model is in a state the home does not know.
    /// </summary>
    private static World? Seen(RuleDef rule, Model.Model home, Model.Model full, World w, string acting, string? stand, World rest)
    {
        var states = rest.States.ToArray();
        var facts = rest.Facts;
        for (var i = 0; i < home.Instances.Count; i++)
        {
            var own = home.Instances[i];
            var from = full.IndexOf(own.Name == stand ? acting : own.Name);
            if (from < 0 || full.Instances[from].Machine != own.Machine) continue;
            var state = rule.Same.GetValueOrDefault($"{own.Machine}.{w[from]}") ?? w[from];
            if (!home.Machine(own.Machine).HasState(state)) return null;
            states[i] = state;
            foreach (var f in home.Machine(own.Machine).Fields)
                if (facts != null && home.SlotOf(own.Name, f.Name) is var slot && home.IsFact(slot) && full.SlotOf(full.Instances[from].Name, f.Name) is >= 0 and var there
                    // One that nothing reads there is in no state, and has its first value as long as nothing changes it.
                    && (full.IsFact(there) ? w.Facts?[there] : full.Instances[from].InitialOf(full.DataSlots[there].Field)) is { } value and not Unknown)
                    facts = facts.With(slot, value);
        }
        var seen = Semantics.Viewed(home, new World(states, facts));
        return seen.States.Contains("?") ? null : seen;
    }
}
