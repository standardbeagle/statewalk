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

    public string Key => $"{Step.Action.Machine}.{Step.Action.Name} {Step.Instance}{(Step.Action.Bound == null ? "" : $" with {Step.Action.Bound}")}@{InstanceState} by {Role} ({Reason})";

    /// <summary>True when the role has no route to attempt the action (<c>no-route</c>): the probe is listed not checked, never sent.</summary>
    public bool NoRoute => Reason == "role" && Step.Action.NoRoute.Contains(Role);

    /// <summary>The refusal code the model names for this probe, or null when it names none.</summary>
    public string? ExpectedCode(IReadOnlyDictionary<string, string>? args = null)
    {
        if (Reason == "param" && Params.FirstOutOfDomain(Step.Action, args) is { Refusal: { } code }) return code;
        return Step.Action.RefusalCodeFor(InstanceState, Reason, Role, Holding);
    }

    /// <summary>Which of the action's refusal codes with a condition have it met where the probe is made, by position.</summary>
    public string Holding { get; init; } = "";

    /// <summary>The probe, with what the world it is made in says about its refusal.</summary>
    public Probe In(Model.Model model, World world)
    {
        if (Step.Action.RefusalCodes.All(r => r.When == null)) return this;
        var env = new WorldEnv(model, world, null, Step.Instance, Step.Action.Bound);
        return this with { Holding = string.Join(",", Step.Action.RefusalCodes.Select((r, i) => (r, i)).Where(x => x.r.When?.Holds(env) == true).Select(x => x.i)) };
    }
}

public static class Refusals
{
    /// <summary>Why the model forbids a step in a world: state, guard, role, param or wait; null when it allows it. An attempt waits only when all else allows it.</summary>
    public static string? ReasonFor(Model.Model model, World world, Step step, IReadOnlyDictionary<string, string>? args = null)
    {
        // A value outside its domain of a parameter that decides: there is no telling which case it would be.
        if (model.Bind(step.Action, args, step.Actor) is not { } action) return "param";
        step = step with { Action = action };
        if (Semantics.MoveIn(model, world, action, step.Instance) == null) return "state";
        if (!step.Action.RequiresWaits && !GuardHolds()) return "guard";
        if (step.Actor != null && !Semantics.ActorAllowed(model, step.Action, step.Actor)) return "role";
        if (Params.FirstOutOfDomain(step.Action, args) != null) return "param";
        return step.Action.RequiresWaits && !GuardHolds() ? Probe.Wait : null;

        bool GuardHolds() => Semantics.Allowed(model, world, step.Action, step.Instance);
    }

    /// <summary>Says in words why the model forbids an attempt in a world.</summary>
    public static string Explain(Model.Model model, World world, Probe probe, IReadOnlyDictionary<string, string>? args = null) => probe.Reason switch
    {
        "state" when probe.Step.Action.Cases.Count > 0 => $"no case of {probe.Step.Action.Name} holds in {world.Describe(model)}",
        "state" => $"{probe.Step.Instance} is {probe.InstanceState} and {probe.Step.Action.Name} has no move from it",
        "guard" => $"requires '{probe.Step.Action.RequiresText}' does not hold in {world.Describe(model)}",
        "role" => $"role '{probe.Role}' may not {probe.Step.Action.Name}",
        "param" => $"'{Params.FirstOutOfDomain(probe.Step.Action, args)?.Name}' is outside its domain",
        _ => "the scenario expects a refusal",
    };

    /// <summary>
    /// The forbidden attempts worth making in a world, in declaration order. Skipped, because the
    /// product cannot be asked them: environment actions (time passing cannot be refused) and those that only follow another; any action
    /// on an instance that is not created yet (its identity is the model's, not the product's), except a
    /// creating action, which is tried on the first such instance when its guard or the role forbids it;
    /// and a guard marked <c>bound=#true</c>, which is the model's limit, not the product's.
    /// </summary>
    public static IEnumerable<Probe> In(Model.Model model, World world) => Attempts(model, world).Where(p => !p.Waits).Select(p => p.In(model, world));

    /// <summary>The attempts that must wait in a world. Each leaves a call open in the product, so a scenario ends with one.</summary>
    public static IEnumerable<Probe> WaitsIn(Model.Model model, World world) => Attempts(model, world).Where(p => p.Waits);

    /// <summary>The refusals of <see cref="In"/>, or the waits, of every world of the space: one per <see cref="Probe.Key"/>, as the first world that has it makes it.</summary>
    public static IEnumerable<Probe> Anywhere(StateSpace space, bool waits)
    {
        var model = space.Model;
        // Most attempts are the same few in every world, so they are told apart by themselves before their keys are made.
        var (met, seen, keys) = (model.Instances.Select(_ => new List<string>()).ToArray(), new HashSet<Probe>(ReferenceEqualityComparer.Instance), new HashSet<string>(StringComparer.Ordinal));
        foreach (var w in space.States)
        foreach (var p in Attempts(model, w, BringsNew(w)))
            if (p.Waits == waits && seen.Add(p) && keys.Add(p.Key)) yield return waits ? p : p.In(model, w);

        bool BringsNew(World w)
        {
            var any = false;
            for (var i = 0; i < met.Length; i++)
            {
                if (met[i].Contains(w[i])) continue;
                met[i].Add(w[i]);
                any = true;
            }
            return any;
        }
    }

    /// <param name="bringsNew">False when each instance was in its state in some world asked about before: then what depends on nothing else is left out.</param>
    private static IEnumerable<Probe> Attempts(Model.Model model, World world, bool bringsNew = true)
    {
        foreach (var a in model.BoundActions)
        {
            var action = a.Action;
            if (action.Environment || action.Follows || !bringsNew && a.LooksAtItselfAlone) continue;
            for (var i = 0; i < a.Steps.Length; i++)
            {
                var (name, state) = (a.Steps[i].Instance, world[a.At[i]]);
                if (a.Machine.Unborn(state) != action.Creates) continue;
                var move = Semantics.MoveIn(model, world, action, name, state);
                // Of the instances that are not created yet, the first is tried.
                if (action.Creates && move == null) continue;
                if (move == null || !Semantics.Allowed(model, world, action, name))
                {
                    var skipped = move == null ? !a.IsFirst && action.Cases.Count == 0 : action.RequiresIsBound && (action.Creates || !action.RequiresWaits);
                    if (a.Actors.Length > 0 && !skipped) yield return a.Refused(i, state, byGuard: move != null);
                }
                // Who may is no matter of what is asked: a role is tried with the first values the model allows there.
                else if (a.Forbidden.Length > 0 && !a.Before.Any(b => Semantics.Enabled(model, world, b, name)))
                    for (var f = 0; f < a.Forbidden.Length; f++) yield return a.ByRole(i, state, f);
                if (action.Creates) break;
            }
        }
    }
}
