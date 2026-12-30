using Statewalk.Engine;
using Statewalk.Model;

namespace Statewalk.Spaces;

/// <summary>What a proof of a model speaks for, and which models have none (docs/design/state-spaces.md, "Proved").</summary>
public static class ProofScope
{
    /// <summary>What stands in the way of a proof, by name; empty when nothing does.</summary>
    public static IReadOnlyList<string> Obstacles(Model.Model model) =>
    [
        .. model.Actions.Where(a => a.Follows).Select(a => $"{a.Machine}.{a.Name} follows by itself (follows=#true)"),
        .. model.DataSlots.Where((s, i) => model.IsFact(i) && s.Field.Type == "string").Select(s => $"the text {s.Field.Machine}.{s.Field.Name} decides something").Distinct(),
// To a checker for all states a read of nothing is some value or other, and what follows from it would count as proved.
        .. model.ReadsThrough ? ["something is read, or changed, through a reference that can be none"] : Array.Empty<string>(),
        // Then the search has the states without the data, and so has the module.
        .. model.Decides ? [] : model.Invariants.SelectMany(i => SpanningRules.ReadBy(model, i)).Where(n => n.Contains('.')).Distinct().Select(n => $"{n} is read by a rule and decides nothing: declare its range (min=, max=)"),
        .. model.Invariants.Count == 0 ? ["the model has no invariant to prove"] : Array.Empty<string>(),
    ];

    /// <summary>
    /// The machines of which there may be any number: two or more that start the same, and that nothing names, refers to or looks at together. A step then
    /// reads the one that acts and what is not alike, and a rule reads one of them, so two show all that many can do.
    /// </summary>
    public static IReadOnlyList<string> AnyNumberOf(Model.Model model)
    {
        var named = new HashSet<string>(StringComparer.Ordinal);
        void Name(string? machine)
        {
            if (machine != null) named.Add(machine);
        }
        void Read(Expr? e)
        {
            if (e == null) return;
            foreach (var m in SpaceSize.MachinesIn(model, e)) Name(m);
            foreach (var (kind, name, _) in e.Names())
                // Which instance acts is itself a name.
                if (kind == "self-instance") Name(model.MachineOf(name).Name);
                else if (kind == "self") named.UnionWith(model.Machines.Select(m => m.Name));
        }
        foreach (var i in model.Invariants) Read(i.Expr);
        foreach (var m in model.Machines)
        {
            foreach (var f in m.Fields) Name(f.Ref);
            foreach (var s in m.States) Read(s.When);
            foreach (var a in m.Actions)
            {
                Read(a.Requires);
                foreach (var p in a.Params) Name(p.Ref);
                foreach (var c in a.Cases) Read(c.When);
                foreach (var o in a.AllDataOps)
                {
                    Read(o.When);
                    Read(o.Value);
                    if (o.Instance is { } on && model.IndexOf(on) >= 0) Name(model.MachineOf(on).Name);
                }
                foreach (var e in a.AllEffects)
                {
                    Read(e.When);
                    Name(e.Machine ?? model.MachineOf(e.Instance!).Name);
                }
            }
        }
        // A set of records or words of a machine's names is a reference as well.
        var instances = model.Instances.Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var word in model.DataSlots.SelectMany(s => s.Field.OneOf).Concat(model.Actions.SelectMany(a => a.Params).SelectMany(p => p.Choices)).Where(instances.Contains)) Name(model.MachineOf(word).Name);
        return [.. model.Machines.Where(m => m.Instances.Count > 1 && !named.Contains(m.Name)
            && m.Instances.All(i => i.Initial == m.Instances[0].Initial && m.Fields.All(f => Equals(i.InitialOf(f), m.Instances[0].InitialOf(f))))).Select(m => m.Name)];
    }

    /// <summary>In words: which instances the proof is for.</summary>
    public static string Describe(Model.Model model)
    {
        var any = AnyNumberOf(model);
        return string.Join(", ", model.Machines.Where(m => m.Instances.Count > 0).Select(m => any.Contains(m.Name) ? $"any number of {m.Name}" : $"{m.Instances.Count} of {m.Name}, as declared"));
    }
}
