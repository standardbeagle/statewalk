using Statewalk.Driver;
using Statewalk.Engine;
using Statewalk.Model;

namespace Statewalk.Runner;

/// <summary>
/// A step the product is about to take by itself and the model does not have there. No scenario asks for one, since scenarios are made of the
/// model's steps: only the driver can show it (<see cref="Reply.Ready"/>).
/// </summary>
internal static class ExtraStep
{
    /// <summary>The kind of failure.</summary>
    public const string Kind = "extra-step";

    /// <summary>
    /// Why the model does not have the step in this world; null when it does, or has it wait. What the driver left open may be anything: one
    /// instance, and one value of a parameter, for which the model has it is enough.
    /// </summary>
    public static string? Why(Model.Model model, World world, ReadyStep ready)
    {
        // A binder's model lacks what others perform, and the product does that all the same.
        model = model.Whole;
        if (model.Machines.FirstOrDefault(m => m.Name == ready.Machine) is not { } machine) return $"it has no machine '{ready.Machine}'";
        if (machine.Actions.FirstOrDefault(a => a.Name == ready.Action) is not { } action) return $"{machine.Name} has no action '{ready.Action}'";
        if (ready.Args?.Keys.FirstOrDefault(k => action.Params.All(p => p.Name != k)) is { } odd) return $"{machine.Name}.{action.Name} has no parameter '{odd}'";
        var instances = machine.Instances.Where(i => ready.Instance == null || i.Name == ready.Instance).ToList();
        if (instances.Count == 0) return $"{machine.Name} has no instance '{ready.Instance}'";
        string? why = null;
        foreach (var instance in instances)
        foreach (var bound in model.Bindings(action))
        {
            var step = new Step(bound, instance.Name, bound.BoundActor);
            if (Refusals.ReasonFor(model, world, step, ready.Args) is not { } reason || reason == Probe.Wait) return null;
            var role = bound.BoundActor is { } actor ? model.Actor(actor)!.Role : "";
            why ??= Refusals.Explain(model, world, new Probe(step, reason, world[model.IndexOf(instance.Name)], role), ready.Args);
        }
        return why;
    }
}
