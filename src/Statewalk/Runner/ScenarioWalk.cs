using Statewalk.Engine;
using Statewalk.Model;
using Statewalk.Scenarios;

namespace Statewalk.Runner;

/// <summary>One thing a scenario asks of the product, and what the model says comes of it. <paramref name="Code"/> is the refusal code the scenario names.</summary>
public sealed record Attempt(Step Step, IReadOnlyDictionary<string, string> Args, Expected Expect, string? Code = null);

/// <summary>
/// The model's side of a scenario, from the reset on: which steps each line stands for, and the state and data the model
/// has after each of them. It knows no driver: who sends the steps and compares what comes back is the caller's matter.
/// </summary>
public sealed class ScenarioWalk(Model.Model model)
{
    private static readonly IReadOnlyDictionary<string, string> NoArgs = new Dictionary<string, string>();

    public World World { get; private set; } = model.Initial;

    public DataValues Data { get; private set; } = model.InitialData;

    /// <summary>The data as the last step alone left it, before anything followed.</summary>
    public DataValues Moved { get; private set; } = model.InitialData;

    /// <summary>
    /// What a line of a valid scenario asks for from here: the shortest way for Given and Navigate, one attempt for Do, and
    /// nothing for Expect. <paramref name="next"/> is the line after it, which says whether a Do is to be refused or to wait.
    /// Null when the model has no way to the state the line names.
    /// </summary>
    public IReadOnlyList<Attempt>? AttemptsOf(ScenarioStep line, ScenarioStep? next)
    {
        switch (line)
        {
            case GivenStep g:
                return WayTo(g.Instance, g.State, g.Actor);
            case NavigateStep n:
                return WayTo(n.Instance, n.State, n.Actor);
            case DoStep d:
                var action = model.MachineOf(d.Instance).ActionNamed(d.Action)!;
                var step = new Step(model.Bind(action, d.Args, d.Actor) ?? action, d.Instance, d.Actor);
                return [next switch
                {
                    ExpectRefusedStep r => new Attempt(step, d.Args, Expected.Refused, r.Code),
                    ExpectWaitingStep => new Attempt(step, d.Args, Expected.Waiting),
                    _ => new Attempt(step, d.Args, Expected.Done),
                }];
            default:
                return [];
        }
    }

    private IReadOnlyList<Attempt>? WayTo(string instance, string state, string? actor) =>
        Planner.To(model, World, instance, state, actor)?.Select(s => new Attempt(s, NoArgs, Expected.Done)).ToList();

    /// <summary>Goes on over a step the model allows, with all that follows it. <paramref name="reported"/> are the values the driver reported.</summary>
    public void Take(Step step, IReadOnlyDictionary<string, string> args, IReadOnlyDictionary<string, object>? reported)
    {
        var typed = Params.Typed(step.Action, args);
        var next = Semantics.Apply(model, World, step.Action, step.Instance)!;
        Moved = DataSemantics.Move(model, World, Data, step.Action, step.Instance, typed, reported);
        Data = DataSemantics.Apply(model, World, Data, step.Action, step.Instance, typed, reported);
        World = next;
    }

    /// <summary>Goes on from these values in place of the model's own: what was seen, where it agrees with them.</summary>
    public void GoOnFrom(DataValues data) => Data = data;

    /// <summary>Goes on from a world that was seen, where nothing says that the model's own has to hold.</summary>
    public void GoOnFrom(World world) => World = world;
}
