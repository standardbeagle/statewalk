using System.Collections.Concurrent;

namespace Statewalk.Model;

/// <summary>
/// Which data of a model decides something: the fields a guard, a case, a view or a rule reads, those their values are
/// made from, and the parameters that feed either. A field nothing reads stays out of the search and adds no world.
/// </summary>
internal sealed class Deciding
{
    private readonly Model _model;
    private readonly HashSet<(string Machine, string Field)> _fields = [];
    private readonly Dictionary<(string Machine, string Action), IReadOnlyList<ParamDef>> _params = [];
    /// <summary>Filled as actions are asked for, by every worker of a run: whoever comes first, all get the one list (<see cref="Engine.Refusals"/> compares by identity).</summary>
    private readonly ConcurrentDictionary<(string Machine, string Action), IReadOnlyList<ActionDef>> _bindings = new();
    private readonly HashSet<(string Machine, string Action)> _byActor = [];

    public bool Any { get; }

    public bool ReadsThrough { get; }

    /// <summary>Per slot of <see cref="Model.DataSlots"/>: whether it is part of the worlds.</summary>
    public bool[] Facts { get; }

    public Deciding(Model model)
    {
        _model = model;
        IEnumerable<Expr> Conditions(ActionDef a) => a.Cases.Select(c => c.When).Append(a.Requires).Concat(a.RefusalCodes.Select(r => r.When)).Concat(a.AllEffects.Select(e => e.When)).OfType<Expr>();
        static IEnumerable<Expr> Reads(DataOp o) => new[] { o.When, o.Value }.OfType<Expr>();
        bool ReadsData(Expr e) => e.Names().Any(n => n.Kind is "field" or "param");
        // Who acts is known to the search only when the action is bound to it, so one that reads it anywhere is.
        foreach (var a in model.Actions.Concat(model.BrowserSteps).Where(a => a.Params.All(p => p.Name != ActionDef.Actor)))
            if (Conditions(a).Concat(a.AllDataOps.SelectMany(Reads)).SelectMany(e => e.Names()).Any(n => n is { Kind: "param", Name: ActionDef.Actor })) _byActor.Add((a.Machine, a.Name));
        Any = _byActor.Count > 0 || model.Machines.Any(m => m.IsView || m.Fields.Any(f => f.Type is "bool" or "choice" or "set" || f.Min != null || f.Max != null)
                                      || m.Instances.Any(i => i.Initials.Count > 0)
                                      || m.Actions.Any(a => a.Cases.Count > 0 || a.AllDataOps.Any(o => o.When != null) || a.AllEffects.Any(e => e.When != null) || a.RefusalCodes.Any(r => r.When != null) || Conditions(a).Any(ReadsData)))
              || model.Eventually.Any(e => ReadsData(e.Expr));
        Facts = new bool[model.DataSlots.Count];
        ReadsThrough = model.Machines.SelectMany(m => m.Actions).SelectMany(a => Conditions(a).Concat(a.AllDataOps.SelectMany(Reads)))
            .Concat(model.Invariants.Select(i => i.Expr)).Concat(model.Eventually.Select(e => e.Expr)).Any(e => e.Names().Any(n => n.Kind == "none"));
        if (!Any) return;

        var open = new Queue<(Expr Read, string? Machine)>();
        foreach (var i in model.Invariants) open.Enqueue((i.Expr, i.Machine));
        foreach (var e in model.Eventually) open.Enqueue((e.Expr, null));
        foreach (var m in model.Machines)
        {
            foreach (var s in m.States.Where(s => s.When != null)) open.Enqueue((s.When!, m.Name));
            foreach (var a in m.Actions)
            foreach (var c in Conditions(a)) open.Enqueue((c, m.Name));
        }
        while (open.TryDequeue(out var next))
            foreach (var (_, field, scope) in next.Read.Names().Where(n => n.Kind == "field"))
            {
                var machine = scope is null or "self" ? next.Machine : model.IndexOf(scope) < 0 ? null : model.MachineOf(scope).Name;
                if (machine == null || !_fields.Add((machine, field))) continue;
                // What a value is made from decides as much as the value does.
                foreach (var m in model.Machines)
                foreach (var o in m.Actions.SelectMany(a => a.AllDataOps).Where(o => Target(m.Name, o) == (machine, field)))
                foreach (var read in Reads(o)) open.Enqueue((read, m.Name));
            }
        for (var i = 0; i < Facts.Length; i++) Facts[i] = _fields.Contains((model.DataSlots[i].Field.Machine, model.DataSlots[i].Field.Name));
        foreach (var a in model.Actions.Concat(model.BrowserSteps))
        {
            var read = Conditions(a).Concat(a.AllDataOps.Where(o => _fields.Contains(Target(a.Machine, o))).SelectMany(Reads))
                .SelectMany(e => e.Names()).Where(n => n.Kind == "param").Select(n => n.Name).ToHashSet();
            _params[(a.Machine, a.Name)] = [.. a.Params.Where(p => read.Contains(p.Name))];
        }
    }

    private (string Machine, string Field) Target(string machine, DataOp o) => (o.Instance == null || _model.IndexOf(o.Instance) < 0 ? machine : _model.MachineOf(o.Instance).Name, o.Field);

    public IReadOnlyList<ParamDef> ParamsOf(ActionDef a) => _params.GetValueOrDefault((a.Machine, a.Name)) ?? [];

    public IReadOnlyList<ActionDef> Bindings(ActionDef a)
    {
        if (_bindings.TryGetValue((a.Machine, a.Name), out var known)) return known;
        var ps = ParamsOf(a);
        if (ps.Count == 0 && !ReadsActor(a)) return [a];
        // Those who may come first: a refusal that has nothing to do with who asks is tried with the first.
        IEnumerable<List<(string, object)>> all = ReadsActor(a) ? _model.Actors.OrderBy(x => a.AllowsRole(x.Role) ? 0 : 1).Select(x => new List<(string, object)> { (ActionDef.Actor, x.Name) }) : [[]];
        foreach (var p in ps) all = all.SelectMany(sofar => ValuesOf(p).Select(v => sofar.Append((p.Name, v)).ToList()));
        return _bindings.GetOrAdd((a.Machine, a.Name), [.. all.Select(v => a with { Bound = new ArgValues(v) })]);
    }

    /// <summary>Every value of a parameter that decides something: which one matters is for the model to say, not for a sample.</summary>
    public static IEnumerable<object> ValuesOf(ParamDef p)
    {
        if (!p.IsInt)
        {
            foreach (var v in p.Type == "bool" ? ["true", "false"] : p.Choices) yield return v;
            yield break;
        }
        for (var n = p.Min!.Value; n <= p.Max!.Value; n++) yield return n;
    }

    public bool ReadsActor(ActionDef a) => _byActor.Contains((a.Machine, a.Name));

    public ActionDef? Bind(ActionDef a, IReadOnlyDictionary<string, string>? args, string? actor)
    {
        var ps = ParamsOf(a);
        if (ps.Count == 0 && !ReadsActor(a)) return a;
        var values = new List<(string, object)>();
        if (ReadsActor(a))
        {
            if ((actor ?? a.BoundActor) is not { } who) return null;
            values.Add((ActionDef.Actor, who));
        }
        foreach (var p in ps)
        {
            var text = Params.TextOf(a, p, args);
            if (!Params.InDomain(p, text)) return null;
            values.Add((p.Name, Params.Value(p, text)!));
        }
        return a with { Bound = new ArgValues(values) };
    }
}
