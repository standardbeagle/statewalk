using Statewalk.Model;

namespace Statewalk.Engine;

/// <summary>
/// An attempt the model forbids, which the product must refuse without changing anything.
/// <see cref="Reason"/> says why the model forbids it: <c>state</c> (no move from the instance's
/// state), <c>guard</c> (its requires does not hold), <c>role</c> (the actor's role may not) or
/// <c>param</c> (a parameter's value is outside its declared domain). <see cref="Wait"/> is no refusal: the
/// product must wait, and change nothing meanwhile.
/// </summary>
public sealed record Probe(Step Step, string Reason, string InstanceState, string Role)
{
    public const string Wait = "wait";

    /// <summary>True when the model says the product waits here (a guard marked <c>waits=#true</c> does not hold).</summary>
    public bool Waits => Reason == Wait;

    public string Key => $"{Step.Action.Machine}.{Step.Action.Name} {Step.Instance}@{InstanceState} by {Role} ({Reason})";

    /// <summary>True when the role has no route to attempt the action (<c>no-route</c>): the probe is listed not checked, never sent.</summary>
    public bool NoRoute => Reason == "role" && Step.Action.NoRoute.Contains(Role);

    /// <summary>The refusal code the model names for this probe, or null when it names none.</summary>
    public string? ExpectedCode(IReadOnlyDictionary<string, string>? args = null)
    {
        if (Reason == "param" && Params.FirstOutOfDomain(Step.Action, args) is { Refusal: { } code }) return code;
        return Step.Action.RefusalCodeFor(InstanceState, Reason, Role);
    }
}

public static class Refusals
{
    /// <summary>Why the model forbids a step in a world: state, guard, role, param or wait; null when it allows it. An attempt waits only when all else allows it.</summary>
    public static string? ReasonFor(Model.Model model, World world, Step step, IReadOnlyDictionary<string, string>? args = null)
    {
        var st = world[model.IndexOf(step.Instance)];
        if (Semantics.MoveFor(step.Action, st) == null) return "state";
        if (!step.Action.RequiresWaits && !GuardHolds()) return "guard";
        if (step.Actor != null && !Semantics.ActorAllowed(model, step.Action, step.Actor)) return "role";
        if (Params.FirstOutOfDomain(step.Action, args) != null) return "param";
        return step.Action.RequiresWaits && !GuardHolds() ? Probe.Wait : null;

        bool GuardHolds() => step.Action.Requires == null || step.Action.Requires.Holds(model, world, step.Instance);
    }

    /// <summary>
    /// The forbidden attempts worth making in a world, in declaration order. Skipped, because the
    /// product cannot be asked them: environment actions (time passing cannot be refused) and those that only follow another; any action
    /// on an instance that is not created yet (its identity is the model's, not the product's), except a
    /// creating action, which is tried on the first such instance when its guard or the role forbids it;
    /// and a guard marked <c>bound=#true</c>, which is the model's limit, not the product's.
    /// </summary>
    public static IEnumerable<Probe> In(Model.Model model, World world) => Attempts(model, world).Where(p => !p.Waits);

    /// <summary>The attempts that must wait in a world. Each leaves a call open in the product, so a scenario ends with one.</summary>
    public static IEnumerable<Probe> WaitsIn(Model.Model model, World world) => Attempts(model, world).Where(p => p.Waits);

    private static IEnumerable<Probe> Attempts(Model.Model model, World world)
    {
        foreach (var m in model.Machines)
        foreach (var a in m.Actions)
        {
            if (a.Environment || a.Follows) continue;
            var allowedActors = Semantics.ActorsFor(model, a).ToList();
            var forbiddenRoles = model.Actors.Where(x => !a.AllowsRole(x.Role)).GroupBy(x => x.Role).Select(g => g.First()).ToList();
            if (a.Creates)
            {
                var fresh = m.Instances.FirstOrDefault(inst => m.State(world[model.IndexOf(inst.Name)]).Unborn && Semantics.MoveFor(a, world[model.IndexOf(inst.Name)]) != null);
                if (fresh == null) continue;
                var st = world[model.IndexOf(fresh.Name)];
                if (!Semantics.Enabled(model, world, a, fresh.Name))
                {
                    if (allowedActors.Count > 0 && !a.RequiresIsBound) yield return new Probe(new Step(a, fresh.Name, allowedActors[0].Name), a.RequiresWaits ? Probe.Wait : "guard", st, allowedActors[0].Role);
                    continue;
                }
                foreach (var actor in forbiddenRoles) yield return new Probe(new Step(a, fresh.Name, actor.Name), "role", st, actor.Role);
                continue;
            }
            foreach (var inst in m.Instances)
            {
                var st = world[model.IndexOf(inst.Name)];
                if (m.State(st).Unborn) continue;
                if (!Semantics.Enabled(model, world, a, inst.Name))
                {
                    if (allowedActors.Count == 0) continue;
                    var reason = Semantics.MoveFor(a, st) == null ? "state" : a.RequiresWaits ? Probe.Wait : "guard";
                    if (reason == "guard" && a.RequiresIsBound) continue;
                    yield return new Probe(new Step(a, inst.Name, allowedActors[0].Name), reason, st, allowedActors[0].Role);
                    continue;
                }
                foreach (var actor in forbiddenRoles) yield return new Probe(new Step(a, inst.Name, actor.Name), "role", st, actor.Role);
            }
        }
    }
}
