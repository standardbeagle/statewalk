using Statewalk.Model;

namespace Statewalk.Engine;

/// <summary>Shortest paths through the model from a given world, for Navigate, Given and generation.</summary>
public static class Planner
{
    /// <summary>
    /// The shortest sequence of steps from <paramref name="start"/> to a world satisfying
    /// <paramref name="goal"/>, each with the actor that performs it. With <paramref name="actor"/>
    /// only that actor's allowed steps are used; otherwise each step takes the first actor allowed.
    /// Null when no such world is reachable.
    /// </summary>
    /// <exception cref="SearchBoundException">It needs more memory than <see cref="SearchBound.Current"/>.</exception>
    public static IReadOnlyList<Step>? ShortestPath(Model.Model model, World start, Func<World, bool> goal, string? actor = null, int limit = StateSpace.DefaultLimit)
    {
        if (goal(start)) return [];
        var parents = new Dictionary<World, (World Parent, Step Step)>();
        var seen = new HashSet<World> { start };
        var queue = new Queue<World>();
        queue.Enqueue(start);
        var bound = SearchBound.Current;
        while (queue.Count > 0 && seen.Count < limit)
        {
            bound.Check(model, seen.Count, seen.Count - queue.Count);
            var w = queue.Dequeue();
            foreach (var edge in Semantics.EdgesFrom(model, w))
            {
                var (step, next) = (edge.Step, edge.To);
                var who = actor ?? Semantics.ActorsFor(model, step.Action).First().Name;
                if (!Semantics.ActorAllowed(model, step.Action, who)) continue;
                if (!seen.Add(next)) continue;
                parents[next] = (w, step with { Actor = who });
                if (goal(next)) return Unwind(parents, start, next);
                queue.Enqueue(next);
            }
        }
        return null;
    }

    public static IReadOnlyList<Step>? To(Model.Model model, World start, string instance, string state, string? actor = null)
    {
        var i = model.IndexOf(instance);
        return ShortestPath(model, start, w => w[i] == state, actor);
    }

    public static IReadOnlyList<Step>? ToWorld(Model.Model model, World start, World target, int limit = StateSpace.DefaultLimit) =>
        ShortestPath(model, start, w => w.Equals(target), limit: limit);

    private static List<Step> Unwind(Dictionary<World, (World Parent, Step Step)> parents, World start, World end)
    {
        var path = new List<Step>();
        var cur = end;
        while (!cur.Equals(start))
        {
            var (p, s) = parents[cur];
            path.Add(s);
            cur = p;
        }
        path.Reverse();
        return path;
    }
}
