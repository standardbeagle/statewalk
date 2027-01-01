using Statewalk.Model;

namespace Statewalk.Engine;

/// <summary>
/// The ways on that never come to a world where a rule without a step bound holds, although they are fair: each ends where
/// nothing goes on, or goes round for ever in a circle that gives every action its declared turn (<see cref="Fairness"/>).
/// A turn is an action's on one instance, whatever its parameters are.
/// </summary>
internal sealed class FairWays
{
    private readonly record struct Turn(string Machine, string Action, string Instance);

    private readonly Model.Model _model;
    private readonly Dictionary<World, List<Edge>> _on;
    private readonly Dictionary<Turn, Fairness> _fair = [];

    /// <summary>The fair turns that are possible in a world.</summary>
    private readonly Dictionary<World, HashSet<Turn>> _possible;

    /// <summary>For a world in which some fair circle goes round, the worlds of it.</summary>
    private readonly Dictionary<World, HashSet<World>> _circles = [];

    /// <summary>The first step of the shortest way to where the rule breaks; null where it breaks itself. A world that is missing has no such way.</summary>
    private readonly Dictionary<World, Edge?> _next = [];

    private readonly Dictionary<World, List<Edge>> _rounds = [];

    /// <param name="without">The worlds where the rule does not hold, in the order of exploration.</param>
    /// <param name="on">The steps out of each, without faults and without those that change nothing.</param>
    /// <param name="into">Those of them that lead from one such world to another, by where they lead.</param>
    /// <param name="modelEnds">Whether nothing goes on from a world only because the model ends there.</param>
    public FairWays(Model.Model model, IReadOnlyList<World> without, Dictionary<World, List<Edge>> on, Dictionary<World, List<Edge>> into, Func<World, bool> modelEnds)
    {
        (_model, _on) = (model, on);
        _possible = without.ToDictionary(w => w, w => on[w].Where(e => e.Step.Action.Fair != Fairness.None).Select(TurnOf).ToHashSet());
        foreach (var e in without.SelectMany(w => on[w]).Where(e => e.Step.Action.Fair != Fairness.None)) _fair[TurnOf(e)] = e.Step.Action.Fair;
        FindCircles(without);
        var ready = new Queue<World>();
        foreach (var w in without.Where(w => _circles.ContainsKey(w) || on[w].Count == 0 && !modelEnds(w)))
        {
            _next[w] = null;
            ready.Enqueue(w);
        }
        while (ready.TryDequeue(out var w))
            foreach (var e in into[w])
                if (_next.TryAdd(e.From, e)) ready.Enqueue(e.From);
    }

    /// <summary>A fair way on from a world that never comes to where the rule holds, and what is wrong with it; null when there is none.</summary>
    public (List<Step> Way, string Why)? From(World from)
    {
        if (!_next.TryGetValue(from, out var next)) return null;
        var way = new List<Step>();
        var w = from;
        for (; next != null; next = _next[w])
        {
            way.Add(next.Step);
            w = next.To;
        }
        if (!_circles.TryGetValue(w, out var circle)) return (way, "nothing goes on from there");
        if (!_rounds.TryGetValue(w, out var round)) _rounds[w] = round = Round(w, circle);
        way.AddRange(round.Select(e => e.Step));
        return (way, $"it comes back to {w.Describe(_model)}{(_fair.Count > 0 ? ", and is fair" : "")}");
    }

    private static Turn TurnOf(Edge e) => new(e.Step.Action.Machine, e.Step.Action.Name, e.Step.Instance);

    /// <summary>
    /// The largest sets of worlds a fair way can go round in for ever. A way that visits all of a strongly connected set and takes all
    /// its steps is the fairest there is in it. Where even that one passes over a weakly fair turn, which is then possible all the time,
    /// so does every part of the set. Where it passes over a strongly fair one, a way can still be fair that keeps away from where that is possible.
    /// </summary>
    private void FindCircles(IReadOnlyList<World> without)
    {
        var open = new Stack<IReadOnlyList<World>>([without]);
        while (open.TryPop(out var part))
            foreach (var set in Connected(part))
            {
                var inside = set.ToHashSet();
                var taken = set.SelectMany(w => _on[w]).Where(e => inside.Contains(e.To)).Select(TurnOf).ToHashSet();
                var passed = set.SelectMany(w => _possible[w]).Where(t => !taken.Contains(t)).ToHashSet();
                if (passed.Any(t => _fair[t] == Fairness.Weak && set.All(w => _possible[w].Contains(t)))) continue;
                passed.RemoveWhere(t => _fair[t] == Fairness.Weak);
                if (passed.Count > 0) open.Push([.. set.Where(w => !_possible[w].Overlaps(passed))]);
                else
                    foreach (var w in set) _circles[w] = inside;
            }
    }

    /// <summary>The strongly connected sets of more than one world (Tarjan, without recursion: a way can be as long as the space is large).</summary>
    private List<List<World>> Connected(IReadOnlyList<World> part)
    {
        var inside = part.ToHashSet();
        var (number, low) = (new Dictionary<World, int>(), new Dictionary<World, int>());
        var (held, holding) = (new Stack<World>(), new HashSet<World>());
        var found = new List<List<World>>();
        var path = new Stack<(World World, int Next)>();
        void Enter(World w)
        {
            number[w] = low[w] = number.Count;
            held.Push(w);
            holding.Add(w);
            path.Push((w, 0));
        }
        foreach (var root in part.Where(w => !number.ContainsKey(w)))
        {
            Enter(root);
            while (path.TryPop(out var at))
            {
                var (w, i) = at;
                if (i < _on[w].Count)
                {
                    path.Push((w, i + 1));
                    var to = _on[w][i].To;
                    if (!inside.Contains(to)) continue;
                    if (!number.TryGetValue(to, out var known)) Enter(to);
                    else if (holding.Contains(to)) low[w] = Math.Min(low[w], known);
                    continue;
                }
                if (path.TryPeek(out var before)) low[before.World] = Math.Min(low[before.World], low[w]);
                if (low[w] != number[w]) continue;
                var set = new List<World>();
                World last;
                do
                {
                    set.Add(last = held.Pop());
                    holding.Remove(last);
                }
                while (!last.Equals(w));
                if (set.Count > 1) found.Add(set);
            }
        }
        return found;
    }

    /// <summary>A short way round from a world back to it that is fair: the shortest, and for each turn it passes over a detour that makes up for it.</summary>
    private List<Edge> Round(World start, HashSet<World> circle)
    {
        var round = To(start, e => e.To.Equals(start), circle);
        // A detour takes the turn, or passes a world where a weakly fair one is not possible, so no turn is made up for twice.
        while (PassedOver(round) is { } turn)
        {
            var detour = To(start, e => TurnOf(e) == turn || _fair[turn] == Fairness.Weak && !_possible[e.To].Contains(turn), circle);
            round.AddRange(detour);
            if (!detour[^1].To.Equals(start)) round.AddRange(To(detour[^1].To, e => e.To.Equals(start), circle));
        }
        return round;
    }

    private Turn? PassedOver(List<Edge> round)
    {
        var taken = round.Select(TurnOf).ToHashSet();
        foreach (var turn in round.SelectMany(e => _possible[e.From]))
            if (!taken.Contains(turn) && (_fair[turn] == Fairness.Strong || round.All(e => _possible[e.From].Contains(turn)))) return turn;
        return null;
    }

    /// <summary>The shortest way within the circle that ends with a step of that kind, which there is.</summary>
    private List<Edge> To(World from, Func<Edge, bool> ends, HashSet<World> circle)
    {
        var by = new Dictionary<World, Edge>();
        var ready = new Queue<World>([from]);
        while (ready.TryDequeue(out var w))
            foreach (var e in _on[w].Where(e => circle.Contains(e.To)))
            {
                if (ends(e))
                {
                    var way = new List<Edge> { e };
                    while (!way[^1].From.Equals(from)) way.Add(by[way[^1].From]);
                    way.Reverse();
                    return way;
                }
                if (!e.To.Equals(from) && by.TryAdd(e.To, e)) ready.Enqueue(e.To);
            }
        throw new InvalidOperationException("the worlds of a circle are not connected");
    }
}
