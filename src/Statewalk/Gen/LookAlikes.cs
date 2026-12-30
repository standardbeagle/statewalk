using Statewalk.Engine;
using Statewalk.Model;

namespace Statewalk.Gen;

/// <summary>
/// How a scenario goes on from a world whose states the product shows like others of their machine (<c>observe-as</c>). At such
/// an end a product that is in the other state looks right, so the scenario takes the shortest further steps after which the two
/// differ in what is observed, or in whether the step is allowed. Among steps that lead there equally fast, one of the
/// environment comes first: the answer to what is on its way disturbs less than another act of a person.
/// </summary>
internal sealed class LookAlikes
{
    /// <summary>The steps to add, and the states they tell apart, in words. Both empty where nothing looks alike, or no step tells.</summary>
    public sealed record Way(IReadOnlyList<Step> Steps, IReadOnlyList<string> Tells);

    private static readonly Way None = new([], []);

    private readonly StateSpace _space;
    private readonly Model.Model _model;
    private readonly Func<string, bool> _observes;

    /// <summary>Per instance and state: the other states that look like it.</summary>
    private readonly Dictionary<(int Instance, string State), IReadOnlyList<string>> _alike = [];
    private readonly ILookup<World, Edge> _from;
    /// <summary>The next step towards where a world and its look-alike differ; a pair that no steps tell apart is not in it.</summary>
    private readonly Dictionary<(World Is, World Other), Edge> _next = [];
    private readonly Dictionary<World, Way> _ways = [];
    private readonly Dictionary<World, DataValues> _data = [];

    /// <param name="space">Its edges are the steps a scenario may take: at a binder, those the binder performs.</param>
    /// <param name="observes">The machines that are looked at; null for all.</param>
    public LookAlikes(StateSpace space, Func<string, bool>? observes = null)
    {
        _space = space;
        _model = space.Model;
        _observes = observes ?? (_ => true);
        for (var i = 0; i < _model.Instances.Count; i++)
        {
            // The states of a view follow from its fields: another state would be other data.
            var machine = _model.Machine(_model.Instances[i].Machine);
            if (machine.IsView || !_observes(machine.Name)) continue;
            foreach (var same in machine.States.GroupBy(s => s.ObserveAs).Where(g => g.Count() > 1))
            foreach (var s in same)
                _alike[(i, s.Name)] = [.. same.Where(o => o != s).Select(o => o.Name)];
        }
        _from = (_alike.Count == 0 ? [] : space.Edges).ToLookup(e => e.From);
        if (_alike.Count > 0) Search();
    }

    public Way From(World end)
    {
        if (_alike.Count == 0) return None;
        if (_ways.TryGetValue(end, out var known)) return known;
        var others = Others(end).ToList();
        // Steps that tell one look-alike apart can lead another to the same world, where it is lost: the order that tells most is kept.
        return _ways[end] = Enumerable.Range(0, others.Count).Select(first => Along(end, [others[first], .. others.Where((_, i) => i != first)]))
            .OrderByDescending(w => w.Tells.Count).ThenBy(w => w.Steps.Count).ThenBy(w => w.Steps.Count(s => !s.Action.Environment)).FirstOrDefault() ?? None;
    }

    private Way Along(World at, IReadOnlyList<(World World, string Name)> others)
    {
        var steps = new List<Step>();
        var tells = new List<string>();
        var left = others.Select(o => (World?)o.World).ToArray();
        for (var i = 0; i < left.Length; i++)
            while (left[i] is { } other && _next.TryGetValue((at, other), out var edge))
            {
                steps.Add(edge.Step);
                for (var j = 0; j < left.Length; j++)
                {
                    if (left[j] is not { } w) continue;
                    left[j] = After(edge, w);
                    if (left[j] == null) tells.Add(others[j].Name);
                }
                at = edge.To;
            }
        return new Way(steps, tells);
    }

    /// <summary>The worlds that look like this one and have one instance in another state.</summary>
    private IEnumerable<(World World, string Name)> Others(World w)
    {
        for (var i = 0; i < w.Count; i++)
            foreach (var state in _alike.GetValueOrDefault((i, w[i])) ?? [])
                if (Semantics.Viewed(_model, w.With(i, state)) is var other && !Differ(w, other))
                    yield return (other, $"{_model.Instances[i].Name} is {w[i]}, which looks like {state}");
    }

    /// <summary>
    /// Finds the way for every reachable world at once: each pair of a world and its look-alike is looked at once, then the
    /// distances are read back from the steps that tell. A search for every scenario would cost the square of the worlds.
    /// </summary>
    private void Search()
    {
        var pairs = new Queue<(World Is, World Other)>();
        var seen = new HashSet<(World, World)>();
        var into = new Dictionary<(World, World), List<(World, World)>>();
        var telling = new Queue<(World Is, World Other)>();
        var far = new Dictionary<(World, World), int>();
        void Meet((World, World) pair)
        {
            if (seen.Count < StateSpace.DefaultLimit && seen.Add(pair)) pairs.Enqueue(pair);
        }
        foreach (var w in _space.States)
        foreach (var (other, _) in Others(w)) Meet((w, other));
        while (pairs.TryDequeue(out var pair))
            foreach (var edge in _from[pair.Is])
            {
                if (After(edge, pair.Other) is not { } other)
                {
                    if (far.TryAdd(pair, 1)) telling.Enqueue(pair);
                    continue;
                }
                if (edge.To.Equals(other)) continue;
                var next = (edge.To, other);
                if (!into.TryGetValue(next, out var before)) into[next] = before = [];
                before.Add(pair);
                Meet(next);
            }
        while (telling.TryDequeue(out var pair))
        {
            int Left(Edge e) => After(e, pair.Other) is not { } other ? 0 : far.GetValueOrDefault((e.To, other), int.MaxValue);
            _next[pair] = _from[pair.Is].Where(e => Left(e) == far[pair] - 1).OrderByDescending(e => e.Step.Action.Environment).First();
            foreach (var before in into.GetValueOrDefault(pair) ?? [])
                if (far.TryAdd(before, far[pair] + 1)) telling.Enqueue(before);
        }
    }

    /// <summary>Where the step leads a product that is in the other world; null when it shows there: the step is not allowed, or what is seen after it differs.</summary>
    private World? After(Edge edge, World other)
    {
        if (Semantics.Apply(_model, other, edge.Step.Action, edge.Step.Instance) is not { } after || Differ(edge.To, after)) return null;
        return _model.HasData && DataDiffers(edge, other) ? null : after;
    }

    private bool Differ(World a, World b)
    {
        for (var i = 0; i < a.Count; i++)
            if (_observes(_model.Instances[i].Machine) && Look(a, i) != Look(b, i)) return true;
        if (a.Facts != null)
            for (var slot = 0; slot < _model.DataSlots.Count; slot++)
                if (Shown(a, slot) && Contradict(slot, a.Facts[slot], b.Facts![slot])) return true;
        return false;
    }

    /// <summary>A value the model does not know (the product reports it) contradicts none.</summary>
    private bool Contradict(int slot, object a, object b) => b is not Unknown && !Values.Agree(_model.DataSlots[slot].Field, a, b);

    /// <summary>"?" for a view of which not exactly one state holds.</summary>
    private string Look(World w, int i) => w[i] == "?" ? "?" : _model.Machine(_model.Instances[i].Machine).State(w[i]).ObserveAs;

    /// <summary>A field of a machine that is looked at, of an instance that exists.</summary>
    private bool Shown(World w, int slot) => _model.DataSlots[slot].Instance is var i && _observes(i.Machine)
        && w[_model.IndexOf(i.Name)] is var state && (state == "?" || !_model.Machine(i.Machine).State(state).Unborn);

    /// <summary>Whether the step sets a field nothing in the model reads otherwise in the two worlds, from the data the shortest path leaves.</summary>
    private bool DataDiffers(Edge edge, World other)
    {
        var data = DataAt(edge.From);
        var with = data;
        if (other.Facts is { } facts)
            for (var slot = 0; slot < _model.DataSlots.Count; slot++)
                if (_model.IsFact(slot)) with = with.With(slot, facts[slot]);
        var args = Defaults(edge.Step);
        var a = DataSemantics.Apply(_model, edge.From, data, edge.Step.Action, edge.Step.Instance, args, null);
        var b = DataSemantics.Apply(_model, other, with, edge.Step.Action, edge.Step.Instance, args, null);
        return Enumerable.Range(0, _model.DataSlots.Count).Any(slot => Shown(edge.To, slot) && Contradict(slot, a[slot], b[slot]));
    }

    private DataValues DataAt(World w)
    {
        if (_data.TryGetValue(w, out var known)) return known;
        var (at, data) = (_model.Initial, _model.InitialData);
        foreach (var s in _space.PathTo(w))
        {
            data = DataSemantics.Apply(_model, at, data, s.Action, s.Instance, Defaults(s), null);
            at = Semantics.Apply(_model, at, s.Action, s.Instance)!;
        }
        return _data[w] = data;
    }

    private static IReadOnlyDictionary<string, object> Defaults(Step s) => Params.Typed(s.Action, null);
}
