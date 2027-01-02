using Statewalk.Engine;
using Statewalk.Model;

namespace Statewalk.Traces;

/// <summary>One step of an explanation: a line of the trace, or (<see cref="Line"/> null) a step the trace does not see.</summary>
public sealed record ExplainedStep(int? Line, string Text);

/// <summary>An event that could have come next, and why the model does not have it there.</summary>
public sealed record NextEvent(int Line, string Text, string Why);

/// <summary>
/// Whether the ids of one group can be explained together. When not, <see cref="Path"/> is the longest part that can and
/// <see cref="Next"/> the events after it. <see cref="GaveUp"/>: the search ended at its limit, so there may be an explanation.
/// </summary>
public sealed record GroupResult(IReadOnlyList<string> Ids, bool Explained, bool GaveUp, int Events, IReadOnlyList<ExplainedStep> Path, IReadOnlyList<NextEvent> Next)
{
    public int Unseen => Path.Count(s => s.Line == null);
}

/// <summary>A rule that what was seen at one moment breaks, whatever happened before and whatever was not seen.</summary>
public sealed record BrokenRule(string Rule, int Line, string Seen);

/// <summary>
/// <paramref name="NotJudged"/>: the rules nothing can be said about here. <paramref name="Unfit"/>: why the trace as a whole could not be judged;
/// with groups, why one that is not explained says nothing.
/// </summary>
public sealed record TraceResult(Trace Trace, IReadOnlyList<GroupResult> Groups, IReadOnlyList<BrokenRule> Broken, IReadOnlyList<string> NotJudged, string? Unfit = null)
{
    public const string IsExplained = "explained", IsBroken = "broken", IsNotExplained = "not explained", IsNotJudged = "not judged", IsEmpty = "empty";

    public string Outcome =>
        Broken.Count > 0 ? IsBroken
        : Unfit != null ? IsNotJudged
        : Trace.Events.Count == 0 ? IsEmpty
        : Groups.All(g => g.Explained) ? IsExplained : IsNotExplained;
}

/// <summary>
/// Asks whether an execution somebody else drove is one the model allows: whether some order of its events, with steps
/// it does not see in between, is a path of the model from its start. Two events are in order only when one ended before
/// the other began. An id takes a free instance of its machine; one that is an instance's name is that instance.
/// </summary>
public sealed class Explainer
{
    public const int DefaultUnseen = 5, DefaultLimit = 200_000;
    private const int MostCompletions = 100_000;

    private readonly Model.Model _model;
    private readonly int _unseen, _limit;

    /// <summary>Instances the model's guards, effects or data name: no other can stand in for them.</summary>
    private readonly HashSet<string> _named = new(StringComparer.Ordinal);

    /// <summary>
    /// The text fields (<c>Machine.field</c>) that hold an instance's name in the model, written there, copied or compared with one:
    /// the product has an id there. In <see cref="_composed"/> the name is only a part of the text.
    /// </summary>
    private readonly HashSet<string> _holders = new(StringComparer.Ordinal), _composed = new(StringComparer.Ordinal);

    /// <summary>The texts the model itself writes or compares with: seen in a holder, they are what they say.</summary>
    private readonly HashSet<string> _literals = new(StringComparer.Ordinal);

    /// <param name="unseen">How many unseen steps in a row may stand between two events.</param>
    /// <param name="limit">How many places the search of one trace may visit.</param>
    public Explainer(Model.Model model, int unseen = DefaultUnseen, int limit = DefaultLimit)
    {
        (_model, _unseen, _limit) = (model, unseen, limit);
        foreach (var a in model.Actions)
        {
            _named.UnionWith(a.AllEffects.Select(e => e.Instance).OfType<string>());
            _named.UnionWith(a.AllDataOps.Select(o => o.Instance).OfType<string>());
            foreach (var e in a.AllDataOps.Select(o => o.Value).Append(a.Requires).OfType<Expr>()) _named.UnionWith(NamedBy(e));
        }
        var initial = model.Machines.SelectMany(m => m.Fields).Where(f => f.Initial is string).ToList();
        _named.UnionWith(initial.Select(f => (string)f.Initial).Where(IsInstance));
        _literals.UnionWith(initial.Select(f => (string)f.Initial));
        _literals.UnionWith(model.Actions.SelectMany(a => a.AllDataOps).Select(o => o.Value).Concat(model.Invariants.Select(i => i.Expr)).OfType<Expr>()
            .SelectMany(Parts).OfType<StrLit>().Select(l => l.Value));
        _holders.UnionWith(initial.Where(f => IsInstance((string)f.Initial)).Select(f => $"{f.Machine}.{f.Name}"));
        FindHolders();
    }

    private bool IsInstance(string name) => _model.IndexOf(name) >= 0;

    private static IEnumerable<Expr> Parts(Expr e) => e switch
    {
        Logic l => Parts(l.Left).Concat(l.Right == null ? [] : Parts(l.Right)).Prepend(e),
        Compare c => Parts(c.Left).Concat(Parts(c.Right)).Prepend(e),
        Plus p => Parts(p.Left).Concat(Parts(p.Right)).Prepend(e),
        _ => [e],
    };

    /// <summary>The instances an expression tells from the others of their machine; all of them when it reads <c>$instance</c>.</summary>
    private HashSet<string> NamedBy(Expr e)
    {
        var names = Parts(e).OfType<StrLit>().Select(l => l.Value).Where(IsInstance).ToHashSet(StringComparer.Ordinal);
        foreach (var (kind, name, scope) in e.Names())
        {
            if (kind is "instance" or "self-instance") names.Add(name);
            if (kind == "field" && scope != null) names.Add(scope);
            if (kind == "self") names.UnionWith(_model.Instances.Select(i => i.Name));
        }
        return names;
    }

    private void FindHolders()
    {
        string? Field(FieldRef f, string? self) => (f.Instance is null or "self" ? self : _model.MachineOf(f.Instance).Name) is { } m ? $"{m}.{f.Field}" : null;
        bool Holds(Expr e, string? self) => Parts(e).Any(x => x is SelfName || x is StrLit l && IsInstance(l.Value) || x is FieldRef f && Field(f, self) is { } name && _holders.Contains(name));
        for (var before = -1; before != _holders.Count + _composed.Count;)
        {
            before = _holders.Count + _composed.Count;
            foreach (var a in _model.Actions)
            foreach (var o in a.AllDataOps.Where(o => o.Value != null && Holds(o.Value, a.Machine)))
            {
                var target = $"{(o.Instance == null ? a.Machine : _model.MachineOf(o.Instance).Name)}.{o.Field}";
                _holders.Add(target);
                if (o.Value is Plus || o.Value is FieldRef f && _composed.Contains(Field(f, a.Machine)!)) _composed.Add(target);
            }
            foreach (var inv in _model.Invariants)
            foreach (var c in Parts(inv.Expr).OfType<Compare>())
            {
                if (c.Left is FieldRef l && Holds(c.Right, inv.Machine)) _holders.Add(Field(l, inv.Machine)!);
                if (c.Right is FieldRef r && Holds(c.Left, inv.Machine)) _holders.Add(Field(r, inv.Machine)!);
            }
        }
    }

    public TraceResult Explain(Trace trace)
    {
        var (groups, crowded, unfit) = Split(trace);
        if (unfit != null) return new TraceResult(trace, [], [], [], unfit);
        // Where only some of a machine's ids are looked at, how many there are is not known, nor which id a named instance is.
        var notJudged = _model.Invariants.Where(inv => crowded != null && (inv.Expr.Names().Any(n => n.Kind == "machine" && n.Name == crowded)
            || NamedBy(inv.Expr).Any(i => _model.IndexOf(i) >= 0 && _model.MachineOf(i).Name == crowded))).Select(inv => inv.Name).ToHashSet(StringComparer.Ordinal);
        var subjects = trace.Events.SelectMany(e => e.Subjects).ToHashSet();
        var broken = new List<BrokenRule>();
        foreach (var inv in _model.Invariants)
        {
            var named = NamedBy(inv.Expr);
            foreach (var (_, events) in groups)
            foreach (var e in events.Where(e => e.Sightings.Count > 0))
            {
                if (notJudged.Contains(inv.Name)) break;
                if (broken.Any(b => b.Rule == inv.Name && b.Line == e.Line)) continue;
                switch (BrokenByItself(inv, e, subjects, named))
                {
                    case true: broken.Add(new BrokenRule(inv.Name, e.Line, e.ToString())); break;
                    case null: notJudged.Add(inv.Name); break;
                }
            }
        }
        var budget = _limit;
        var results = new List<GroupResult>();
        foreach (var (ids, events) in groups) results.Add(new Search(this, trace, ids, events).Run(ref budget));
        // A group that is explained may stay so. One that is not may only lack what the ids left out of it did.
        if (crowded != null && results.Any(g => !g.Explained) && SharedBy(crowded) is { } shared)
            unfit = $"{crowded} has more ids than the model has instances, and they are not independent of each other: {shared}. Give the model more instances, or write a trace for each";
        return new TraceResult(trace, results, [.. broken.OrderBy(b => b.Line)], [.. notJudged.Order(StringComparer.Ordinal)], unfit);
    }

    /// <summary>What ties the instances of a machine to each other, so that some of them cannot be judged without the rest; null when nothing does.</summary>
    private string? SharedBy(string machine)
    {
        string? MachineOf(string? instance) => instance is null or "self" ? null : _model.MachineOf(instance).Name;
        foreach (var a in _model.Actions)
        {
            var changed = a.AllEffects.Select(e => e.Machine ?? MachineOf(e.Instance)).Concat(a.AllDataOps.Select(o => MachineOf(o.Instance))).OfType<string>().ToList();
            if (changed.Count > 0 && (a.Machine == machine || changed.Contains(machine))) return $"{a.Name} of {a.Machine} changes {string.Join(" and ", changed.Distinct())}";
            foreach (var e in a.AllDataOps.Select(o => o.Value).Append(a.Requires).OfType<Expr>())
                if (e.Names().Any(n => n.Kind == "machine" && n.Name == machine) || NamedBy(e).Any(i => MachineOf(i) == machine))
                    return $"{a.Name} of {a.Machine} depends on other instances of {machine}";
        }
        return null;
    }

    /// <summary>
    /// The groups of ids that are judged one by one: all together, unless a machine has more ids than the model has instances for.
    /// Then as many of that machine's ids as fit, in the order they come up, each time with everything else.
    /// </summary>
    private (List<(IReadOnlyList<string> Ids, IReadOnlyList<TraceEvent> Events)> Groups, string? Crowded, string? Unfit) Split(Trace trace)
    {
        var crowded = new List<(MachineDef Machine, List<string> Ids, int Room)>();
        foreach (var m in _model.Machines)
        {
            var ids = trace.Events.SelectMany(e => e.Subjects).Where(s => s.Machine == m.Name).Select(s => s.Id).OfType<string>().Distinct().ToList();
            var free = ids.Where(id => m.Instances.All(i => i.Name != id)).ToList();
            var room = m.Instances.Count - (ids.Count - free.Count);
            if (free.Count > room) crowded.Add((m, free, room));
        }
        if (crowded.Count == 0) return ([([], trace.Events)], null, null);
        if (crowded.Count > 1)
            return ([], null, $"{string.Join(" and ", crowded.Select(c => $"{c.Machine.Name} ({c.Ids.Count} ids, {c.Machine.Instances.Count} instances)"))} " +
                              "have more ids than the model has instances, and which of them belong together cannot be told: write a trace for each, or give the model more instances");
        var (machine, all, fits) = crowded[0];
        if (fits == 0) return ([], null, $"every instance of {machine.Name} is named by the trace, and none is left for {all[0]}");
        if (trace.Events.FirstOrDefault(e => e.Subjects.Any(s => s.Machine == machine.Name && s.Id == null)) is { } nameless)
            return ([], null, $"{machine.Name} has more ids than the model has instances, so line {nameless.Line} has to say which one it means");
        var every = all.ToHashSet(StringComparer.Ordinal);
        var groups = new List<(IReadOnlyList<string>, IReadOnlyList<TraceEvent>)>();
        foreach (var ids in all.Chunk(fits))
        {
            bool Left(string m, string? id) => m == machine.Name && every.Contains(id!) && !ids.Contains(id);
            var events = new List<TraceEvent>();
            foreach (var e in trace.Events)
            {
                if (e.Action != null)
                {
                    if (!Left(e.Action.Machine, e.Id)) events.Add(e);
                }
                else if (e.Sightings.Where(s => !Left(s.Machine.Name, s.Id)).ToList() is { Count: > 0 } some) events.Add(e with { Sightings = some });
            }
            groups.Add((ids, events));
        }
        return (groups, machine.Name, null);
    }

    /// <summary>
    /// True when the rule is false for what was seen, whichever instances the ids are and whatever state the unseen ones are in;
    /// null when there are too many ways to try. A field that may be off by a tolerance, or a text that can be read as more than
    /// one thing, counts as not seen. Instances the rule does not name (<paramref name="named"/>) are alike to it, so one stands for all.
    /// </summary>
    private bool? BrokenByItself(InvariantDef inv, TraceEvent e, HashSet<(string Machine, string? Id)> subjects, HashSet<string> named)
    {
        var read = inv.Reads(_model);
        var seen = e.Sightings.Where(s => read.Contains(s.Machine.Name)).ToList();
        if (seen.Count == 0 || seen.Any(s => !s.Matches.Any())) return false;
        var states = _model.Initial.States.ToArray();
        var taken = new Sighting?[states.Length];
        var tried = 0;
        var data = _model.HasData ? inv.ReadsData : false;
        // With no way at all to place what was seen, nothing was tried and nothing is shown.
        return Assign(0) is var every && tried == 0 ? false : every;

        // Each returns true when every way from here on is broken, and stops at the first that is not.
        bool? Assign(int k)
        {
            if (k == seen.Count) return Complete(0, new Dictionary<string, int>(StringComparer.Ordinal));
            var s = seen[k];
            bool? all = true;
            var placed = false;
            for (var i = 0; i < states.Length; i++)
            {
                var inst = _model.Instances[i];
                if (inst.Machine != s.Machine.Name || taken[i] != null) continue;
                if (s.Id != null && inst.Name != s.Id && (s.Machine.Instances.Any(x => x.Name == s.Id) || subjects.Contains((inst.Machine, inst.Name)))) continue;
                if (!named.Contains(inst.Name))
                {
                    if (placed) continue;
                    placed = true;
                }
                taken[i] = s;
                foreach (var state in s.Matches)
                {
                    states[i] = state.Name;
                    if (Assign(k + 1) is var r && r != true) all = r;
                    if (all != true) break;
                }
                taken[i] = null;
                states[i] = inst.Initial;
                if (all != true) return all;
            }
            return all;
        }

        // Least: per machine, the state the unseen instances before this one that are alike to the rule have reached; which of them has which does not matter.
        bool? Complete(int i, Dictionary<string, int> least)
        {
            while (i < states.Length && (taken[i] != null || !read.Contains(_model.Instances[i].Machine))) i++;
            if (i == states.Length)
                return ++tried > MostCompletions ? null : Semantics.BrokenFor(_model, inv, new World([.. states]), data ? Data() : null) != null;
            var before = states[i];
            var inst = _model.Instances[i];
            var alike = !named.Contains(inst.Name);
            var from = alike ? least.GetValueOrDefault(inst.Machine) : 0;
            var options = _model.Machine(inst.Machine).States;
            bool? all = true;
            for (var o = from; o < options.Count && all == true; o++)
            {
                states[i] = options[o].Name;
                if (alike) least[inst.Machine] = o;
                all = Complete(i + 1, least);
            }
            if (alike) least[inst.Machine] = from;
            states[i] = before;
            return all;
        }

        DataValues Data() => new([.. _model.DataSlots.Select(slot =>
        {
            var s = taken[_model.IndexOf(slot.Instance.Name)];
            if (s == null || slot.Field.Tolerance > 0 || !s.Fields.TryGetValue(slot.Field.Name, out var v)) return Unknown.Value;
            var field = $"{slot.Field.Machine}.{slot.Field.Name}";
            if (v is not string text || !_holders.Contains(field)) return v;
            if (_composed.Contains(field)) return Unknown.Value;
            // The product has an id where the model has the instance's name. Only a text with one reading says anything.
            var readings = subjects.Where(x => x.Id == text).Take(2).ToList();
            if (IsInstance(text) || _literals.Contains(text)) return readings.Count == 0 || IsInstance(text) ? v : Unknown.Value;
            var at = readings.Count == 1 ? Array.FindIndex(taken, t => t?.Id == text && t.Machine.Name == readings[0].Machine) : -1;
            return at >= 0 ? _model.Instances[at].Name : Unknown.Value;
        })]);
    }

    /// <summary>
    /// The search over one group: a place is the events used so far, the world and data the model is in, and which instance each
    /// id is. The place with the most events behind it goes first, and of those the one with the fewest unseen steps.
    /// </summary>
    private sealed class Search
    {
        /// <param name="Low">The events before this one, in order of their end, are all used.</param>
        /// <param name="Beyond">The events used after it, in order.</param>
        /// <param name="Bound">Per instance, the character of the id it is, or <see cref="Free"/>.</param>
        /// <param name="Gap">Unseen steps since the last event.</param>
        private sealed record Place(int Low, int[] Beyond, World World, DataValues Data, string Bound, int Gap, int Unseen, Place? Before, ExplainedStep? Step)
        {
            public int Used => Low + Beyond.Length;
        }

        private const char Free = '\0';

        /// <summary>How many places may wait for each one the search may visit: past that the memory they take would decide.</summary>
        private const int Waiting = 5;

        private readonly Explainer _x;
        private readonly Model.Model _model;
        private readonly IReadOnlyList<string> _group;
        private readonly List<ActionDef> _hidden;

        /// <summary>The events in order of their end; those of unknown outcome, which have none, stand last, from <see cref="_ended"/> on.</summary>
        private readonly List<TraceEvent> _events;
        private readonly int _ended;

        /// <summary>The earliest begin among the ended events from each index on: past it nothing can be ready.</summary>
        private readonly decimal[] _earliest;

        private readonly List<(string Machine, string Id)> _ids;
        private readonly bool[] _reserved;

        public Search(Explainer x, Trace trace, IReadOnlyList<string> group, IReadOnlyList<TraceEvent> events)
        {
            (_x, _model, _group) = (x, x._model, group);
            _hidden = [.. _model.Actions.Where(a => !a.Follows && !trace.Seen.Contains(a))];
            _events = [.. events.OrderBy(e => e.End).ThenBy(e => e.Begin).ThenBy(e => e.Line)];
            _ended = _events.Count(e => !e.Pending);
            _earliest = new decimal[_ended + 1];
            _earliest[_ended] = decimal.MaxValue;
            for (var i = _ended - 1; i >= 0; i--) _earliest[i] = Math.Min(_events[i].Begin, _earliest[i + 1]);
            _ids = [.. events.SelectMany(e => e.Subjects).Where(s => s.Id != null).Select(s => (s.Machine, s.Id!)).Distinct()];
            _reserved = [.. _model.Instances.Select(i => _ids.Contains((i.Machine, i.Name)))];
        }

        /// <param name="budget">The places the trace's search may still visit, for all its groups.</param>
        public GroupResult Run(ref int budget)
        {
            var start = new Place(0, [], _model.Initial, _model.InitialData, new string(Free, _model.Instances.Count), 0, 0, null, null);
            var seen = new Dictionary<(int, string, World, DataValues, string), int>();
            var queue = new PriorityQueue<Place, (int, int, int)>();
            var order = 0;
            var gaveUp = false;
            var room = (long)_x._limit * Waiting;
            void Add(Place p)
            {
                var key = (p.Low, string.Join(',', p.Beyond), p.World, p.Data, p.Bound);
                if (seen.TryGetValue(key, out var gap) && gap <= p.Gap) return;
                if (seen.Count >= room)
                {
                    gaveUp = true;
                    return;
                }
                seen[key] = p.Gap;
                queue.Enqueue(p, (-p.Used, p.Unseen, order++));
            }
            Add(start);
            var best = start;
            var memory = SearchBound.Current;
            while (queue.TryDequeue(out var p, out _))
            {
                memory.Check(_model, order, order - queue.Count - 1);
                if (p.Used > best.Used) best = p;
                if (p.Low >= _ended) return new GroupResult(_group, true, false, _events.Count, PathTo(p), []);
                if (budget-- <= 0)
                {
                    (budget, gaveUp) = (0, true);
                    break;
                }
                foreach (var i in Ready(p))
                foreach (var (world, data, bound, text) in After(p, _events[i]))
                    Add(Use(p, i) with { World = world, Data = data, Bound = bound, Step = new ExplainedStep(_events[i].Line, text) });
                if (p.Gap < _x._unseen)
                    foreach (var a in _hidden.Where(a => Semantics.ActorsFor(_model, a).Any()))
                    foreach (var i in Distinct(p.World, p.Data, p.Bound, a.Machine))
                    {
                        var name = _model.Instances[i].Name;
                        if (Semantics.Apply(_model, p.World, a, name) is not { } world) continue;
                        // Nobody saw its values: what they decide is unknown from here on.
                        var data = DataSemantics.Apply(_model, p.World, p.Data, a, name, null, null);
                        if (world.Equals(p.World) && data.Equals(p.Data)) continue;
                        Add(p with { World = world, Data = data, Gap = p.Gap + 1, Unseen = p.Unseen + 1, Before = p, Step = new ExplainedStep(null, $"{a.Name} on {Called(p.Bound, i)}") });
                    }
            }
            return new GroupResult(_group, false, gaveUp, _events.Count, PathTo(best), [.. Ready(best).Select(i => new NextEvent(_events[i].Line, _events[i].ToString(), Why(best, _events[i])))]);
        }

        private static List<ExplainedStep> PathTo(Place p)
        {
            var path = new List<ExplainedStep>();
            for (var at = p; at?.Step != null; at = at.Before) path.Add(at.Step);
            path.Reverse();
            return path;
        }

        /// <summary>The unused events that no other unused event ended before.</summary>
        private IEnumerable<int> Ready(Place p)
        {
            var end = p.Low < _ended ? _events[p.Low].End : decimal.MaxValue;
            for (var i = p.Low; i < _ended && _earliest[i] <= end; i++)
                if (_events[i].Begin <= end && Array.BinarySearch(p.Beyond, i) < 0) yield return i;
            for (var i = _ended; i < _events.Count; i++)
                if (_events[i].Begin <= end && Array.BinarySearch(p.Beyond, i) < 0) yield return i;
        }

        private Place Use(Place p, int i)
        {
            var beyond = p.Beyond.Append(i).Order().ToList();
            var low = p.Low;
            while (low < _ended && beyond.Count > 0 && beyond[0] == low)
            {
                beyond.RemoveAt(0);
                low++;
            }
            return p with { Low = low, Beyond = [.. beyond], Gap = 0, Before = p };
        }

        /// <summary>The instances of a machine that differ: of free ones in the same state with the same data, one will do.</summary>
        private IEnumerable<int> Distinct(World world, DataValues data, string bound, string machine)
        {
            var alike = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < _model.Instances.Count; i++)
            {
                var inst = _model.Instances[i];
                if (inst.Machine != machine) continue;
                if (bound[i] == Free && !_reserved[i] && !_x._named.Contains(inst.Name))
                {
                    var values = _model.Machine(machine).Fields.Select(f => Values.Format(data[_model.SlotOf(inst.Name, f.Name)]));
                    if (!alike.Add($"{world[i]}\n{string.Join('\n', values)}")) continue;
                }
                yield return i;
            }
        }

        private char Letter(string machine, string id)
        {
            var i = _ids.IndexOf((machine, id));
            if (i < 0)
            {
                i = _ids.Count;
                _ids.Add((machine, id));
            }
            return (char)(i + 1);
        }

        /// <summary>The instances an id can be here, each with the ids as they are once it is.</summary>
        private IEnumerable<(int Instance, string Bound)> Instances(World world, DataValues data, string bound, string machine, string? id)
        {
            if (id == null) return Distinct(world, data, bound, machine).Select(i => (i, bound));
            var letter = Letter(machine, id);
            if (bound.IndexOf(letter) is >= 0 and var at) return [(at, bound)];
            if (_model.Machine(machine).Instances.Any(i => i.Name == id)) return [(_model.IndexOf(id), Bind(bound, _model.IndexOf(id), letter))];
            return Distinct(world, data, bound, machine).Where(i => bound[i] == Free && !_reserved[i]).Select(i => (i, Bind(bound, i, letter)));
        }

        private static string Bind(string bound, int i, char letter) => string.Concat(bound.AsSpan(0, i), [letter], bound.AsSpan(i + 1));

        private string Called(string bound, int i) => bound[i] == Free ? _model.Instances[i].Name : _ids[bound[i] - 1].Id;

        /// <summary>Every way the event fits here: the world, data and ids after it.</summary>
        private IEnumerable<(World World, DataValues Data, string Bound, string Text)> After(Place p, TraceEvent e)
        {
            if (e.Action is not { } action)
                return Seen(p.World, p.Data, p.Bound, e.Sightings, 0).Select(r => (p.World, r.Data, r.Bound, e.ToString()));
            return Acted(p, e, action);
        }

        private IEnumerable<(World, DataValues, string, string)> Acted(Place p, TraceEvent e, ActionDef action)
        {
            foreach (var (i, bound) in Instances(p.World, p.Data, p.Bound, action.Machine, e.Id))
            {
                var name = _model.Instances[i].Name;
                var reasons = Reasons(p.World, e, i);
                if (e.Outcome == "refused")
                {
                    if (reasons.Any(r => CodeFits(e, r.Code))) yield return (p.World, p.Data, bound, e.ToString());
                }
                else if (reasons.Count == 0)
                {
                    // A value the trace does not give is unknown, not the default.
                    var args = action.Params.Where(x => e.Args.ContainsKey(x.Name)).ToDictionary(x => x.Name, x => Params.Value(x, e.Args[x.Name])!, StringComparer.Ordinal);
                    yield return (Semantics.Apply(_model, p.World, action, name)!, DataSemantics.Apply(_model, p.World, p.Data, action, name, args, e.Reported), bound, e.ToString());
                }
            }
        }

        private static bool CodeFits(TraceEvent e, string? expected) => e.Code == null || expected == null || e.Code == expected;

        /// <summary>
        /// Everything the model has against the event at this instance, with the code it names for that. All of it, because the model does not
        /// say what the product looks at first. A guard that is only the model's own bound, or one the product waits for, is nothing it refuses.
        /// </summary>
        private List<(string Reason, string? Code)> Reasons(World world, TraceEvent e, int i)
        {
            var action = e.Action!;
            var state = world[i];
            var refused = e.Outcome == "refused";
            // Who tried it and with what may be left out. A refusal may then be for any role, or for a value nobody told.
            var roles = e.Role != null ? [e.Role] : refused ? _model.Actors.Select(a => a.Role).Distinct().DefaultIfEmpty("").ToList() : [""];
            var found = new List<(string, string?)>();
            void Add(string reason, IEnumerable<string> by) => found.AddRange(by.Select(role => (reason, action.RefusalCodeFor(state, reason, role))).Distinct());
            if (Semantics.MoveFor(action, state) == null) Add("state", roles);
            if (action.Requires != null && !action.Requires.Holds(_model, world, _model.Instances[i].Name) && !((action.RequiresIsBound || action.RequiresWaits) && refused)) Add("guard", roles);
            if (e.Role != null || refused) Add("role", roles.Where(role => !action.AllowsRole(role)));
            foreach (var x in action.Params)
                if (e.Args.TryGetValue(x.Name, out var value) ? !Params.InDomain(x, value) : refused && Limited(x))
                    found.AddRange(x.Refusal != null ? [("param", x.Refusal)] : roles.Select(role => ("param", action.RefusalCodeFor(state, "param", role))).Distinct());
            return found;
        }

        /// <summary>Whether there is any value outside the parameter's domain.</summary>
        private static bool Limited(ParamDef p) => p.Type != "string" || p.MinLength > 0 || p.MaxLength != null;

        /// <summary>Every way the sightings from the k-th on fit this world. A value the model did not know is known once it was seen.</summary>
        private IEnumerable<(DataValues Data, string Bound)> Seen(World world, DataValues data, string bound, IReadOnlyList<Sighting> sightings, int k)
        {
            if (k == sightings.Count) return [(data, bound)];
            var s = sightings[k];
            return from at in Instances(world, data, bound, s.Machine.Name, s.Id)
                   where s.Matches.Any(m => m.Name == world[at.Instance])
                   let read = Read(data, at.Bound, at.Instance, s)
                   where read != null
                   from rest in Seen(world, read.Value.Data, read.Value.Bound, sightings, k + 1)
                   select rest;
        }

        private (DataValues Data, string Bound)? Read(DataValues data, string bound, int instance, Sighting s)
        {
            foreach (var (field, observed) in s.Fields)
            {
                var slot = _model.SlotOf(_model.Instances[instance].Name, field);
                var expected = data[slot];
                var holder = $"{s.Machine.Name}.{field}";
                if (_x._composed.Contains(holder)) continue;
                if (expected is Unknown)
                {
                    // Known from here on, unless it may be off by a tolerance.
                    if (s.Machine.Field(field)!.Tolerance == 0) data = data.With(slot, observed);
                }
                else if (Values.Agree(s.Machine.Field(field)!, expected, observed)) continue;
                else if (expected is string name && observed is string id && _model.IndexOf(name) is >= 0 and var other && id.Length > 0 && _x._holders.Contains(holder))
                {
                    // The model wrote an instance's name ($instance) where the product has its id, which no event may have named so far.
                    var letter = Letter(_model.Instances[other].Machine, id);
                    if (bound[other] == letter) continue;
                    if (bound[other] != Free || _reserved[other] || bound.Contains(letter)) return null;
                    bound = Bind(bound, other, letter);
                }
                else return null;
            }
            return (data, bound);
        }

        private string Why(Place p, TraceEvent e)
        {
            if (e.Action is { } action)
            {
                var at = Instances(p.World, p.Data, p.Bound, action.Machine, e.Id).Select(x => x.Instance).ToList();
                if (at.Count == 0) return $"no instance of {action.Machine} is left for it";
                return string.Join("; ", at.Select(i =>
                {
                    var reasons = Reasons(p.World, e, i);
                    var here = $"{Called(p.Bound, i)} is {p.World[i]}";
                    if (reasons.Count == 0) return e.Outcome == "refused" ? $"{here}, where the model {(action.RequiresWaits && !action.Requires!.Holds(_model, p.World, _model.Instances[i].Name) ? "has it wait" : "allows it")}" : $"{here}, where it is possible, but nothing after it fits";
                    return e.Outcome == "refused" && !reasons.Any(r => CodeFits(e, r.Code))
                        ? $"{here}, where the model's code is {string.Join(" or ", reasons.Select(r => r.Code).Distinct())}"
                        : e.Outcome == "refused" ? $"{here}, where the model refuses it too, but nothing after it fits"
                        : $"{here}, where the model forbids it ({string.Join(", ", reasons.Select(r => r.Reason).Distinct())})";
                }));
            }
            foreach (var s in e.Sightings)
            {
                if (!s.Matches.Any()) return $"the model has no state {s.State} of {s.Machine.Name}";
                var at = Instances(p.World, p.Data, p.Bound, s.Machine.Name, s.Id).Select(x => x.Instance).ToList();
                if (at.Count == 0) return $"no instance of {s.Machine.Name} is left for {s.Id}";
                if (at.All(i => s.Matches.All(m => m.Name != p.World[i]) || Read(p.Data, p.Bound, i, s) == null))
                    return "in the model " + string.Join("; ", at.Select(i => $"{Called(p.Bound, i)} is {p.World[i]}" + string.Concat(s.Fields.Keys.Select(f =>
                        $", {f}={Values.Format(p.Data[_model.SlotOf(_model.Instances[i].Name, f)])}"))));
            }
            return "it fits here, but nothing after it does, or the states seen together do not fit together";
        }
    }
}
