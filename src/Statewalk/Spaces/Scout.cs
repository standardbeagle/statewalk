using Statewalk.Engine;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;

namespace Statewalk.Spaces;

/// <summary>A short path of the scout's model that is worth the product's time. <paramref name="Last"/> is what to try at its end, allowed or not.</summary>
/// <param name="Case">What makes two paths of a reason the same case.</param>
internal sealed record Thorny(string Reason, string Case, string Why, Func<IReadOnlyList<Step>> Way, IReadOnlyList<Step> Last);

/// <summary>A scouted path in the driven model, or why there is none.</summary>
/// <param name="Rank">From 1, over all reasons.</param>
public sealed record ScoutedPath(int Rank, string Reason, string Why, IReadOnlyList<string> Steps, Scenario? Scenario, string? Unmapped);

/// <summary>
/// Looks through a small conceptual model for the paths where a product is likely to be wrong, and says them in the steps of the model
/// that is driven. Exploring costs microseconds a step and driving milliseconds, so the looking is done here.
/// </summary>
public static class Scout
{
    /// <summary>The reasons a path is thorny, in the order they take turns in the list.</summary>
    public static readonly IReadOnlyList<string> Reasons = ["variant", "rule", "contention", "look-alike", "rare"];

    private const int PerReason = 200;

    /// <param name="variants">The scout's variants, each explored: a path to a rule it breaks.</param>
    public static IReadOnlyList<ScoutedPath> Paths(ModelCheck scout, IReadOnlyList<VariantCheck> variants, ScoutDef map, Model.Model driven, string file)
    {
        var found = Reasons.ToDictionary(r => r, _ => new List<Thorny>());
        var cases = new HashSet<(string, string)>();
        void Add(Thorny t)
        {
            if (found[t.Reason].Count < PerReason && cases.Add((t.Reason, t.Case))) found[t.Reason].Add(t);
        }
        foreach (var v in variants) OfVariant(scout.Model, v, Add);
        foreach (var w in scout.Space.States)
        {
            OfRule(scout.Space, w, Add);
            OfContention(scout.Space, w, Add);
        }
        OfLookAlikes(scout.Space, Add);
        OfRare(scout.Space, Add);

        var paths = new List<ScoutedPath>();
        var same = new HashSet<string>(StringComparer.Ordinal);
        for (var k = 0; found.Values.Any(f => f.Count > k); k++)
            foreach (var t in Reasons.Select(r => found[r].ElementAtOrDefault(k)).OfType<Thorny>())
            {
                var way = t.Way();
                var steps = way.Concat(t.Last).Select(s => s.ToString()).ToList();
                var (attempts, unmapped) = Mapped(way, t.Last, map, driven);
                var name = $"{t.Reason} {paths.Count + 1}";
                var scenario = attempts == null ? null : ScenarioText.Of(name, attempts, driven, file);
                // Two reasons for one path: the first stands.
                if (!same.Add(scenario == null ? $"{unmapped} {string.Join('\n', steps)}" : string.Join('\n', scenario.Steps.Select(s => s.Text)))) continue;
                paths.Add(new ScoutedPath(paths.Count + 1, t.Reason, t.Why, steps, scenario, unmapped));
            }
        return paths;
    }

    /// <summary>The actions of the driven model that no step of the scout stands for: what only walks look at.</summary>
    public static IReadOnlyList<string> NotScouted(Model.Model scout, ScoutDef map, Model.Model driven)
    {
        var known = scout.Actions.SelectMany(a => map.Steps.TryGetValue($"{a.Machine}.{a.Name}", out var to) ? to.Select(d => d.Action) : [$"{a.Machine}.{a.Name}"]).ToHashSet(StringComparer.Ordinal);
        return [.. driven.Actions.Where(a => !a.Follows).Select(a => $"{a.Machine}.{a.Name}").Where(a => !known.Contains(a))];
    }

    /// <summary>The way the variant breaks its rule, as far as the scout itself allows it, and then the step only the variant takes.</summary>
    private static void OfVariant(Model.Model model, VariantCheck v, Action<Thorny> add)
    {
        foreach (var broken in v.Check.Space.Violations.Where(b => v.Variant.Expect.Contains(b.Kind == "deadlock" ? VariantDef.Deadlock : b.Rule)))
        {
            var (w, way) = (model.Initial, new List<Step>());
            foreach (var s in broken.Path)
            {
                var action = model.Machines.FirstOrDefault(m => m.Name == s.Action.Machine)?.Actions.FirstOrDefault(a => a.Name == s.Action.Name);
                if (action == null) break;
                var step = s with { Action = model.Bind(action, Params.Full(s.Action, null), s.Actor ?? s.Action.BoundActor) ?? action };
                if (Semantics.Apply(model, w, step.Action, step.Instance) is not { } next)
                {
                    add(new Thorny("variant", v.Variant.Name, $"variant {v.Variant.Name} would let {step} through, and {broken.Rule} breaks", () => way, [step]));
                    break;
                }
                (w, way) = (next, [.. way, step]);
            }
        }
    }

    /// <summary>An attempt the model forbids and that would break a rule at once: its guard is not looked at, or the state it is made from.</summary>
    private static void OfRule(StateSpace space, World w, Action<Thorny> add)
    {
        var model = space.Model;
        foreach (var p in Refusals.In(model, w).Where(p => p.Reason is "guard" or "state"))
        {
            var (action, i) = (p.Step.Action, model.IndexOf(p.Step.Instance));
            var froms = p.Reason == "guard" ? [w] : action.Moves.Select(m => w.With(i, m.From));
            foreach (var from in froms)
            {
                if (Semantics.MoveIn(model, from, action, p.Step.Instance) is not { } move) continue;
                var after = Semantics.After(model, from, action, p.Step.Instance, move);
                if ((Semantics.Unfit(model, after)?.Rule ?? Semantics.Broken(model, after).FirstOrDefault()?.Name) is not { } rule) continue;
                add(new Thorny("rule", $"{action.Machine}.{action.Name} {p.InstanceState} {p.Reason} {rule}", $"{p.Step} is forbidden ({p.Reason}), and {rule} breaks if it is let through", () => space.PathTo(w), [p.Step]));
                break;
            }
        }
    }

    /// <summary>Two steps that are both allowed, and the first forbids the second.</summary>
    private static void OfContention(StateSpace space, World w, Action<Thorny> add)
    {
        var model = space.Model;
        var steps = Semantics.EnabledSteps(model, w).Where(s => !s.Action.Environment).ToList();
        foreach (var first in steps)
        {
            var after = Semantics.Apply(model, w, first.Action, first.Instance)!;
            foreach (var second in steps.Where(s => !Semantics.Enabled(model, after, s.Action, s.Instance) && (s.Action.Creates || !model.Machine(s.Action.Machine).Unborn(after[model.IndexOf(s.Instance)]))))
            {
                // A second creation of what exists now is asked of nobody: the product gives the next one its own identity.
                if (second.Action.Creates && second.Instance == first.Instance) continue;
                var one = first.Instance == second.Instance;
                add(new Thorny("contention", $"{first.Action.Machine}.{first.Action.Name} {second.Action.Machine}.{second.Action.Name} {one} {w[model.IndexOf(second.Instance)]}",
                    one && first.Action.SameAs(second.Action) ? $"{second} twice" : $"{first} and {second} are both allowed, and the first forbids the second", () => space.PathTo(w), [first, second]));
            }
        }
    }

    /// <summary>States that show the same and differ in what is allowed next.</summary>
    private static void OfLookAlikes(StateSpace space, Action<Thorny> add)
    {
        var model = space.Model;
        string Shown(World w) => string.Join('|', w.States.Select((s, i) => model.Machine(model.Instances[i].Machine).State(s).ObserveAs));
        foreach (var group in space.States.GroupBy(Shown).Where(g => g.Skip(1).Any()))
        {
            var first = group.First();
            var allowed = Semantics.EnabledSteps(model, first).ToDictionary(s => s.ToString());
            foreach (var other in group.Skip(1))
            {
                var here = Semantics.EnabledSteps(model, other).ToDictionary(s => s.ToString());
                // Both are gone to: a product that takes one for the other is right in one of them.
                foreach (var (only, at, like) in here.Where(s => !allowed.ContainsKey(s.Key)).Select(s => (s.Value, first, other)).Concat(allowed.Where(s => !here.ContainsKey(s.Key)).Select(s => (s.Value, other, first))))
                    add(new Thorny("look-alike", $"{only.Action.Machine}.{only.Action.Name} {at[model.IndexOf(only.Instance)]}", $"{only} is forbidden here and allowed in a state that looks the same ({like.Describe(model)})", () => space.PathTo(at), [only]));
            }
        }
    }

    /// <summary>The farthest states, one of each make-up.</summary>
    private static void OfRare(StateSpace space, Action<Thorny> add)
    {
        var model = space.Model;
        string MakeUp(World w) => string.Join('|', w.States.Select((s, i) => $"{model.Instances[i].Machine} {s}").Order(StringComparer.Ordinal));
        // Breadth first: the last states are the farthest.
        foreach (var w in Enumerable.Reverse(space.States).Take(5_000))
            if (space.PathTo(w) is { Count: > 0 } way) add(new Thorny("rare", MakeUp(w), $"{way.Count} steps from the start, as far as few states are", () => [.. way.SkipLast(1)], [way[^1]]));
    }

    /// <summary>The path in the driven model's steps: that model says what to expect of each. Null, and why, where it has no counterpart.</summary>
    private static (IReadOnlyList<Attempt>? Attempts, string? Unmapped) Mapped(IReadOnlyList<Step> way, IReadOnlyList<Step> last, ScoutDef map, Model.Model driven)
    {
        var walk = new ScenarioWalk(driven);
        var attempts = new List<Attempt>();
        var steps = way.Concat(last).ToList();
        for (var k = 0; k < steps.Count; k++)
        {
            var s = steps[k];
            var name = $"{s.Action.Machine}.{s.Action.Name}";
            foreach (var to in map.Steps.GetValueOrDefault(name) ?? [new MappedDo(name, null, null)])
            {
                var instance = to.On ?? map.Instances.GetValueOrDefault(s.Instance) ?? s.Instance;
                var action = driven.Actions.FirstOrDefault(a => $"{a.Machine}.{a.Name}" == to.Action && !a.Follows);
                if (action == null) return (null, $"{driven.Name} has no {to.Action} for the scout's {name}");
                if (driven.IndexOf(instance) < 0 || driven.MachineOf(instance).Name != action.Machine) return (null, $"{driven.Name} has no {action.Machine} '{instance}' for the scout's {s.Instance}");
                var args = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var p in action.Params)
                    if (s.Action.Params.FirstOrDefault(x => x.Name == p.Name) is { } own) args[p.Name] = Params.TextOf(s.Action, own);
                foreach (var pair in (to.With ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var eq = pair.IndexOf('=');
                    if (eq <= 0 || action.Params.All(p => p.Name != pair[..eq])) return (null, $"'{pair}' is no parameter of {to.Action}");
                    args[pair[..eq]] = s.Action.Params.Aggregate(pair[(eq + 1)..], (text, p) => text.Replace($"{{{p.Name}}}", Params.TextOf(s.Action, p), StringComparison.Ordinal));
                }
                var actor = (driven.Actor(s.Actor ?? "") ?? Semantics.ActorsFor(driven, action).FirstOrDefault())?.Name;
                if (actor == null) return (null, $"nobody in {driven.Name} may {to.Action}");
                var step = new Step(driven.Bind(action, args, actor) ?? action, instance, actor);
                var full = Params.Full(step.Action, args);
                var reason = Refusals.ReasonFor(driven, walk.World, step, full);
                if (reason == null)
                {
                    attempts.Add(new Attempt(step, full, Expected.Done));
                    walk.Take(step, full, null);
                    continue;
                }
                // On the way a step has to be allowed. At the end the driven model may forbid it, and then a refusal is what is tried.
                if (k < way.Count || reason == Probe.Wait) return (null, $"{driven.Name} does not allow {step} there ({reason}: {walk.World.Describe(driven)})");
                if (action.Creates && reason == "state") return (null, $"{to.Action} would create a record that exists: a product gives the next one its own identity");
                if (action.Environment) return (null, $"{step} cannot be refused in {driven.Name}: nobody asks for it");
                attempts.Add(new Attempt(step, full, Expected.Refused));
            }
        }
        return attempts.Count == 0 ? (null, "every step is the scout's own") : (attempts, null);
    }
}
