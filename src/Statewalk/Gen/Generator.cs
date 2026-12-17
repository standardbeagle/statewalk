using System.Text;
using Statewalk.Engine;
using Statewalk.Model;

namespace Statewalk.Gen;

/// <summary>
/// Writes coverage scenarios from the model: every local transition, every pair of consecutive local
/// transitions, every refusal in every reachable world and, for an action with parameters, each
/// parameter's boundary and class values (params.feature, only when the model declares a parameter).
/// Each scenario spells out the model's
/// shortest path as Do lines, so what runs is reviewable text, not a search at run time.
/// </summary>
public static class Generator
{
    public sealed record Generated(string FileName, string Text, int Scenarios);

    public static IReadOnlyList<Generated> Generate(Model.Model model)
    {
        var space = StateSpace.Explore(model);
        var files = new List<Generated> { Transitions(model, space), Pairs(model, space), RefusalsPerState(model, space) };
        if (model.Actions.Any(a => a.Params.Count > 0)) files.Add(ParamValues(model, space));
        return files;
    }

    /// <summary>
    /// For each action with parameters, at the first world the model reaches where it is enabled: one
    /// scenario per value of each parameter (<see cref="Params.Variants"/>), the others at their default.
    /// An in-domain value is performed; an out-of-domain one (only for a parameter that names its refusal)
    /// is expected refused with that code.
    /// </summary>
    private static Generated ParamValues(Model.Model model, StateSpace space)
    {
        var sb = Header(model, "parameter values", "One scenario per parameter value: the domain's boundaries and one value of each class, and past each bound when the spec names the refusal.");
        var count = 0;
        foreach (var a in model.Actions.Where(a => a.Params.Count > 0))
        {
            var edge = space.Edges.FirstOrDefault(e => e.Step.Action == a);
            if (edge == null) continue;
            var prefix = Planner.ToWorld(model, model.Initial, edge.From)!;
            var step = WithActor(model, edge.Step);
            foreach (var p in a.Params)
            foreach (var (value, cls, inDomain) in Params.Variants(p))
            {
                var args = a.Params.Select(x => $"{x.Name}={(x == p ? value : x.Default)}");
                sb.AppendLine($"Scenario: {a.Machine}.{a.Name} {p.Name}={Show(value)} ({cls})");
                WritePath(sb, model, model.Initial, prefix);
                sb.AppendLine($"  Do {a.Name} on {step.Instance} as {step.Actor} with {string.Join(", ", args)}");
                if (inDomain)
                {
                    var after = Semantics.Apply(model, edge.From, a, step.Instance)!;
                    sb.AppendLine($"  Expect {step.Instance} is {after[model.IndexOf(step.Instance)]}");
                }
                else sb.AppendLine($"  Expect refused {p.Refusal}");
                sb.AppendLine();
                count++;
            }
        }
        return new Generated("params.feature", sb.ToString(), count);
    }

    private static string Show(string value) => value.Length == 0 ? "''" : value.Length > 24 ? $"{value[..8]}…({value.Length} chars)" : value;

    private static Generated Transitions(Model.Model model, StateSpace space)
    {
        var sb = Header(model, "every transition", "One scenario per local transition (action, instance, from, to), reached by the shortest path.");
        var seen = new HashSet<LocalTransition>();
        var count = 0;
        foreach (var e in space.Edges)
        {
            var t = LocalTransition.Of(model, e.From, e.Step);
            if (!seen.Add(t)) continue;
            var prefix = Planner.ToWorld(model, model.Initial, e.From)!;
            sb.AppendLine($"Scenario: {t}");
            WritePath(sb, model, model.Initial, prefix.Append(WithActor(model, e.Step)));
            sb.AppendLine();
            count++;
        }
        return new Generated("transitions.feature", sb.ToString(), count);
    }

    private static Generated Pairs(Model.Model model, StateSpace space)
    {
        var sb = Header(model, "every transition pair", "One scenario per pair of local transitions that can happen one after the other.");
        var outgoing = space.Edges.GroupBy(e => e.From).ToDictionary(g => g.Key, g => g.ToList());
        var seen = new HashSet<(LocalTransition, LocalTransition)>();
        var count = 0;
        foreach (var e1 in space.Edges)
        {
            if (!outgoing.TryGetValue(e1.To, out var nexts)) continue;
            var t1 = LocalTransition.Of(model, e1.From, e1.Step);
            foreach (var e2 in nexts)
            {
                var t2 = LocalTransition.Of(model, e2.From, e2.Step);
                if (!seen.Add((t1, t2))) continue;
                var prefix = Planner.ToWorld(model, model.Initial, e1.From)!;
                sb.AppendLine($"Scenario: {t1}, then {t2}");
                WritePath(sb, model, model.Initial, prefix.Append(WithActor(model, e1.Step)).Append(WithActor(model, e2.Step)));
                sb.AppendLine();
                count++;
            }
        }
        return new Generated("pairs.feature", sb.ToString(), count);
    }

    private static Generated RefusalsPerState(Model.Model model, StateSpace space)
    {
        var sb = Header(model, "refusals in every state", "One scenario per reachable world: every attempt the model forbids there is refused and changes nothing.");
        var count = 0;
        foreach (var w in space.States)
        {
            var probes = Refusals.In(model, w).ToList();
            if (probes.Count == 0) continue;
            var prefix = Planner.ToWorld(model, model.Initial, w)!;
            sb.AppendLine($"Scenario: refusals when {w.Describe(model)}");
            WritePath(sb, model, model.Initial, prefix);
            foreach (var p in probes)
            {
                sb.AppendLine($"  Do {p.Step.Action.Name} on {p.Step.Instance} as {p.Step.Actor}{Args(p.Step.Action)}   # forbidden: {p.Reason}");
                sb.AppendLine("  Expect refused");
            }
            sb.AppendLine();
            count++;
        }
        return new Generated("refusals.feature", sb.ToString(), count);
    }

    private static Step WithActor(Model.Model model, Step s) => s.Actor != null ? s : s with { Actor = Semantics.ActorsFor(model, s.Action).First().Name };

    private static void WritePath(StringBuilder sb, Model.Model model, World start, IEnumerable<Step> steps)
    {
        var w = start;
        foreach (var s in steps)
        {
            sb.AppendLine($"  Do {s.Action.Name} on {s.Instance} as {s.Actor}{Args(s.Action)}");
            w = Semantics.Apply(model, w, s.Action, s.Instance)!;
            sb.AppendLine($"  Expect {s.Instance} is {w[model.IndexOf(s.Instance)]}");
        }
    }

    private static string Args(ActionDef a) => a.Params.Count == 0 ? "" : " with " + string.Join(", ", a.Params.Select(p => $"{p.Name}={p.Default}"));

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
