using Statewalk.Model;

namespace Statewalk.Engine;

/// <summary>A step with the parameter and reported values it was explored with.</summary>
public sealed record DataStep(Step Step, IReadOnlyDictionary<string, object> Args, IReadOnlyDictionary<string, object> Reported)
{
    public override string ToString()
    {
        var values = Args.Select(kv => $"{kv.Key}={Values.Format(kv.Value)}")
            .Concat(Reported.Select(kv => $"reported.{kv.Key}={Values.Format(kv.Value)}")).ToList();
        return values.Count == 0 ? Step.ToString() : $"{Step} with {string.Join(", ", values)}";
    }
}

public sealed record DataNode(World World, DataValues Data);

public sealed record DataViolation(string Rule, string? Instance, DataNode State, IReadOnlyList<DataStep> Path)
{
    public string Kind { get; init; } = "invariant";
}

/// <summary>
/// The reachable worlds of a model together with its data, breadth-first, so every path kept is a
/// shortest one. Each parameter a data op reads is tried at its in-domain boundary and class values
/// (<see cref="Params.CheckValues(ParamDef)"/>), each reported value at its min, default and max; a
/// parameter no data op reads does not change the data and is not varied. A world whose bounded field
/// exceeds its <c>bound</c> is checked but not explored further. <see cref="Export.TlaExport"/> writes the
/// same bounded system, so TLC's distinct-state count matches <see cref="States"/>.
/// </summary>
public sealed class DataSpace
{
    private readonly Dictionary<DataNode, (DataNode? Parent, DataStep? Step)> _parents = new();

    public Model.Model Model { get; }
    public List<DataNode> States { get; } = [];
    public int Steps { get; private set; }
    public int OutOfBound { get; private set; }
    public List<DataViolation> Violations { get; } = [];
    public bool Truncated { get; private set; }

    private DataSpace(Model.Model model) => Model = model;

    /// <summary>The parameters and reported values an action's data ops read, with the values exploration tries for each.</summary>
    public static IReadOnlyList<(string Name, bool Reported, IReadOnlyList<object> Values)> Domains(ActionDef a)
    {
        var read = a.AllDataOps.Where(o => o.Value != null).SelectMany(o => o.Value!.Names()).ToList();
        var list = new List<(string, bool, IReadOnlyList<object>)>();
        foreach (var p in a.Params.Where(p => read.Any(r => r.Kind == "param" && r.Name == p.Name)))
            list.Add((p.Name, false, Params.CheckValues(p)));
        foreach (var r in a.Reports.Where(r => read.Any(x => x.Kind == "reported" && x.Name == r.Name)))
            list.Add((r.Name, true, Params.CheckValues(r)));
        return list;
    }

    /// <summary>Every combination of the domains' values.</summary>
    public static IEnumerable<(Dictionary<string, object> Args, Dictionary<string, object> Reported)> Combinations(ActionDef a)
    {
        var domains = Domains(a);
        IEnumerable<List<object>> combos = [[]];
        foreach (var d in domains) combos = combos.SelectMany(c => d.Values.Select(v => c.Append(v).ToList()));
        foreach (var c in combos)
        {
            var args = new Dictionary<string, object>(StringComparer.Ordinal);
            var reported = new Dictionary<string, object>(StringComparer.Ordinal);
            for (var i = 0; i < domains.Count; i++) (domains[i].Reported ? reported : args)[domains[i].Name] = c[i];
            yield return (args, reported);
        }
    }

    /// <summary>Explores the model with its data; with <paramref name="can"/>, only by the steps it lets through.</summary>
    /// <param name="seen">Told now and then how many states were explored.</param>
    /// <exception cref="SearchBoundException">It needs more memory than <see cref="SearchBound.Current"/>.</exception>
    public static DataSpace Explore(Model.Model model, int limit = StateSpace.DefaultLimit, Func<World, Step, bool>? can = null, Action<int>? seen = null)
    {
        var bound = SearchBound.Current;
        var space = new DataSpace(model);
        var start = new DataNode(model.Initial, model.InitialData);
        space._parents[start] = (null, null);
        var queue = new Queue<DataNode>();
        queue.Enqueue(start);
        var brokenSeen = new HashSet<string>();
        var orders = model.HasFollows ? new FollowOrders(model, limit) : null;
        var combos = model.Actions.ToDictionary(a => a, a => Combinations(a).ToList());
        while (queue.Count > 0)
        {
            bound.Check(model, space._parents.Count, space.States.Count);
            var n = queue.Dequeue();
            space.States.Add(n);
            if (space.States.Count % 256 == 0) seen?.Invoke(space.States.Count);
            foreach (var inv in model.Invariants)
            {
                var at = Semantics.BrokenFor(model, inv, n.World, n.Data);
                if (at != null && brokenSeen.Add(inv.Name)) space.Violations.Add(new DataViolation(inv.Name, at.Length == 0 ? null : at, n, space.PathTo(n)));
            }
            if (!DataSemantics.InBound(model, n.Data))
            {
                space.OutOfBound++;
                continue;
            }
            foreach (var edge in Semantics.EdgesFrom(model, n.World))
            {
                var step = edge.Step;
                if (can?.Invoke(n.World, step) == false) continue;
                foreach (var (args, reported) in combos[step.Action])
                {
                    if (orders != null)
                    {
                        var moved = new DataNode(edge.Taken[0].After, DataSemantics.Move(model, n.World, n.Data, step.Action, step.Instance, args, reported));
                        if (orders.Undecided(moved.World, moved.Data) is { } kind && brokenSeen.Add(kind))
                            space.Violations.Add(new DataViolation(kind, null, moved, [.. space.PathTo(n), new DataStep(step, args, reported)]) { Kind = kind });
                    }
                    var next = new DataNode(edge.To, DataSemantics.Apply(model, n.World, n.Data, step.Action, step.Instance, args, reported));
                    space.Steps++;
                    if (space._parents.ContainsKey(next)) continue;
                    if (space._parents.Count >= limit)
                    {
                        space.Truncated = true;
                        continue;
                    }
                    space._parents[next] = (n, new DataStep(step, args, reported));
                    queue.Enqueue(next);
                    bound.Check(model, space._parents.Count, space.States.Count - 1);
                }
            }
        }
        space.Truncated |= orders?.Truncated == true;
        return space;
    }

    public IReadOnlyList<DataStep> PathTo(DataNode n)
    {
        var path = new List<DataStep>();
        var cur = n;
        while (_parents.TryGetValue(cur, out var p) && p.Parent != null)
        {
            path.Add(p.Step!);
            cur = p.Parent;
        }
        path.Reverse();
        return path;
    }

    public static string Describe(Model.Model model, DataNode n) =>
        n.World.Describe(model) + (model.HasData ? "; " + n.Data.Describe(model) : "");
}
