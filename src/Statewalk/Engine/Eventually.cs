using Statewalk.Model;

namespace Statewalk.Engine;

/// <summary>
/// A reachable world from which the rule may not come true in time, the shortest path to it, and a way on without any fault
/// that shows it. <see cref="Why"/> says what is wrong with the way: it takes too long, runs in a circle or ends.
/// </summary>
public sealed record Overdue(EventuallyDef Rule, World From, IReadOnlyList<Step> Path, IReadOnlyList<Step> Way, string Why);

/// <summary>
/// <c>eventually "name" "expression" within=N</c>: from every reachable world, once no fault happens any more, every way on
/// comes to a world where the expression holds in at most N steps. No fairness is assumed, so a circle that can go on without
/// it breaks the rule. A step that changes no state is no way on: doing nothing for ever is not what the rule is about.
/// Without <c>within=</c> there is no count, and only a way that is fair to the actions that declare it breaks the rule (<see cref="FairWays"/>).
/// </summary>
public static class Eventually
{
    /// <summary>The first world, in the order of exploration, that breaks the rule; null when none does. The space must be whole.</summary>
    public static Overdue? Check(StateSpace space, EventuallyDef rule) => All(space, rule).FirstOrDefault();

    /// <summary>Every world that breaks the rule, in the order of exploration.</summary>
    public static IEnumerable<Overdue> All(StateSpace space, EventuallyDef rule)
    {
        var model = space.Model;
        var without = space.States.Where(w => !rule.Expr.Holds(model, w)).ToHashSet();
        var on = without.ToDictionary(w => w, _ => new List<Edge>());
        var into = without.ToDictionary(w => w, _ => new List<Edge>());
        foreach (var e in space.Edges.Where(e => !e.Step.Action.Fault && !e.To.Equals(e.From)))
        {
            if (!on.TryGetValue(e.From, out var ways)) continue;
            ways.Add(e);
            if (into.TryGetValue(e.To, out var from)) from.Add(e);
        }
        // Where the model has no more instances to create, it is the model that ends, not the product.
        bool ModelEnds(World w) => on[w].Count == 0 && Semantics.AtCapacity(model, w, faults: false);
        if (rule.Within == null)
        {
            var ways = new FairWays(model, [.. space.States.Where(without.Contains)], on, into, ModelEnds);
            foreach (var w in space.States.Where(without.Contains))
                if (ways.From(w) is var (way, why)) yield return new Overdue(rule, w, space.PathTo(w), way, why);
            yield break;
        }
        // How many steps the longest way takes, found backwards from where it comes true. What is never found has a way that does not end there.
        var steps = new Dictionary<World, int>();
        var open = on.ToDictionary(x => x.Key, x => x.Value.Count(e => without.Contains(e.To)));
        var ready = new Queue<World>();
        foreach (var w in without)
        {
            if (on[w].Count > 0 && open[w] == 0 || ModelEnds(w)) ready.Enqueue(w);
        }
        while (ready.TryDequeue(out var w))
        {
            steps[w] = on[w].Count == 0 ? 0 : 1 + on[w].Max(e => steps.GetValueOrDefault(e.To));
            foreach (var before in into[w])
                if (--open[before.From] == 0) ready.Enqueue(before.From);
        }
        foreach (var w in space.States.Where(without.Contains))
        {
            if (steps.TryGetValue(w, out var longest) && longest <= rule.Within) continue;
            var (way, why) = Way(model, w, on, steps);
            yield return new Overdue(rule, w, space.PathTo(w), way, why);
        }
    }

    private static (List<Step> Way, string Why) Way(Model.Model model, World from, Dictionary<World, List<Edge>> on, Dictionary<World, int> steps)
    {
        var way = new List<Step>();
        var been = new HashSet<World> { from };
        for (var w = from; ;)
        {
            if (!on.TryGetValue(w, out var ways)) return (way, $"it takes {way.Count} steps");
            if (ways.Count == 0) return (way, steps.ContainsKey(w) ? $"it is still not so after {way.Count} steps" : "nothing goes on from there");
            var next = ways.FirstOrDefault(e => on.ContainsKey(e.To) && !steps.ContainsKey(e.To)) ?? ways.MaxBy(e => steps.GetValueOrDefault(e.To))!;
            way.Add(next.Step);
            w = next.To;
            if (!been.Add(w)) return (way, $"it comes back to {w.Describe(model)}");
        }
    }
}
