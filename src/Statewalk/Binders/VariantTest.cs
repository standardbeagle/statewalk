using System.Diagnostics;
using Statewalk.Driver;
using Statewalk.Engine;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;

namespace Statewalk.Binders;

/// <summary>One rule a variant breaks, and how a driver is asked about it; <see cref="Untestable"/> says why it cannot be.</summary>
public sealed record VariantCase(string Name, string? Untestable)
{
    /// <summary>The path up to the first step where the model and the variant part, as the model has it: it must pass.</summary>
    public Scenario? Control { get; init; }

    /// <summary>The same path as the variant has it: it must fail.</summary>
    public Scenario? Wrong { get; init; }

    public Model.Model? WrongModel { get; init; }

    /// <summary>Where they part.</summary>
    public string At { get; init; } = "";

    /// <summary>They part only in data that depends on a value the product reports: it may report one that hides the difference.</summary>
    public bool MayBeHidden { get; init; }
}

/// <summary>
/// Tests a binder by variants: the product is right and the model is wrong on purpose. The path on which a variant breaks its
/// rule runs up to the step where the variant and the model first differ in something the binder sees. As the model has it, it
/// must pass (or the failure below would say nothing about the variant); as the variant has it, the binder must report a mismatch.
/// </summary>
public sealed class VariantTest
{
    private readonly Model.Model _model;
    private readonly BinderDef? _binder;
    private readonly string? _adapter;

    /// <summary>The cases of every variant, in declaration order, one for each rule its <c>expect</c> names.</summary>
    public IReadOnlyList<VariantCase> Cases { get; }

    /// <summary>The model as the binder has it: only the actions it performs. Without a binder, the driver performs and observes everything.</summary>
    public VariantTest(Model.Model model, BinderDef? binder, string? adapter, Func<string, Model.Model> variant)
    {
        _model = binder?.Narrow(model) ?? model;
        _binder = binder;
        _adapter = adapter;
        Cases = [.. model.Variants.SelectMany(v => CasesOf(v, variant(v.Name)))];
    }

    private bool Observes(string machine) => _binder?.CanObserve(machine) ?? true;

    private string Who => _binder == null ? "the driver" : $"binder '{_binder.Name}'";

    private bool Can(Model.Model m, World w, Step s) => Semantics.MoveFor(s.Action, w[m.IndexOf(s.Instance)])!.HasSurface(_adapter);

    private IEnumerable<VariantCase> CasesOf(VariantDef def, Model.Model full)
    {
        // The product knows nothing of variants: it is asked for the model it is built for.
        var variant = (_binder?.Narrow(full) ?? full) with { Name = _model.Name, Fixture = _model.Fixture };
        string NameOf(string rule) => $"variant {def.Name}: {rule}";
        if (!variant.Instances.Select(i => (i.Name, i.Machine)).SequenceEqual(_model.Instances.Select(i => (i.Name, i.Machine))))
            return def.Expect.Select(r => new VariantCase(NameOf(r), "the variant has other instances than the model, which the product cannot be asked for"));
        var space = StateSpace.Explore(variant, can: (w, s) => Can(variant, w, s));
        var data = new Lazy<DataSpace>(() => DataSpace.Explore(variant, can: (w, s) => Can(variant, w, s)));
        return def.Expect.Select(rule =>
        {
            var truncated = space.Truncated;
            IReadOnlyList<DataStep>? path;
            if (rule == VariantDef.Deadlock)
            {
                // Judged on the whole variant: a binder that does not perform the way out has not found a deadlock.
                var stuck = space.States.FirstOrDefault(w => !Semantics.EnabledSteps(full, w).Any() && !Semantics.Settled(full, w) && !Semantics.AtCapacity(full, w));
                path = stuck == null ? null : Plain(space.PathTo(stuck));
            }
            else
            {
                path = space.Violations.FirstOrDefault(v => v.Kind == "invariant" && v.Rule == rule) is { } broken ? Plain(broken.Path) : null;
                if (path == null && variant.HasData)
                {
                    path = data.Value.Violations.FirstOrDefault(v => v.Rule == rule)?.Path;
                    truncated |= data.Value.Truncated;
                }
            }
            if (path == null) return new VariantCase(NameOf(rule), $"nothing {Who} performs leads to where it breaks{(truncated ? " within the state limit" : "")}");
            return Part(NameOf(rule), variant, path, rule == VariantDef.Deadlock);
        });
    }

    private static IReadOnlyList<DataStep> Plain(IEnumerable<Step> path)
    {
        var none = new Dictionary<string, object>();
        return [.. path.Select(s => new DataStep(s, none, none))];
    }

    /// <summary>Follows the path in both until they part in something the binder sees.</summary>
    private VariantCase Part(string name, Model.Model variant, IReadOnlyList<DataStep> path, bool deadlock)
    {
        VariantCase No(string why) => new(name, why);
        var (world, values) = (_model.Initial, _model.InitialData);
        var (wrongWorld, wrongValues) = (variant.Initial, variant.InitialData);
        var control = new List<ScenarioStep>();
        var wrong = new List<ScenarioStep>();
        var reported = false;
        VariantCase Yes(string at, bool onlyData = false, Model.Model? model = null) => new(name, null)
        {
            Control = new Scenario(name, "variants", 1, control),
            Wrong = new Scenario(name, "variants", 1, wrong),
            // The rules are not what is asked here: a mismatch is, and it comes from looking at the product.
            WrongModel = (model ?? variant) with { Invariants = [] },
            At = at,
            MayBeHidden = onlyData && reported,
        };

        if (Differs(variant, world, wrongWorld)) return Yes("the start");
        if (DataDiffers(variant, world, values, wrongValues)) return Yes("the start", onlyData: true);
        foreach (var (step, args, reports) in path)
        {
            if (_model.Machine(step.Action.Machine).Actions.FirstOrDefault(a => a.Name == step.Action.Name) is not { } action)
                return No($"the model has no action {step.Action.Machine}.{step.Action.Name}: the variant adds it");
            var actors = Semantics.ActorsFor(variant, step.Action).Where(a => _model.Actor(a.Name)?.Role == a.Role).ToList();
            if (actors.Count == 0) return No($"the model has no actor for {step}: the variant adds one");
            var actor = actors.FirstOrDefault(a => action.AllowsRole(a.Role)) ?? actors[0];
            var texts = args.ToDictionary(kv => kv.Key, kv => Text(kv.Value), StringComparer.Ordinal);
            // A parameter the variant adds is nothing the model can be asked with.
            var own = texts.Where(kv => action.Params.Any(p => p.Name == kv.Key)).ToDictionary(StringComparer.Ordinal);
            var asked = new Step(action, step.Instance, actor.Name);
            reported |= reports.Count > 0;
            control.Add(Do(control, asked, own));
            wrong.Add(Do(wrong, step with { Actor = actor.Name }, texts));
            if (Refusals.ReasonFor(_model, world, asked, own) is { } reason)
            {
                if (CannotRefuse(action, actor.Role, reason, world[_model.IndexOf(step.Instance)]) is { } why) return No($"the model forbids {asked} there, and {why}");
                control.Add(new ExpectRefusedStep(control.Count + 1, "Expect refused", null));
                return Yes(asked.ToString());
            }
            values = DataSemantics.Apply(_model, world, values, action, step.Instance, Params.Typed(action, own), reports);
            world = Semantics.Apply(_model, world, action, step.Instance)!;
            wrongValues = DataSemantics.Apply(variant, wrongWorld, wrongValues, step.Action, step.Instance, Params.Typed(step.Action, texts), reports);
            wrongWorld = Semantics.Apply(variant, wrongWorld, step.Action, step.Instance)!;
            if (Differs(variant, world, wrongWorld)) return Yes(asked.ToString());
            if (DataDiffers(variant, world, values, wrongValues)) return Yes(asked.ToString(), onlyData: true);
        }

        // Where the variant is stuck the model goes on: the step out is one the variant forbids and the product takes.
        if (deadlock && WayOut(variant, world, wrongWorld) is { } way)
        {
            var none = new Dictionary<string, string>();
            control.Add(Do(control, way.Step, none));
            wrong.Add(Do(wrong, way.Step, none));
            wrong.Add(new ExpectRefusedStep(wrong.Count + 1, "Expect refused", null));
            return Yes(way.Step.ToString(), model: way.Variant);
        }
        var unseen = _model.Machines.Where(m => !Observes(m.Name) && m.Instances.Any(i => world[_model.IndexOf(i.Name)] != wrongWorld[variant.IndexOf(i.Name)])).Select(m => m.Name).ToList();
        return No(unseen.Count > 0
            ? $"it shows only in {string.Join(", ", unseen)}, which {Who} does not observe"
            : $"on the way to where it breaks, the variant shows {Who} nothing that the model does not");
    }

    /// <summary>A step the model allows and the variant does not, and the variant with that action known to it.</summary>
    private (Step Step, Model.Model Variant)? WayOut(Model.Model variant, World world, World wrongWorld)
    {
        foreach (var s in Semantics.EnabledSteps(_model, world).Where(s => Can(_model, world, s)))
        {
            if (Semantics.ActorsFor(_model, s.Action).FirstOrDefault(a => variant.Actor(a.Name)?.Role == a.Role) is not { } actor) continue;
            var step = s with { Actor = actor.Name };
            var known = variant.Machine(s.Action.Machine).Actions.FirstOrDefault(a => a.Name == s.Action.Name);
            if (known != null)
            {
                if (Refusals.ReasonFor(variant, wrongWorld, step with { Action = known }) != null) return (step, variant);
                continue;
            }
            // The variant took the whole action away: to it, the action has no move from anywhere.
            var grafted = variant with
            {
                Machines = [.. variant.Machines.Select(m => m.Name == s.Action.Machine ? m with { Actions = [.. m.Actions, s.Action with { Moves = [] }] } : m)],
            };
            return (step, grafted);
        }
        return null;
    }

    /// <summary>Why the product cannot be asked to refuse this; the same attempts <see cref="Refusals.In"/> leaves out.</summary>
    private string? CannotRefuse(ActionDef action, string role, string reason, string state)
    {
        if (action.Environment) return "what the world does cannot be refused";
        if (reason == "guard" && action.RequiresIsBound) return "only by its own bound (bound=#true), not by a rule of the product";
        if (reason == "role" && action.NoRoute.Contains(role)) return $"role '{role}' has no route to it";
        var unborn = _model.Machine(action.Machine).State(state).Unborn;
        if (action.Creates && !unborn) return "the product cannot be asked to create what exists";
        return !action.Creates && unborn ? "the product cannot be asked about what does not exist yet" : null;
    }

    /// <summary>Compared as the runner does: by what an observation would answer.</summary>
    private bool Differs(Model.Model variant, World a, World b) => _model.Instances.Any(i =>
        Observes(i.Machine) && _model.Machine(i.Machine).State(a[_model.IndexOf(i.Name)]).ObserveAs != variant.Machine(i.Machine).State(b[variant.IndexOf(i.Name)]).ObserveAs);

    private bool DataDiffers(Model.Model variant, World world, DataValues a, DataValues b) => _model.DataSlots.Any(s =>
        Observes(s.Instance.Machine) && !_model.Machine(s.Instance.Machine).State(world[_model.IndexOf(s.Instance.Name)]).Unborn &&
        variant.SlotOf(s.Instance.Name, s.Field.Name) is >= 0 and var slot && !Values.Agree(variant.DataSlots[slot].Field, b[slot], a[_model.SlotOf(s.Instance.Name, s.Field.Name)]));

    private static string Text(object value) => value is long n ? n.ToString(System.Globalization.CultureInfo.InvariantCulture) : value.ToString()!;

    private static DoStep Do(List<ScenarioStep> before, Step s, IReadOnlyDictionary<string, string> args) =>
        new(before.Count + 1, $"Do {s.Action.Name} on {s.Instance} as {s.Actor}{(args.Count == 0 ? "" : " with " + string.Join(", ", args.Select(kv => $"{kv.Key}={kv.Value}")))}", s.Action.Name, s.Instance, s.Actor!, args);

    /// <summary>
    /// Passed: the binder told the variant from the product. Failed: it did not, or it does not show the model itself on this
    /// path. Not checked: it cannot be asked. Error: the driver failed.
    /// </summary>
    public async Task<ScenarioResult> RunAsync(VariantCase c, IDriver driver, RunOptions options, CancellationToken ct = default)
    {
        var clock = Stopwatch.StartNew();
        ScenarioResult Result(Outcome outcome, Failure? failure, IEnumerable<string> performed) => new(c.Name, "variants", outcome, failure, [.. performed], clock.Elapsed);
        Failure Because(string kind, string message) => new(kind, message, c.At, [], [], [], null, []);
        ScenarioResult NotChecked(string why, IEnumerable<string> performed) => Result(Outcome.NotChecked, Because("not-testable", why), performed);

        if (c.Untestable != null) return NotChecked(c.Untestable, []);
        options = options with { Binder = _binder, Adapter = _adapter, ConfirmRepro = false, Refusals = false };
        var control = await new ScenarioRunner(_model, driver, options, new Coverage()).RunAsync(c.Control!, ct);
        var performed = control.Performed.Select(p => $"as the model: {p}").ToList();
        if (control.Outcome != Outcome.Passed)
            return Result(control.Outcome, control.Failure! with { Message = $"the path does not even run as the model has it, so it says nothing of the variant: {control.Failure!.Message}" }, performed);
        if (control.NotChecked is { Count: > 0 } left) return NotChecked(left[0], performed);

        var wrong = await new ScenarioRunner(c.WrongModel!, driver, options, new Coverage()).RunAsync(c.Wrong!, ct);
        performed.AddRange(wrong.Performed.Select(p => $"as the variant: {p}"));
        switch (wrong.Outcome)
        {
            case Outcome.Failed:
                performed.Add($"seen: {wrong.Failure!.Message}");
                return Result(Outcome.Passed, null, performed);
            case Outcome.Passed when wrong.NotChecked is { Count: > 0 } skipped:
                return NotChecked(skipped[0], performed);
            case Outcome.Passed when c.MayBeHidden:
                return NotChecked($"at {c.At} the variant differs only in data that depends on what the product reports, and what it reported hides it", performed);
            case Outcome.Passed:
                return Result(Outcome.Failed, Because("blind", $"{Who} saw no difference at {c.At}: it passes as the model has it and as the variant has it, so it would not see this rule broken there"), performed);
            default:
                return Result(wrong.Outcome, wrong.Failure, performed);
        }
    }
}
