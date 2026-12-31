using Statewalk.Model;

namespace Statewalk.Engine;

/// <summary>
/// An action as a step or an attempt asks for it, bound to the values that decide (<see cref="Model.Model.Bindings"/>), with all the model says
/// about it that no world changes: who may, who may not, and the steps and probes there can be of it. Worked out once for a model
/// (<see cref="Model.Model.BoundActions"/>), since a search asks for each in every world.
/// </summary>
internal sealed class BoundAction
{
    private const int State = 0, Guard = 1, Role = 2;

    /// <summary>By instance, state and reason. Made when first asked for; whoever of a run's workers comes last makes an equal one.</summary>
    private readonly Probe?[][] _probes;

    public BoundAction(Model.Model model, MachineDef machine, ActionDef declared, ActionDef action)
    {
        (Machine, Action) = (machine, action);
        Actors = [.. Semantics.ActorsFor(model, action)];
        Forbidden = [.. model.Actors.Where(x => !action.AllowsRole(x.Role) && (action.BoundActor ?? x.Name) == x.Name).GroupBy(x => x.Role).Select(g => g.First())];
        var bindings = model.Bindings(declared);
        IsFirst = ReferenceEquals(action, bindings[0]);
        Before = [.. bindings.TakeWhile(b => !ReferenceEquals(b, action)).Where(b => b.BoundActor == action.BoundActor)];
        Steps = [.. machine.Instances.Select(i => new Step(action, i.Name))];
        At = [.. machine.Instances.Select(i => model.IndexOf(i.Name))];
        _probes = [.. machine.Instances.Select(_ => new Probe?[machine.States.Count * (Role + Forbidden.Length)])];
    }

    public MachineDef Machine { get; }

    public ActionDef Action { get; }

    /// <summary>Who may perform it, in declaration order.</summary>
    public ActorDef[] Actors { get; }

    /// <summary>The first actor of each role that may not.</summary>
    public ActorDef[] Forbidden { get; }

    /// <summary>It is bound to the first values of its action.</summary>
    public bool IsFirst { get; }

    /// <summary>The same action bound to other values that come before these, by the same actor.</summary>
    public ActionDef[] Before { get; }

    /// <summary>The step on each instance of the machine, which every edge that takes it shares.</summary>
    public Step[] Steps { get; }

    /// <summary>Where each instance's state stands in a <see cref="World"/>.</summary>
    public int[] At { get; }

    /// <summary>What is forbidden of it depends on nothing but the state of the instance it is asked for.</summary>
    public bool LooksAtItselfAlone => Action.Requires == null && Action.Cases.Count == 0 && !Action.Creates;

    /// <summary>The attempt on an instance in a state that has no move there, or whose guard does not hold.</summary>
    public Probe Refused(int instance, string state, bool byGuard) =>
        ProbeOf(instance, state, byGuard ? Guard : State, byGuard ? Action.RequiresWaits ? Probe.Wait : "guard" : "state", Actors[0]);

    /// <summary>The attempt by somebody of a role that may not.</summary>
    public Probe ByRole(int instance, string state, int forbidden) => ProbeOf(instance, state, Role + forbidden, "role", Forbidden[forbidden]);

    private Probe ProbeOf(int instance, string state, int reason, string name, ActorDef actor)
    {
        var s = 0;
        while (Machine.States[s].Name != state) s++;
        ref var probe = ref _probes[instance][s * (Role + Forbidden.Length) + reason];
        return Volatile.Read(ref probe) ?? (probe = new Probe(Steps[instance] with { Actor = actor.Name }, name, state, actor.Role));
    }
}
