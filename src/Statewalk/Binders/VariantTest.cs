using System.Diagnostics;
using Statewalk.Driver;
using Statewalk.Engine;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;

namespace Statewalk.Binders;

/// <summary>
/// One rule a variant breaks, and how a driver is asked about it; <see cref="Untestable"/> says why it cannot be, unless it says itself
/// that the product is not ready for <see cref="NotReady"/>.
/// </summary>
public sealed record VariantCase(string Name, string? Untestable)
{
    /// <summary>The path up to the first step where the model and the variant part, as the model has it: it must pass.</summary>
    public Scenario? Control { get; init; }

    /// <summary>The same path as the variant has it: it must fail.</summary>
    public Scenario? Wrong { get; init; }

    public Model.Model? WrongModel { get; init; }

    /// <summary>
    /// The step at which they part, when it is the product's own and the model does not have it there: nobody can ask for it. A driver that
    /// reports that action (<see cref="RunOptions.Ready"/>) tells the variant from the product by not reporting it after <see cref="Control"/>.
    /// </summary>
    public ReadyStep? NotReady { get; init; }

    /// <summary>Where they part.</summary>
    public string At { get; init; } = "";

    /// <summary>They part only in data, by so little or in such a value that a right product may hide it: what it reports, or noise within the tolerance.</summary>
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

    private bool Can(Model.Model m, World w, Step s) => Semantics.HasSurface(s.Action, w[m.IndexOf(s.Instance)], _adapter);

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
            var goOn = rule == VariantDef.Deadlock;
            if (rule == VariantDef.Deadlock)
            {
                // Judged on the whole variant: a binder that does not perform the way out has not found a deadlock.
                var stuck = space.States.FirstOrDefault(w => !Semantics.EnabledSteps(full, w).Any() && !Semantics.Settled(full, w) && !Semantics.AtCapacity(full, w));
                path = stuck == null ? null : Plain(space.PathTo(stuck));
            }
            else if (variant.Eventually.FirstOrDefault(e => e.Name == rule) is { } eventually)
            {
                // Judged on the whole variant too: a way on that somebody else performs counts. The path is the driver's own, and
                // goes on as far as it performs the way; best to a world whose whole way it performs.
                var whole = StateSpace.Explore(full);
                truncated |= whole.Truncated;
                var broken = whole.Truncated ? [] : Eventually.All(whole, eventually).Where(o => space.Reachable(o.From)).Select(o => (o.From, o.Way, Own: Own(full, o))).ToList();
                path = broken.OrderByDescending(o => o.Own.Count == o.Way.Count).Select(o => Plain(space.PathTo(o.From).Concat(o.Own))).FirstOrDefault();
                goOn = true;
            }
            else
            {
                path = space.Violations.FirstOrDefault(v => v.Kind == "invariant" && v.Rule == rule) is { } broken ? Plain(broken.Path) : null;
                if (path == null && variant.HasData && !variant.Decides)
                {
                    path = data.Value.Violations.FirstOrDefault(v => v.Rule == rule)?.Path;
                    truncated |= data.Value.Truncated;
                }
            }
            if (path == null) return new VariantCase(NameOf(rule), $"nothing {Who} performs leads to where it breaks{(truncated ? " within the state limit" : "")}");
            return Part(NameOf(rule), variant, path, goOn);
        });
    }

    /// <summary>The way on from a world that breaks the rule, as far as the driver under test performs it.</summary>
    private List<Step> Own(Model.Model full, Overdue overdue)
    {
        var (w, own) = (overdue.From, new List<Step>());
        foreach (var s in overdue.Way)
        {
            if (_binder?.CanPerform(s.Action) == false || !Can(full, w, s)) break;
            own.Add(s);
            w = Semantics.Apply(full, w, s.Action, s.Instance)!;
        }
        return own;
    }

    private static IReadOnlyList<DataStep> Plain(IEnumerable<Step> path)
    {
        var none = new Dictionary<string, object>();
        return [.. path.Select(s => new DataStep(s, none, none))];
    }

    /// <summary>Follows the path in both until they part in something the binder sees.</summary>
    private VariantCase Part(string name, Model.Model variant, IReadOnlyList<DataStep> path, bool goOn)
    {
        VariantCase No(string why) => new(name, why);
        var (world, values) = (_model.Initial, _model.InitialData);
        var (wrongWorld, wrongValues) = (variant.Initial, variant.InitialData);
        var control = new List<ScenarioStep>();
        var wrong = new List<ScenarioStep>();
        var reported = false;
        VariantCase Yes(string at, bool mayBeHidden = false, Model.Model? model = null) => new(name, null)
        {
            Control = new Scenario(name, "variants", 1, control),
            Wrong = new Scenario(name, "variants", 1, wrong),
            WrongModel = AskedOnlyToLook(model ?? variant),
            At = at,
            MayBeHidden = mayBeHidden,
        };

        if (Differs(variant, world, wrongWorld) || DataDifference(variant, world, values, wrongValues) != null)
            return No("the variant differs from the start, and a reset tells the driver nothing of what is expected that it could repeat");
        foreach (var (step, args, reports) in path)
        {
            // Written out, so that both runs send the same: a default may differ.
            var texts = Params.Full(step.Action, args.ToDictionary(kv => kv.Key, kv => Text(kv.Value), StringComparer.Ordinal));
            VariantCase OfItself(string why) => new(name, why)
            {
                Control = new Scenario(name, "variants", 1, control),
                NotReady = new ReadyStep(step.Action.Machine, step.Action.Name, step.Instance, texts),
                At = step.ToString(),
            };
            if (_model.Machine(step.Action.Machine).Actions.FirstOrDefault(a => a.Name == step.Action.Name) is not { } action)
            {
                var added = $"the model has no action {step.Action.Machine}.{step.Action.Name}: the variant adds it";
                return step.Action.Environment ? OfItself(added) : No(added);
            }
            if (action.Follows) return No($"{step.Action.Machine}.{step.Action.Name} follows by itself in the model: nobody performs it there");
            var actors = Semantics.ActorsFor(variant, step.Action).Where(a => _model.Actor(a.Name)?.Role == a.Role).ToList();
            if (actors.Count == 0) return No($"the model has no actor for {step}: the variant adds one");
            var actor = actors.FirstOrDefault(a => action.AllowsRole(a.Role)) ?? actors[0];
            if (!SameParams(action, step.Action)) return No($"the variant gives {step.Action.Machine}.{step.Action.Name} other parameters than the model, which the product does not take");
            var asked = new Step(_model.Bind(action, texts, actor.Name) ?? action, step.Instance, actor.Name);
            var forbidden = Refusals.ReasonFor(_model, world, asked, texts);
            if (action.Environment && forbidden is "state" or "guard") return OfItself($"the model forbids {asked} there, and what the world does cannot be refused");
            reported |= reports.Count > 0;
            control.Add(Do(control, asked, texts));
            wrong.Add(Do(wrong, step with { Actor = actor.Name }, texts));
            if (forbidden is { } reason)
            {
                if (CannotRefuse(action, actor.Role, reason, world[_model.IndexOf(step.Instance)], texts) is { } why) return No($"the model forbids {asked} there, and {why}");
                control.Add(Expected(control, reason));
                return Yes(asked.ToString());
            }
            values = DataSemantics.Apply(_model, world, values, asked.Action, step.Instance, Params.Typed(asked.Action, texts), reports);
            world = Semantics.Apply(_model, world, asked.Action, step.Instance)!;
            wrongValues = DataSemantics.Apply(variant, wrongWorld, wrongValues, step.Action, step.Instance, Params.Typed(step.Action, texts), reports);
            wrongWorld = Semantics.Apply(variant, wrongWorld, step.Action, step.Instance)!;
            if (Differs(variant, world, wrongWorld)) return Yes(asked.ToString());
            if (DataDifference(variant, world, values, wrongValues) is { } hideable) return Yes(asked.ToString(), mayBeHidden: hideable || reported);
            wrongValues = Anchored(variant, values, wrongValues);
        }

        // Where the variant is stuck, or goes in a circle, the model goes on: the step out is one the variant forbids and the product takes.
        if (goOn && WayOut(variant, world, wrongWorld) is { } way)
        {
            var texts = Params.Full(way.Step.Action, null);
            control.Add(Do(control, way.Step, texts));
            wrong.Add(Do(wrong, way.Step, texts));
            wrong.Add(Expected(wrong, Refusals.ReasonFor(way.Variant, wrongWorld, way.Step with { Action = way.Variant.Machine(way.Step.Action.Machine).Actions.First(a => a.Name == way.Step.Action.Name) }, texts)));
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
                if (known.Follows) continue;
                if (SameParams(s.Action, known) && Refusals.ReasonFor(variant, wrongWorld, step with { Action = variant.Bind(known, Params.Full(s.Action, null), step.Actor) ?? known }) != null) return (step, variant);
                continue;
            }
            // The variant took the whole action away: to it, the action has no move from anywhere.
            var grafted = variant with
            {
                Machines = [.. variant.Machines.Select(m => m.Name == s.Action.Machine ? m with { Actions = [.. m.Actions, s.Action with { Moves = [], Cases = [], Effects = [], DataOps = [], Requires = null, RequiresText = null }] } : m)],
            };
            return (step, grafted);
        }
        return null;
    }

    /// <summary>Why the product cannot be asked to refuse this; the same attempts <see cref="Refusals.In"/> leaves out.</summary>
    private string? CannotRefuse(ActionDef action, string role, string reason, string state, IReadOnlyDictionary<string, string> args)
    {
        if (action.Environment) return "what the world does cannot be refused";
        if (reason == "guard" && action.RequiresIsBound) return "only by its own bound (bound=#true), not by a rule of the product";
        if (reason == "role" && action.NoRoute.Contains(role)) return $"role '{role}' has no route to it";
        if (reason == "param" && Params.FirstOutOfDomain(action, args) is { Refusal: null } p) return $"names no refusal for a value of '{p.Name}' outside its domain";
        var unborn = _model.Machine(action.Machine).State(state).Unborn;
        if (action.Creates && !unborn) return "the product cannot be asked to create what exists";
        return !action.Creates && unborn ? "the product cannot be asked about what does not exist yet" : null;
    }

    /// <summary>Compared as the runner does: by what an observation would answer.</summary>
    private bool Differs(Model.Model variant, World a, World b) => _model.Instances.Any(i =>
        Observes(i.Machine) && _model.Machine(i.Machine).State(a[_model.IndexOf(i.Name)]).ObserveAs != variant.Machine(i.Machine).State(b[variant.IndexOf(i.Name)]).ObserveAs);

    /// <summary>
    /// Null when no field the binder sees differs. Otherwise whether every difference may stay hidden though the product is
    /// right: the model does not know the value (the product reports it), or noise within the tolerance can cover it.
    /// </summary>
    private bool? DataDifference(Model.Model variant, World world, DataValues values, DataValues wrong)
    {
        bool? hideable = null;
        foreach (var (instance, field) in _model.DataSlots)
        {
            if (!Observes(instance.Machine) || _model.Machine(instance.Machine).State(world[_model.IndexOf(instance.Name)]).Unborn) continue;
            if (variant.SlotOf(instance.Name, field.Name) is not (>= 0 and var slot)) continue;
            var (right, other, seenAs) = (values[_model.SlotOf(instance.Name, field.Name)], wrong[slot], variant.DataSlots[slot].Field);
            if (Values.Agree(seenAs, other, right)) continue;
            var hides = right is Unknown || right is long r && other is long o && Math.Abs(r - o) <= seenAs.Tolerance + Math.Max(field.Tolerance, seenAs.Tolerance);
            hideable = hides && hideable != false;
        }
        return hideable;
    }

    /// <summary>The variant's data after a step that agreed: the runner goes on from what it observed, which is the product's.</summary>
    private DataValues Anchored(Model.Model variant, DataValues values, DataValues wrong)
    {
        foreach (var (instance, field) in _model.DataSlots)
            if (Observes(instance.Machine) && variant.SlotOf(instance.Name, field.Name) is >= 0 and var slot)
                wrong = wrong.With(slot, values[_model.SlotOf(instance.Name, field.Name)]);
        return wrong;
    }

    /// <summary>
    /// The variant without its rules and refusal codes. A mismatch has to come from looking at the product, not from a code
    /// that a driver with nothing to repeat cannot give.
    /// </summary>
    private static Model.Model AskedOnlyToLook(Model.Model variant) => variant with
    {
        Invariants = [],
        Machines = [.. variant.Machines.Select(m => m with { Actions = [.. m.Actions.Select(a => a with { RefusalCodes = [] })] })],
    };

    private static bool SameParams(ActionDef a, ActionDef b) => a.Params.Select(p => p.Name).ToHashSet(StringComparer.Ordinal).SetEquals(b.Params.Select(p => p.Name));

    private static string Text(object value) => value is long n ? n.ToString(System.Globalization.CultureInfo.InvariantCulture) : value.ToString()!;

    private static ScenarioStep Expected(List<ScenarioStep> before, string? reason) =>
        reason == Probe.Wait ? new ExpectWaitingStep(before.Count + 1, "Expect waiting") : new ExpectRefusedStep(before.Count + 1, "Expect refused", null);

    private static DoStep Do(List<ScenarioStep> before, Step s, IReadOnlyDictionary<string, string> args) =>
        new(before.Count + 1, $"Do {s.Action.Name} on {s.Instance} as {s.Actor}{(args.Count == 0 ? "" : " with " + string.Join(", ", args.Select(kv => $"{kv.Key}={kv.Value}")))}", s.Action.Name, s.Instance, s.Actor!, args);

    /// <summary>Whether a step the driver reported can be this one: nothing it says of it differs.</summary>
    private static bool MayBe(ReadyStep reported, ReadyStep step) =>
        (reported.Machine, reported.Action) == (step.Machine, step.Action) && (reported.Instance ?? step.Instance) == step.Instance
        && (reported.Args ?? []).All(a => step.Args!.GetValueOrDefault(a.Key) == a.Value);

    /// <summary>
    /// Passed: the binder told the variant from the product. Failed: it did not, or it does not show the model itself on this
    /// path. Not checked: it cannot be asked. Error: the driver failed.
    /// </summary>
    public async Task<ScenarioResult> RunAsync(VariantCase c, IDriver driver, RunOptions options, CancellationToken ct = default)
    {
        var clock = Stopwatch.StartNew();
        var disagreements = new List<Disagreement>();
        ScenarioResult Result(Outcome outcome, Failure? failure, IEnumerable<string> performed) => new(c.Name, "variants", outcome, failure, [.. performed], clock.Elapsed) { Disagreements = disagreements };
        Failure Because(string kind, string message) => new(kind, message, c.At, [], [], [], null, []);
        ScenarioResult NotChecked(string why, IEnumerable<string> performed) => Result(Outcome.NotChecked, Because("not-testable", why), performed);

        if (c.Untestable != null && c.NotReady == null) return NotChecked(c.Untestable, []);
        if (c.NotReady is { } own && options.Ready?.Contains($"{own.Machine}.{own.Action}") != true)
            return NotChecked($"{c.Untestable}; only a driver that reports when {own.Machine}.{own.Action} is ready (capability 'ready') can show that it is not", []);
        options = options with { Binder = _binder, Adapter = _adapter, ConfirmRepro = false, Refusals = false };
        var control = await new ScenarioRunner(_model, driver, options, new Coverage()).RunAsync(c.Control!, ct);
        disagreements.AddRange(control.Disagreements);
        var performed = control.Performed.Select(p => $"as the model: {p}").ToList();
        if (control.Outcome != Outcome.Passed)
            return Result(control.Outcome, control.Failure! with { Message = $"the path does not even run as the model has it, so it says nothing of the variant: {control.Failure!.Message}" }, performed);
        if (control.NotChecked is { Count: > 0 } left) return NotChecked(left[0], performed);

        if (c.NotReady is { } extra)
        {
            // The control passed, so every step the driver named is one the model has. What is left is a step it named without saying all of it.
            var reply = await driver.SendAsync(new Request { Op = "ready" }, ct);
            if (!reply.Is("ok") || reply.Ready == null) return Result(Outcome.Error, Because("driver-fault", $"ready: {reply.Message ?? reply.Result}"), performed);
            if (reply.Ready.FirstOrDefault(r => MayBe(r, extra)) is { } open) return NotChecked($"the driver reports {open}, and not whether that is {extra}", performed);
            performed.Add($"seen: the product is not about to take {extra}, which the variant has there");
            return Result(Outcome.Passed, null, performed);
        }

        var wrong = await new ScenarioRunner(c.WrongModel!, driver, options with { Product = _model }, new Coverage()).RunAsync(c.Wrong!, ct);
        disagreements.AddRange(wrong.Disagreements.Except(control.Disagreements));
        performed.AddRange(wrong.Performed.Select(p => $"as the variant: {p}"));
        switch (wrong.Outcome)
        {
            case Outcome.Failed:
                performed.Add($"seen: {wrong.Failure!.Message}");
                return Result(Outcome.Passed, null, performed);
            case Outcome.Passed when wrong.NotChecked is { Count: > 0 } skipped:
                return NotChecked(skipped[0], performed);
            case Outcome.Passed when c.MayBeHidden:
                return NotChecked($"at {c.At} the variant differs only in data, by no more than what the product reports or the tolerance can hide", performed);
            case Outcome.Passed:
                return Result(Outcome.Failed, Because("blind", $"{Who} saw no difference at {c.At}: it passes as the model has it and as the variant has it, so it would not see this rule broken there"), performed);
            default:
                return Result(wrong.Outcome, wrong.Failure, performed);
        }
    }
}
