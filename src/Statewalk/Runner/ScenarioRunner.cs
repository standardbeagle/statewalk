using System.Diagnostics;
using System.Text.Json.Nodes;
using Statewalk.Binders;
using Statewalk.Driver;
using Statewalk.Engine;
using Statewalk.Model;
using Statewalk.Scenarios;

namespace Statewalk.Runner;

public sealed record RunOptions
{
    /// <summary>After every step, try every action the model forbids and expect each refused with no change.</summary>
    public bool Refusals { get; init; }

    /// <summary>On a failure, replay the model's shortest path to it to confirm it reproduces.</summary>
    public bool ConfirmRepro { get; init; } = true;

    /// <summary>
    /// How many times a failure is replayed at most to make its path smaller (<see cref="Shrinker"/>), when it is confirmed at all;
    /// 0 confirms the model's shortest path and shrinks nothing. A run with a <see cref="ReadBack"/> is not shrunk.
    /// </summary>
    public int ShrinkLimit { get; init; }

    /// <summary>How many states are searched for the shortest way to a failure; past that the path the run took is shown.</summary>
    public int SearchLimit { get; init; } = StateSpace.DefaultLimit;

    /// <summary>The <see cref="ShrinkLimit"/> of the commands that take one.</summary>
    public const int DefaultShrinkLimit = 100;

    /// <summary>The adapter the driver runs (<c>--adapter</c>): a move whose declared surface leaves it out is never sent.</summary>
    public string? Adapter { get; init; }

    /// <summary>The driver's hello lists the <c>clock</c> capability, so environment steps with a clock are sent as <c>advance</c>.</summary>
    public bool Clock { get; init; }

    /// <summary>The driver's hello lists the <c>observe-all</c> capability, so all instances are looked at with one request.</summary>
    public bool ObserveAll { get; init; }

    /// <summary>
    /// The actions the driver names whenever the product is about to take them (<see cref="Reply.ReadyActions"/>), when its hello lists the <c>ready</c>
    /// capability: it is then asked after every step which are ready. Null when it cannot say.
    /// </summary>
    public IReadOnlyList<string>? Ready { get; init; }

    /// <summary>The options for a driver that said this hello.</summary>
    public RunOptions For(Reply hello) => this with { Clock = hello.Can("clock"), ObserveAll = hello.Can("observe-all"), Ready = ReadyOf(hello) };

    /// <summary>See <see cref="Ready"/>.</summary>
    public static IReadOnlyList<string>? ReadyOf(Reply hello) => hello.Can("ready") ? hello.ReadyActions ?? [] : null;

    /// <summary>
    /// The binder the driver is run as. It is asked to observe only the machines it declares, and <c>unsupported</c> to a
    /// step it declares it performs is a driver fault: its declaration is wrong.
    /// </summary>
    public BinderDef? Binder { get; init; }

    /// <summary>
    /// The model of the product, when the one that is run is wrong on purpose (a variant): it says which states look alike and how far
    /// two readings of a field may be apart. Null when it is the one that is run.
    /// </summary>
    public Model.Model? Product { get; init; }

    /// <summary>A second way to look at the product, asked after the reset and at the end of a scenario: what one way shows, the product need not have saved.</summary>
    public ReadBack? ReadBack { get; init; }
}

/// <summary>Who reads the product again (<see cref="RunOptions.ReadBack"/>).</summary>
public sealed record ReadBack(BinderDef Binder, IDriver Driver)
{
    /// <summary>The kinds of failure: it was not in the state the scenario starts from, or not in the one it ended in.</summary>
    public const string NotReached = "page-not-reached", SavedWrong = "page-saved-wrong";
}

/// <summary>
/// Runs scenarios against a driver. Deterministic: the model decides every path, the driver's waits are
/// its own (event-driven), and the runner never sleeps. After every step it observes every instance,
/// compares each state and each data field the driver returns with the model, and checks the invariants
/// over what it observed. A driver that can say which steps the product is about to take by itself is asked that too, and one the
/// model does not have there is a failure (<see cref="ExtraStep"/>). An int field that agrees within its tolerance re-anchors the model's value to the
/// observed one, so real-time noise never accumulates across steps.
/// </summary>
/// <remarks>
/// With <see cref="RunOptions.Refusals"/>, each forbidden attempt is tried once per reachable world per run: runners
/// that share one <see cref="ProbeClaims"/> (one per <c>run</c>, across <c>--jobs</c> workers) share that ledger.
/// </remarks>
public sealed class ScenarioRunner(Model.Model model, IDriver driver, RunOptions options, Coverage coverage, TextWriter? log = null, ProbeClaims? probes = null)
{
    private readonly ProbeClaims _probes = probes ?? new ProbeClaims();

    private sealed class Ctx
    {
        public ScenarioWalk Walk = null!;
        public World World => Walk.World;
        public DataValues Data => Walk.Data;
        public readonly List<string> Performed = [];
        public readonly List<string> NotChecked = [];
        public readonly List<Step> Path = [];
        public readonly List<IReadOnlyDictionary<string, string>> PathArgs = [];
        /// <summary>Everything that was sent, with the attempts the model forbids and the step the scenario stopped at, which <see cref="Path"/> leaves out.</summary>
        public readonly List<PathStep> Sent = [];
        public LocalTransition? LastTransition;
        /// <summary>The last step's own transition and those that followed it.</summary>
        public IReadOnlyList<LocalTransition> Transitions = [];
        public readonly List<Artifact> Artifacts = [];
        public readonly List<Disagreement> Disagreements = [];
        public bool Replaying;
        /// <summary>The scenario has come to its wait, which is its last attempt.</summary>
        public bool Waiting;
        /// <summary>The obligations the step or attempt under way is about: what a failure at it speaks of.</summary>
        public List<string> Attempting = [];
        /// <summary>The data as the last look saw it; <see cref="Unknown"/> where the driver left a field out.</summary>
        public DataValues? Seen;
        /// <summary>What a browser step changed that the model promises nothing of, so that the run went on from what was seen; null while it is where the scenario has it.</summary>
        public string? Adrift;
        /// <summary>A field that decides what is allowed and that nobody saw after such a step: nothing after it can be judged.</summary>
        public string? Unseen;
    }

    /// <summary>Stops a scenario: a failure (the product disagreed), an error (nothing could be concluded) or not checked (the driver cannot do a step).</summary>
    private sealed class Stop(Outcome outcome, string kind, string message, World before, Step? failing, bool failingIsProbe, IReadOnlyList<Mismatch>? mismatches = null)
        : Exception(message)
    {
        public Outcome Outcome { get; } = outcome;
        public string Kind { get; } = kind;
        public World Before { get; } = before;
        public Step? Failing { get; } = failing;
        public bool FailingIsProbe { get; } = failingIsProbe;
        public IReadOnlyList<Mismatch> Mismatches { get; } = mismatches ?? [];
        /// <summary>The refusal code, the invariant or the extra step the failure is about.</summary>
        public string? Detail { get; init; }
    }

    public async Task<ScenarioResult> RunAsync(Scenario s, CancellationToken ct = default)
    {
        var clock = Stopwatch.StartNew();
        var problems = ScenarioParser.Validate(model, s);
        if (problems.Count > 0)
            return new ScenarioResult(s.Name, s.File, Outcome.Error,
                new Failure("invalid-scenario", string.Join("; ", problems), null, [], [], [], null, []), [], clock.Elapsed);
        var ctx = new Ctx();
        string? at = null;
        try
        {
            at = ResetLabel;
            await ResetAsync(ctx, ct);
            at = null;
            for (var k = 0; k < s.Steps.Count; k++)
            {
                var step = s.Steps[k];
                // Part of the Do before it, which its attempt says.
                if (step is ExpectRefusedStep or ExpectWaitingStep) continue;
                at = $"{Path.GetFileName(s.File)}:{step.Line}: {step.Text}";
                if (ctx.Adrift != null && step is ExpectStateStep e) ExpectAfterBrowserStep(ctx, e);
                // An Expect of a state asks for nothing: validation proved the model agrees, and the observation after the last step checked the product.
                var attempts = ctx.Walk.AttemptsOf(step, k + 1 < s.Steps.Count ? s.Steps[k + 1] : null)
                               ?? throw new Stop(ctx.Adrift == null ? Outcome.Error : Outcome.NotChecked, ctx.Adrift == null ? "invalid-scenario" : "browser-step", $"the model has no path to {(step is GivenStep g ? $"{g.Instance} {g.State}" : step is NavigateStep n ? $"{n.Instance} {n.State}" : step.Text)}{(ctx.Adrift == null ? "" : $" from where the browser step left it: {ctx.Adrift}")}", ctx.World, null, false);
                foreach (var a in attempts) await AttemptAsync(ctx, a, ct, fromScenario: true);
            }
            await ReadBackAsync(ctx, ReadBack.SavedWrong, "after the last step", ct);
            return new ScenarioResult(s.Name, s.File, Outcome.Passed, null, ctx.Performed, clock.Elapsed, ctx.NotChecked) { Disagreements = ctx.Disagreements };
        }
        catch (Stop stop)
        {
            if (stop.Outcome == Outcome.Failed && stop.Kind is not ("invariant" or ExtraStep.Kind)) coverage.Disagreed.UnionWith(ctx.Attempting);
            var failure = await DescribeAsync(ctx, stop, at, ct);
            return new ScenarioResult(s.Name, s.File, stop.Outcome, failure, ctx.Performed, clock.Elapsed, ctx.NotChecked) { Disagreements = ctx.Disagreements };
        }
    }

    private Probe ProbeOf(World world, Step step, IReadOnlyDictionary<string, string> args) =>
        new Probe(step, Refusals.ReasonFor(model, world, step, args) ?? "scenario", world[model.IndexOf(step.Instance)], model.Actor(step.Actor!)!.Role).In(model, world);

    private async Task ResetAsync(Ctx ctx, CancellationToken ct)
    {
        ctx.Walk = new ScenarioWalk(model);
        ctx.LastTransition = null;
        var reply = await driver.SendAsync(new Request { Op = "reset", Fixture = model.Fixture, Model = model.Name }, ct);
        Collect(ctx, reply);
        ctx.Performed.Add($"{ResetLabel} → {reply.Result}");
        // A build that cannot set up the fixture (a feature it lacks) tells nothing about the product: the
        // scenario is not checked, with the reset named. Only a fault is an error.
        if (reply.Is("unsupported"))
            throw new Stop(Outcome.NotChecked, "fixture-unsupported", $"fixture unsupported: {ResetLabel}: {reply.Message}", ctx.World, null, false);
        if (!reply.Is("ok")) throw new Stop(Outcome.Error, "driver-fault", $"reset: {reply.Message ?? reply.Result}", ctx.World, null, false);
        await ReadBackAsync(ctx, ReadBack.NotReached, "at the start", ct);
        await CheckAsync(ctx, ctx.World, null, ct);
    }

    /// <summary>Compares what the second way shows with the model.</summary>
    private async Task ReadBackAsync(Ctx ctx, string kind, string when, CancellationToken ct)
    {
        if (options.ReadBack is not { } back) return;
        var read = await ReadAsync(ctx, ctx.World, null, () => when, ct, false, back);
        if (read.Mismatches.Concat(read.DataMismatches).ToList() is { Count: > 0 } wrong)
            throw new Stop(Outcome.Failed, kind, $"read through '{back.Binder.Name}' {when}, the product differs from the model", ctx.World, null, false, wrong);
    }

    private string ResetLabel => model.Fixture == null ? "reset" : $"reset (fixture {model.Fixture})";

    private Task AttemptAsync(Ctx ctx, Attempt a, CancellationToken ct, bool fromScenario = false)
    {
        if (ctx.Unseen is { } unseen)
            throw new Stop(Outcome.NotChecked, "browser-step", $"nothing tells whether the model allows {a.Step}: {unseen}", ctx.World, a.Step, false);
        if (ctx.Adrift is { } left && PathStep.Forbids(model, ctx.World, a.Step.Action, a.Step.Instance, a.Step.Actor, a.Args) != null != (a.Expect != Expected.Done))
            throw new Stop(Outcome.NotChecked, "browser-step", $"the model {(a.Expect == Expected.Done ? "has no" : "allows")} {a.Step} from where the browser step left it: {left}", ctx.World, a.Step, false);
        return a.Expect switch
        {
            Expected.Done => PerformAsync(ctx, a.Step, a.Args, ct),
            Expected.Waiting => WaitAsync(ctx, a.Step, a.Args, ct),
            _ => ProbeAsync(ctx, ProbeOf(ctx.World, a.Step, a.Args), a.Args, a.Code, ct, fromScenario),
        };
    }

    /// <summary>Validation compared an Expect with the model's own way. After a browser step that left something else, it is what was seen that has to agree.</summary>
    private void ExpectAfterBrowserStep(Ctx ctx, ExpectStateStep e)
    {
        var machine = model.MachineOf(e.Instance);
        var (expected, seen) = (machine.State(e.State).ObserveAs, machine.State(ctx.World[model.IndexOf(e.Instance)]).ObserveAs);
        if (expected != seen)
            throw new Stop(Outcome.Failed, "state-mismatch", $"the observed state differs from what the scenario expects: {ctx.Adrift}", ctx.World, null, false, [new Mismatch(e.Instance, expected, seen)]);
    }

    /// <summary>What a driver is asked for a step: the call, and what the model expects it to change.</summary>
    internal static Request PerformRequest(Model.Model model, World world, Step step, IReadOnlyDictionary<string, string> args)
    {
        var full = Params.Full(step.Action, args);
        var after = Semantics.Apply(model, world, step.Action, step.Instance);
        var expect = after == null
            ? null
            : model.Instances.Select((inst, i) => (inst, i)).Where(x => world[x.i] != after[x.i])
                .Select(x => new PredictedChange(x.inst.Machine, x.inst.Name, world[x.i], after[x.i])).ToList();
        var clock = step.Action.Clock;
        return new Request
        {
            Op = clock == null ? "perform" : "advance",
            ClockBy = clock?.By,
            ClockTo = clock?.To,
            Machine = step.Action.Machine,
            Action = step.Action.Name,
            Instance = step.Instance,
            Actor = step.Actor,
            Role = model.Actor(step.Actor!)?.Role,
            Args = full,
            Expect = expect,
        };
    }

    private async Task PerformAsync(Ctx ctx, Step step, IReadOnlyDictionary<string, string> args, CancellationToken ct)
    {
        var before = ctx.World;
        ctx.Sent.Add(PathStep.Of(model, before, step, args, Expected.Done));
        var move = Semantics.MoveIn(model, before, step.Action, step.Instance)!;
        if (!move.HasSurface(options.Adapter))
        {
            // The model declares this move has no surface on this adapter (a no-op the ui offers no control for):
            // it is never sent. A move that changes nothing is passed over; one that changes something cannot be
            // stepped past, so the scenario is not checked. Coverage counts the move as satisfied either way.
            if (IsNoOp(before, step, move))
            {
                ctx.Performed.Add($"{step} → passed over: no surface on adapter '{options.Adapter}'");
                ctx.Path.Add(step);
                ctx.PathArgs.Add(args);
                ctx.LastTransition = null;
                return;
            }
            throw new Stop(Outcome.NotChecked, "no-surface", $"{step} has no surface on adapter '{options.Adapter}' (surface {string.Join(", ", move.Surface!)})", before, step, false);
        }
        if (step.Action.Clock != null && !options.Clock)
        {
            if (options.Binder is { } undeclared)
                throw new Stop(Outcome.Error, "driver-fault", $"binder '{undeclared.Name}' declares that it performs {step.Action.Machine}.{step.Action.Name}, which moves the system's clock, and its hello lists no 'clock' capability", before, step, false);
            if (!ctx.Replaying) coverage.UnsupportedSteps.Add($"{step.Action.Machine}.{step.Action.Name}@{before[model.IndexOf(step.Instance)]}");
            throw new Stop(Outcome.NotChecked, "unsupported", $"the driver cannot move the system's clock for {step} (its hello lists no 'clock' capability)", before, step, false);
        }
        // A browser step is no transition of the model: it is counted by itself.
        var browser = step.Action.Browser == null ? null : BrowserSteps.KeyOf(step.Action, move.From);
        ctx.Transitions = browser == null ? LocalTransition.All(model, before, step) : [];
        ctx.Attempting = browser != null ? [Obligation.IdOf(ObligationKind.Browser, browser)] : [.. ctx.Transitions.Select(x => Obligation.IdOf(ObligationKind.Transition, x.ToString())), .. ParamIds(step, args)];
        // Two steps in a row are asked for only at the levels a model names.
        if (browser == null && model.Levels.Count > 0 && ctx.LastTransition is { } last) ctx.Attempting.Add(Obligation.IdOf(ObligationKind.Pair, BinderSpace.PairKey(last, ctx.Transitions[0])));
        var reply = await driver.SendAsync(PerformRequest(model, before, step, args), ct);
        Collect(ctx, reply);
        var line = $"{step} → {reply.Result}{(reply.Code == null ? "" : $" {reply.Code}")}";
        ctx.Performed.Add(line);
        if (!ctx.Replaying) log?.WriteLine($"  {line}");
        switch (reply.Result)
        {
            case "done":
                break;
            case "refused" when step.Action.Clock != null:
                throw new Stop(Outcome.Error, "driver-fault", $"{step}: the driver answered refused to time passing, which cannot be refused ({reply.Code}: {reply.Message})", before, step, false);
            case "refused":
                throw new Stop(Outcome.Failed, "refused-allowed", $"the product refused {step} ({reply.Code}: {reply.Message}), which the model allows", before, step, false) { Detail = reply.Code };
            case "waiting" when step.Action.Clock == null:
                throw new Stop(Outcome.Failed, "waited", $"the product waits at {step}, which the model lets through ({reply.Message})", before, step, false);
            case "unsupported" when options.Binder is { } b:
                throw new Stop(Outcome.Error, "driver-fault", $"binder '{b.Name}' declares that it performs {step.Action.Machine}.{step.Action.Name}, and answered unsupported to {step}: {reply.Message}", before, step, false);
            case "unsupported":
                // The adapter has no surface for this step: nothing was attempted, so nothing about the product is
                // known. The scenario stops as not checked, never as an error and never as a pass.
                if (!ctx.Replaying) coverage.UnsupportedSteps.Add($"{step.Action.Machine}.{step.Action.Name}@{before[model.IndexOf(step.Instance)]}");
                throw new Stop(Outcome.NotChecked, "unsupported", $"the driver cannot perform {step}: {reply.Message}", before, step, false);
            default:
                throw new Stop(Outcome.Error, "driver-fault", $"{step}: {reply.Message ?? reply.Result}", before, step, false);
        }
        ctx.Walk.Take(step, args, Reported(step.Action, reply.Fields));
        ctx.Path.Add(step);
        ctx.PathArgs.Add(args);
        if (browser != null)
        {
            if (!ctx.Replaying) coverage.Browser.Add(browser);
            ctx.LastTransition = null;
            await CheckAsync(ctx, before, step, ct);
            return;
        }
        if (!ctx.Replaying) RecordParams(step, args);
        var t = ctx.Transitions[0];
        if (!ctx.Replaying)
        {
            coverage.Transitions.UnionWith(ctx.Transitions);
            if (ctx.LastTransition != null) coverage.Pairs.Add((ctx.LastTransition, t));
        }
        ctx.LastTransition = t;
        await CheckAsync(ctx, before, step, ct);
    }

    /// <summary>Performs an attempt the model forbids: it must come back refused, and every instance must be unchanged.</summary>
    private async Task ProbeAsync(Ctx ctx, Probe probe, IReadOnlyDictionary<string, string> args, string? expectedCode, CancellationToken ct, bool fromScenario = false)
    {
        var world = ctx.World;
        if (probe.NoRoute)
        {
            // The model says this role has no way to even attempt the action (no control, no route): nothing is
            // sent, and the probe is listed as not checked rather than passed.
            if (!ctx.Replaying)
            {
                coverage.NoRoute.Add(probe.Key);
                if (fromScenario) ctx.NotChecked.Add($"{probe.Step}: role '{probe.Role}' has no route to {probe.Step.Action.Name} (no-route)");
            }
            return;
        }
        ctx.Sent.Add(PathStep.Of(model, world, probe.Step, args, Expected.Refused, expectedCode));
        // Only the value that is refused is shown by the refusal: the others were never accepted.
        var outside = probe.Reason == "param" ? Params.FirstOutOfDomain(probe.Step.Action, args) : null;
        ctx.Attempting = [Obligation.IdOf(ObligationKind.Refusal, probe.Key), .. ParamIds(probe.Step, args, p => p == outside)];
        var reply = await driver.SendAsync(PerformRequest(model, world, probe.Step, args), ct);
        Collect(ctx, reply);
        var (tried, answer) = (probe.Step.ToString(), $"{reply.Result}{(reply.Code == null ? "" : $" {reply.Code}")}");
        ctx.Performed.Add($"{tried} (forbidden: {probe.Reason}) → {answer}");
        if (!ctx.Replaying) log?.WriteLine($"  probe {tried} ({probe.Reason}) → {answer}");
        switch (reply.Result)
        {
            case "refused":
                var expected = expectedCode ?? probe.ExpectedCode(args);
                if (reply.Uncoded == true)
                {
                    if (expected != null && !ctx.Replaying) coverage.CodesUnchecked.Add(probe.Key);
                }
                else if (expected != null)
                {
                    if (reply.Code != expected)
                        throw new Stop(Outcome.Failed, "wrong-refusal", $"{probe.Step} was refused '{reply.Code}', not '{expected}' as the model names ({reply.Message})", world, probe.Step, true) { Detail = $"{reply.Code}, not {expected}" };
                    if (!ctx.Replaying) coverage.CodesChecked.Add(probe.Key);
                }
                if (!ctx.Replaying) RecordParams(probe.Step, args);
                break;
            case "done":
                throw new Stop(Outcome.Failed, "accepted-forbidden", $"the product performed {probe.Step}, which the model forbids ({probe.Reason}: {Why(probe, world)})", world, probe.Step, true);
            case "waiting":
                throw new Stop(Outcome.Failed, "waited", $"the product waits at {probe.Step}, which the model has it refuse ({probe.Reason}: {Why(probe, world)})", world, probe.Step, true);
            case "unsupported":
                if (!ctx.Replaying)
                {
                    coverage.Unsupported.Add(probe.Key);
                    if (reply.Message != null) coverage.UnsupportedWhy.TryAdd(Obligation.IdOf(ObligationKind.Refusal, probe.Key), reply.Message);
                }
                // Nothing was attempted, so nothing changed and nothing was learned: the attempt is listed as
                // not checked on the result and in the coverage, and the scenario goes on.
                if (fromScenario && !ctx.Replaying) ctx.NotChecked.Add($"{probe.Step}: {reply.Message}");
                return;
            default:
                throw new Stop(Outcome.Error, "driver-fault", $"{probe.Step}: {reply.Message ?? reply.Result}", world, probe.Step, true);
        }
        await CheckAsync(ctx, world, probe.Step, ct, probeCheck: true);
        if (ctx.Replaying) return;
        coverage.Refusals.Add(probe.Key);
        // A scenario may name a code of its own. What counts for the model is the model's.
        var named = probe.ExpectedCode(args);
        if (named != null && reply.Uncoded != true && reply.Code != named) coverage.Disagreed.UnionWith(ctx.Attempting);
        else Hold(ctx, named != null && reply.Uncoded == true
            ? $"refused, but the driver could not see the code, which is to be '{named}'"
            : Unseen(ctx, probe.Step, Semantics.Touches(model, probe.Step.Action), probe.Step.Action.AllDataOps));
    }

    /// <summary>
    /// An attempt that has to wait: the driver answers <c>waiting</c> once it knows that the product holds the call, and
    /// nothing may have changed. The call stays open, so the scenario ends here and the next reset has to end the call.
    /// </summary>
    private async Task WaitAsync(Ctx ctx, Step step, IReadOnlyDictionary<string, string> args, CancellationToken ct)
    {
        var world = ctx.World;
        var probe = new Probe(step, Probe.Wait, world[model.IndexOf(step.Instance)], model.Actor(step.Actor!)!.Role);
        if (Semantics.MoveIn(model, world, step.Action, step.Instance) is { } move && !move.HasSurface(options.Adapter))
            throw new Stop(Outcome.NotChecked, "no-surface", $"{step} has no surface on adapter '{options.Adapter}' (surface {string.Join(", ", move.Surface!)})", world, step, true);
        ctx.Waiting = true;
        ctx.Sent.Add(PathStep.Of(model, world, step, args, Expected.Waiting));
        ctx.Attempting = [Obligation.IdOf(ObligationKind.Wait, probe.Key)];
        var reply = await driver.SendAsync(PerformRequest(model, world, step, args), ct);
        Collect(ctx, reply);
        var answer = $"{reply.Result}{(reply.Code == null ? "" : $" {reply.Code}")}";
        ctx.Performed.Add($"{step} (has to wait) → {answer}");
        if (!ctx.Replaying) log?.WriteLine($"  {step} (has to wait) → {answer}");
        switch (reply.Result)
        {
            case "waiting":
                break;
            case "done" or "refused":
                throw new Stop(Outcome.Failed, "did-not-wait", $"the product answered {step} with {answer}, where the model has it wait until {step.Action.RequiresText} ({world.Describe(model)})", world, step, true);
            case "unsupported":
                if (!ctx.Replaying)
                {
                    coverage.WaitsUnsupported.Add(probe.Key);
                    if (reply.Message != null) coverage.UnsupportedWhy.TryAdd(Obligation.IdOf(ObligationKind.Wait, probe.Key), reply.Message);
                    ctx.NotChecked.Add($"{step}: {reply.Message}");
                }
                return;
            default:
                throw new Stop(Outcome.Error, "driver-fault", $"{step}: {reply.Message ?? reply.Result}", world, step, true);
        }
        await CheckAsync(ctx, world, step, ct, probeCheck: true);
        if (ctx.Replaying) return;
        coverage.Waits.Add(probe.Key);
        Hold(ctx, Unseen(ctx, step, Semantics.Touches(model, step.Action), step.Action.AllDataOps));
    }

    /// <summary>Notes that what is under way came out as the model says, or, with <paramref name="unseen"/>, that only a part of it was seen. What is <paramref name="silent"/> would look the same had it not happened.</summary>
    private void Hold(Ctx ctx, string? unseen, IReadOnlySet<string>? silent = null)
    {
        foreach (var id in ctx.Attempting)
        {
            var missed = unseen ?? (silent?.Contains(id) == true ? "nothing the driver shows tells whether it followed" : null);
            if (missed == null) coverage.Held.Add(id);
            else coverage.HalfSeen.TryAdd(id, missed);
        }
    }

    /// <summary>What the last look left out of the machines and fields a step may change; null when it saw them all.</summary>
    private string? Unseen(Ctx ctx, Step step, IEnumerable<string> machines, IEnumerable<DataOp> ops)
    {
        if (machines.Order(StringComparer.Ordinal).FirstOrDefault(m => !Observes(m)) is { } machine) return $"{machine} is not observed";
        foreach (var o in ops.Where(o => o.Kind != "keep"))
        {
            var instance = o.Instance ?? step.Instance;
            var of = model.MachineOf(instance);
            if (!of.State(ctx.World[model.IndexOf(instance)]).Unborn && ctx.Seen![model.SlotOf(instance, o.Field)] is Unknown) return $"the driver left out {of.Name}.{o.Field}";
        }
        return null;
    }

    private static IEnumerable<string> ParamIds(Step step, IReadOnlyDictionary<string, string> args, Func<ParamDef, bool>? which = null) =>
        step.Action.Params.Where(p => which?.Invoke(p) != false).Select(p => Obligation.IdOf(ObligationKind.Param, Coverage.ParamKey(step.Action, p, Params.TextOf(step.Action, p, args))));

    private string Why(Probe probe, World world) => Refusals.Explain(model, world, probe);

    /// <summary>Observes every instance, compares it with the model and checks the invariants; then probes refusals.</summary>
    private async Task CheckAsync(Ctx ctx, World before, Step? step, CancellationToken ct, bool probeCheck = false)
    {
        IReadOnlyList<Taken> taken = step == null || probeCheck || ctx.Waiting ? [] : Semantics.Take(model, before, step.Action, step.Instance);
        // Said only of what went wrong.
        string What()
        {
            var followed = taken.Count < 2 ? "" : $", which {string.Join(" and ", taken.Skip(1).Select(x => x.Step))} follow{(taken.Count == 2 ? "s" : "")}";
            return step == null ? "after reset" : ctx.Waiting ? $"while {step} waits" : probeCheck ? $"after the refused {step}" : $"after {step}{followed}";
        }
        var read = await ReadAsync(ctx, before, step, What, ct, probeCheck);
        var ofState = !probeCheck && step?.Action.Browser is { IsOfState: true };
        if (ofState) read = Promised(ctx, step!, read);
        var (observed, observedData, data, mismatches, dataMismatches) = read;
        if (mismatches.Count > 0)
            throw new Stop(Outcome.Failed, ctx.Waiting ? "wait-changed-state" : probeCheck ? "refusal-changed-state" : "state-mismatch",
                $"the observed state differs from the model {What()}", before, step, probeCheck, mismatches.Concat(dataMismatches).ToList());
        if (dataMismatches.Count > 0)
            throw new Stop(Outcome.Failed, ctx.Waiting ? "wait-changed-data" : probeCheck ? "refusal-changed-data" : "data-mismatch",
                $"the observed data differs from the model {What()}{(ctx.Waiting ? " (a call that waits changes no data)" : ofState ? $" (the state keeps {string.Join(", ", KeptBy(ctx, step!))})" : DataWhy(taken, step, probeCheck))}", before, step, probeCheck, dataMismatches);
        if (ofState) GoOnFromSeen(ctx, step!, observed, data);
        ctx.Walk.GoOnFrom(data);
        var performed = step != null && !probeCheck && !ctx.Replaying;
        var silent = new HashSet<string>(StringComparer.Ordinal);
        var resolved = Resolve(ctx.World, observed);
        var seen = ctx.Seen = new DataValues(observedData);
        if (performed)
        {
            // The driver's `done` speaks for the action performed. For what follows it there is only what was seen afterwards.
            for (var at = 1; at < taken.Count && step!.Action.Browser == null; at++)
                if (!Semantics.Shows(model, taken, at, ctx.Walk.Moved, i => Observes(model.Instances[i].Machine), i => seen[i] is not Unknown))
                    silent.Add(ctx.Attempting[at]);
            Hold(ctx, step!.Action.Browser != null ? UnseenOf(ctx, step) : taken.Select(x =>
            {
                var from = x.Before[model.IndexOf(x.Step.Instance)];
                return Unseen(ctx, x.Step, Semantics.Touches(model, x.Step.Action, from), x.Step.Action.DataOpsFrom(from));
            }).FirstOrDefault(unseen => unseen != null), silent);
        }
        foreach (var inv in model.Invariants)
        {
            if (options.Binder != null && !inv.Reads(model).All(Observes)) continue;
            if (Semantics.BrokenFor(model, inv, resolved, model.HasData ? seen : null) is not { } at)
            {
                if (!performed || ctx.Transitions.Count == 0 || !Semantics.Judged(model, inv, resolved, model.HasData ? seen : null)) continue;
                if (!coverage.Judged.TryGetValue(inv.Name, out var after)) coverage.Judged[inv.Name] = after = [];
                after.UnionWith(ctx.Transitions.Select(x => x.ToString()));
                continue;
            }
            if (!ctx.Replaying) coverage.Disagreed.Add(Obligation.IdOf(ObligationKind.Invariant, inv.Name));
            var over = model.HasData ? $"{resolved.Describe(model)}; {seen.Describe(model)}" : resolved.Describe(model);
            throw new Stop(Outcome.Failed, "invariant", $"invariant '{inv.Name}' ({inv.Text}) does not hold{(at.Length > 0 ? $" for {at}" : "")} over the observed {over}", before, step, probeCheck) { Detail = inv.Name };
        }
        if (ctx.Unseen != null) return;
        await CheckReadyAsync(ctx, before, step, What, ct, probeCheck);
        if (options.Refusals && !ctx.Replaying && !probeCheck) await ProbeAllAsync(ctx, ct);
    }

    private IReadOnlyList<string> KeptBy(Ctx ctx, Step step) => step.Action.Moves.First(m => m.From == ctx.World[model.IndexOf(step.Instance)]).Keeps;

    /// <summary>
    /// What a browser step of a state is held to: that state and the fields it keeps. Of the rest, a state the model does not have is still
    /// wrong, and every other value is taken as it was seen.
    /// </summary>
    private Reading Promised(Ctx ctx, Step step, Reading read)
    {
        var kept = KeptBy(ctx, step).Select(f => model.SlotOf(step.Instance, f)).ToHashSet();
        var names = kept.Select(k => $"{step.Instance}.{model.DataSlots[k].Field.Name}").ToHashSet();
        bool Known(string instance, string state) => model.MachineOf(instance).States.Any(s => s.ObserveAs == state);
        var data = read.Data;
        for (var i = 0; i < model.DataSlots.Count; i++)
        {
            var instance = model.DataSlots[i].Instance;
            if (kept.Contains(i) || !Observes(instance.Machine) || model.MachineOf(instance.Name).State(ctx.World[model.IndexOf(instance.Name)]).Unborn) continue;
            data = data.With(i, read.ObservedData[i]);
        }
        return read with
        {
            Data = data,
            Mismatches = [.. read.Mismatches.Where(m => m.Instance == step.Instance || !Known(m.Instance, m.Observed))],
            DataMismatches = [.. read.DataMismatches.Where(m => names.Contains(m.Instance))],
        };
    }

    /// <summary>The model goes on from what the product shows after a browser step, since it promised only a part of it.</summary>
    private void GoOnFromSeen(Ctx ctx, Step step, string[] observed, DataValues data)
    {
        var (was, seen) = (ctx.World, Resolve(ctx.World, observed));
        var changes = Enumerable.Range(0, seen.Count).Where(i => seen[i] != was[i]).Select(i => $"{model.Instances[i].Name} is {seen[i]}, not {was[i]}").ToList();
        if (was.Facts is { } facts)
        {
            for (var i = 0; i < facts.Count; i++)
            {
                if (facts[i] is Unknown) continue;
                var slot = $"{model.DataSlots[i].Instance.Name}.{model.DataSlots[i].Field.Name}";
                if (data[i] is Unknown) ctx.Unseen ??= $"after {step} the driver left out {slot}, which the model does not say is kept";
                // Within its tolerance the model's own value stays, as after any step.
                if (Values.Agree(model.DataSlots[i].Field, facts[i], data[i])) continue;
                changes.Add($"{slot} is {Values.Format(data[i])}, not {Values.Format(facts[i])}");
                facts = facts.With(i, data[i]);
            }
            seen = seen.With(facts);
        }
        ctx.Walk.GoOnFrom(seen);
        if (changes.Count > 0) ctx.Adrift = $"after {step} {string.Join(", ", changes)}";
    }

    /// <summary>What the last look left out of what a browser step promises; null when it saw it all.</summary>
    private string? UnseenOf(Ctx ctx, Step step)
    {
        if (step.Action.Browser!.Of is { } of)
        {
            var sent = model.MachineOf(step.Instance).ActionNamed(of)!;
            return Unseen(ctx, step, Semantics.Touches(model, sent), sent.AllDataOps);
        }
        return !Observes(step.Action.Machine) ? $"{step.Action.Machine} is not observed"
            : KeptBy(ctx, step).FirstOrDefault(f => ctx.Seen![model.SlotOf(step.Instance, f)] is Unknown) is { } field ? $"the driver left out {step.Action.Machine}.{field}" : null;
    }

    /// <summary>Asks a driver that can say so which steps the product is about to take, and fails at the first the model does not have there.</summary>
    private async Task CheckReadyAsync(Ctx ctx, World before, Step? step, Func<string> what, CancellationToken ct, bool probeCheck)
    {
        if (options.Ready == null) return;
        var reply = await driver.SendAsync(new Request { Op = "ready" }, ct);
        Collect(ctx, reply);
        if (!reply.Is("ok") || reply.Ready == null)
            throw new Stop(Outcome.Error, "driver-fault", $"ready: {reply.Message ?? (reply.Is("ok") ? "the answer has no list of steps" : reply.Result)}", before, step, probeCheck);
        foreach (var ready in reply.Ready)
            if (ExtraStep.Why(model, ctx.World, ready) is { } why)
                throw new Stop(Outcome.Failed, ExtraStep.Kind, $"the product is about to take {ready}, which the model does not have {what()}: {why}", before, step, probeCheck) { Detail = ready.ToString() };
    }

    /// <summary>What a look at every instance showed, and where it differs from the model. <see cref="Data"/> is the model's own, with each value that agrees as it was seen.</summary>
    private sealed record Reading(string[] Observed, object[] ObservedData, DataValues Data, IReadOnlyList<Mismatch> Mismatches, IReadOnlyList<Mismatch> DataMismatches);

    /// <summary>The instances this driver is asked about at every look.</summary>
    private List<Look>? _looks;

    /// <summary>Observes every instance and compares it with the model. What a difference means is the caller's to say.</summary>
    private async Task<Reading> ReadAsync(Ctx ctx, World before, Step? step, Func<string> what, CancellationToken ct, bool probeCheck, ReadBack? through = null)
    {
        var observed = new string[model.Instances.Count];
        var mismatches = new List<Mismatch>();
        var dataMismatches = new List<Mismatch>();
        var observedData = new object[model.DataSlots.Count];
        var data = ctx.Data;
        bool Looks(InstanceDef inst) => through?.Binder.CanObserve(inst.Machine) ?? Observes(inst.Machine);
        var asked = through?.Driver ?? driver;
        List<Look> AllLooks() => [.. model.Instances.Where(Looks).Select(i => new Look(i.Machine, i.Name))];
        Queue<Reply>? all = null;
        if (options.ObserveAll && (through == null ? _looks ??= AllLooks() : AllLooks()) is { Count: > 1 } looks)
        {
            var reply = await asked.SendAsync(new Request { Op = "observe", All = looks }, ct);
            Collect(ctx, reply);
            if (!reply.Is("ok") || reply.All?.Count != looks.Count)
                throw new Stop(Outcome.Error, "driver-fault", $"observe all: {reply.Message ?? (reply.Is("ok") ? $"{reply.All?.Count ?? 0} answers for {looks.Count} instances" : reply.Result)}", before, step, probeCheck);
            all = new(reply.All);
        }
        for (var i = 0; i < model.Instances.Count; i++)
        {
            var inst = model.Instances[i];
            if (!Looks(inst))
            {
                // Not this binder's to see: taken as the model has it, and no rule that reads it is judged here.
                observed[i] = model.Machine(inst.Machine).State(ctx.World[i]).ObserveAs;
                foreach (var f in model.Machine(inst.Machine).Fields) observedData[model.SlotOf(inst.Name, f.Name)] = Unknown.Value;
                continue;
            }
            var reply = all?.Dequeue() ?? await asked.SendAsync(new Request { Op = "observe", Machine = inst.Machine, Instance = inst.Name }, ct);
            Collect(ctx, reply);
            var machine = model.Machine(inst.Machine);
            // A driver that shows the fields a view is made of has shown the state: naming it is the model's work, not the driver's.
            if (reply.Is("ok") && reply.State == null && machine.IsView) reply = reply with { State = ViewOf(machine, inst, reply) };
            if (!reply.Is("ok") || reply.State == null)
                throw new Stop(Outcome.Error, "driver-fault", $"observe {inst.Name}: {reply.Message ?? reply.Result}{(machine.IsView && reply.Is("ok") ? ": neither a state nor the fields its states are views of" : "")}", before, step, probeCheck);
            observed[i] = reply.State;
            var state = machine.State(ctx.World[i]);
            if (reply.Probe is { } inside && !ctx.Replaying) CompareInside(ctx, inst, machine, reply, inside, what());
            if (reply.State != state.ObserveAs) mismatches.Add(new Mismatch(inst.Name, state.ObserveAs, reply.State));
            foreach (var f in machine.Fields)
            {
                var slot = model.SlotOf(inst.Name, f.Name);
                observedData[slot] = Unknown.Value;
                // An instance that does not exist yet has no data to see.
                if (state.Unborn) continue;
                var key = $"{inst.Machine}.{f.Name}";
                if (reply.Fields == null || !reply.Fields.TryGetValue(f.Name, out var node) || node == null)
                {
                    if (!ctx.Replaying) coverage.DataNotObserved[key] = coverage.DataNotObserved.GetValueOrDefault(key) + 1;
                    continue;
                }
                var value = Values.FromJson(f.Type, node);
                var exp = data[slot];
                if (value == null)
                {
                    dataMismatches.Add(new Mismatch($"{inst.Name}.{f.Name}", Values.Format(exp), $"{node.ToJsonString()} (not a {f.Type})"));
                    continue;
                }
                observedData[slot] = value;
                if (!ctx.Replaying) coverage.DataCompared[key] = coverage.DataCompared.GetValueOrDefault(key) + 1;
                if (!Values.Agree(f, exp, value))
                    dataMismatches.Add(new Mismatch($"{inst.Name}.{f.Name}", Values.Format(exp), Values.Format(value)));
                else data = data.With(slot, value);
            }
        }
        return new Reading(observed, observedData, data, mismatches, dataMismatches);
    }

    /// <summary>
    /// Compares what the driver read inside the product with what the product showed it, never with the model: the verdict
    /// rests on the public reading alone. A state the public reading cannot tell from others agrees with it. Each difference
    /// is noted once in a scenario.
    /// </summary>
    private void CompareInside(Ctx ctx, InstanceDef inst, MachineDef machine, Reply shown, InsideReading inside, string after)
    {
        void Count(string name, bool compared)
        {
            var counts = compared ? coverage.InsideCompared : coverage.InsideNotCompared;
            var key = $"{machine.Name}.{name}";
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }
        void Note(string what, string publicly, string within)
        {
            if (!ctx.Disagreements.Any(d => d.What == what && d.Shown == publicly && d.Inside == within))
                ctx.Disagreements.Add(new Disagreement(what, publicly, within, after));
        }

        machine = options.Product?.Machines.FirstOrDefault(m => m.Name == machine.Name) ?? machine;
        if (inside.Unreadable is { } raw) Note(inst.Name, shown.State!, $"{raw} (not a probe)");
        if (inside.State is { } state)
        {
            Count("state", true);
            if (state != shown.State && !machine.States.Any(s => s.Name == state && s.ObserveAs == shown.State)) Note(inst.Name, shown.State!, state);
        }
        foreach (var (name, node) in inside.Fields ?? [])
        {
            // A field the model lacks is counted by its name, so a misspelt one shows up instead of never being compared in silence.
            var field = machine.Fields.FirstOrDefault(f => f.Name == name);
            var seen = field != null && shown.Fields?.GetValueOrDefault(name) is { } s ? Values.FromJson(field.Type, s) : null;
            Count(name, node != null && seen != null);
            if (node == null || seen == null) continue;
            var within = Values.FromJson(field!.Type, node);
            if (within == null) Note($"{inst.Name}.{name}", Values.Format(seen), $"{node.ToJsonString()} (not a {field.Type})");
            else if (!Values.Agree(field, seen, within)) Note($"{inst.Name}.{name}", Values.Format(seen), Values.Format(within));
        }
    }

    /// <summary>The state the fields a driver showed make, by the name it is observed as; null when they leave it open.</summary>
    private string? ViewOf(MachineDef machine, InstanceDef inst, Reply reply)
    {
        var shown = new DataValues([.. model.DataSlots.Select(s => s.Instance == inst && reply.Fields?.GetValueOrDefault(s.Field.Name) is { } node ? Values.FromJson(s.Field.Type, node) ?? Unknown.Value : Unknown.Value)]);
        var env = new WorldEnv(model, model.Initial, shown, inst.Name);
        var judged = machine.States.Select(s => (State: s, Holds: s.When!.Eval(env))).ToList();
        if (judged.Any(j => j.Holds is Unknown)) return null;
        return judged.Where(j => j.Holds is true).Select(j => j.State.ObserveAs).Distinct().ToList() switch
        {
            [var one] => one,
            [] => "no state of the model",
            var several => string.Join(" and ", several),
        };
    }

    private bool Observes(string machine) => options.Binder?.CanObserve(machine) ?? true;

    /// <summary>The model world the observation stands for: an observed name several states share resolves to the model's own when it is one of them.</summary>
    private World Resolve(World expected, string[] observed)
    {
        var states = new string[observed.Length];
        for (var i = 0; i < observed.Length; i++)
        {
            var m = model.Machine(model.Instances[i].Machine);
            if (m.HasState(expected[i]) && m.State(expected[i]).ObserveAs == observed[i])
            {
                states[i] = expected[i];
                continue;
            }
            var candidates = m.States.Where(s => s.ObserveAs == observed[i]).Select(s => s.Name).ToList();
            states[i] = candidates.FirstOrDefault() ?? observed[i];
        }
        return new World(states);
    }

    /// <summary>The model's data ops for the step, for a data mismatch's message.</summary>
    private static string DataWhy(IReadOnlyList<Taken> taken, Step? step, bool probeCheck)
    {
        if (step == null) return "";
        if (probeCheck) return " (a refusal changes no data)";
        var ops = taken.SelectMany(x => x.Step.Action.AllDataOps).Select(o => o.ToString()).Distinct().ToList();
        return ops.Count == 0 ? " (the action changes no data)" : $" (the model: {string.Join("; ", ops)})";
    }

    private static Dictionary<string, object> Reported(ActionDef action, Dictionary<string, JsonNode?>? fields)
    {
        var d = new Dictionary<string, object>(StringComparer.Ordinal);
        if (fields == null) return d;
        foreach (var r in action.Reports)
            if (fields.TryGetValue(r.Name, out var node) && Values.FromJson(r.Type, node) is { } v) d[r.Name] = v;
        return d;
    }

    private void RecordParams(Step step, IReadOnlyDictionary<string, string> args)
    {
        foreach (var p in step.Action.Params)
            coverage.Params.Add(Coverage.ParamKey(step.Action, p, Params.TextOf(step.Action, p, args)));
    }

    private async Task ProbeAllAsync(Ctx ctx, CancellationToken ct)
    {
        foreach (var probe in Refusals.In(model, ctx.World).ToList())
        {
            if (!_probes.TryClaim($"{ctx.World}#{probe.Step}")) continue;
            await ProbeAsync(ctx, probe, new Dictionary<string, string>(), null, ct);
        }
    }

    /// <summary>The step changes no instance and no data, so passing over it leaves the model where the product is.</summary>
    private bool IsNoOp(World world, Step step, Move move) =>
        move.From == move.To && step.Action.Reports.Count == 0 && Semantics.Take(model, world, step.Action, step.Instance).Count == 1 &&
        Equals(Semantics.Apply(model, world, step.Action, step.Instance), world) &&
        step.Action.DataOps.Concat(move.DataOps).All(o => o.Kind == "keep");

    private static void Collect(Ctx ctx, Reply reply)
    {
        if (reply.Artifacts != null) ctx.Artifacts.AddRange(reply.Artifacts);
    }

    private async Task<Failure> DescribeAsync(Ctx ctx, Stop stop, string? at, CancellationToken ct)
    {
        var performedPath = ctx.Path.Select(p => p.ToString()).ToList();
        if (stop.Outcome != Outcome.Failed)
            return new Failure(stop.Kind, stop.Message, at, stop.Mismatches, performedPath, [], null, ctx.Artifacts.ToList()) { Action = Failing(stop) };
        if (options is { ConfirmRepro: true, ShrinkLimit: > 0, ReadBack: null })
        {
            var small = await new Shrinker(model, options.ShrinkLimit, ReplayAsync, options.SearchLimit).ShrinkAsync([.. ctx.Sent], Same(ctx, stop), ct);
            return new Failure(stop.Kind, stop.Message, at, stop.Mismatches, performedPath, [.. small.Path.Select(s => s.ToString())], small.Reproduced, ctx.Artifacts.ToList()) { Action = Failing(stop), Shrunk = small.Shrunk };
        }
        var expected = stop.FailingIsProbe ? ctx.Waiting ? " (expect waiting)" : " (expect refused)" : "";
        // A step the product did not perform is not in the path: an attempt the model forbids or has wait, and an allowed step that was refused.
        var unperformed = stop.Failing != null && (stop.FailingIsProbe || ctx.Sent.Count(s => s.Expect == Expected.Done) > ctx.Path.Count) ? stop.Failing : null;
        var taken = ctx.Path.Select((p, i) => p + ArgsText(p, ctx.PathArgs[i])).ToList();
        if (unperformed != null) taken.Add(unperformed + ArgsText(unperformed, NotDefault(ctx.Sent[^1])) + expected);
        const string tookThis = "the run took this path";
        if (stop.Kind is "data-mismatch" or "refusal-changed-data" or "wait-changed-data" || stop.Kind == "invariant" && model.HasData || stop.Kind is ReadBack.NotReached or ReadBack.SavedWrong or ExtraStep.Kind || ctx.Sent.Any(s => s.Action.Browser != null))
        {
            // Data depends on the parameters each step took, which the model's shortest control path does not
            // carry: the path the run took, with its parameters, is the reproduction. What was read back is about the whole path too,
            // and so is what the product does next of itself. No search of the model takes a browser step.
            return new Failure(stop.Kind, stop.Message, at, stop.Mismatches, performedPath, taken, tookThis, ctx.Artifacts.ToList()) { Action = Failing(stop) };
        }
        var wayThere = stop.Failing != null && unperformed == null ? ctx.Path.SkipLast(1).ToList() : ctx.Path;
        var prefix = Planner.ToWorld(model, model.Initial, stop.Before, options.SearchLimit) ?? wayThere;
        var shortestText = prefix.Select(p => p.ToString()).ToList();
        if (stop.Failing != null) shortestText.Add(stop.Failing + expected);
        string? reproduced = null;
        if (options.ConfirmRepro && !ctx.Replaying)
        {
            if (prefix.SequenceEqual(wayThere))
                (shortestText, reproduced) = (taken, tookThis);
            else if (await ReplayShortestAsync(prefix, stop, ctx.Waiting, ct) is { } why)
                (shortestText, reproduced) = (taken, $"{tookThis}; {why}");
            else
                reproduced = "reproduced by replaying this path";
        }
        return new Failure(stop.Kind, stop.Message, at, stop.Mismatches, performedPath, shortestText, reproduced, ctx.Artifacts.ToList()) { Action = Failing(stop) };
    }

    /// <summary>What another failure has to share with this one to be the same.</summary>
    private static SameFailure Same(Ctx ctx, Stop stop) => new(stop.Kind, stop.Failing?.Action.Machine, stop.Failing?.Action.Name, stop.Failing == null ? null : ctx.Sent[^1].Forbidden, stop.Detail,
        string.Join(", ", stop.Mismatches.Select(m => m.Instance).Order(StringComparer.Ordinal)));

    /// <summary>Sends a path from a reset, comparing after every step as a scenario does, and says how it ended. It counts for no coverage.</summary>
    private async Task<Replayed> ReplayAsync(IReadOnlyList<PathStep> path, CancellationToken ct)
    {
        var ctx = new Ctx { Replaying = true };
        try
        {
            await ResetAsync(ctx, ct);
            foreach (var s in path) await AttemptAsync(ctx, new Attempt(s.Bound(model), s.Args, s.Expect, s.Code), ct);
            return new Replayed(Outcome.Passed, null, path.Count, null);
        }
        catch (Stop stop)
        {
            return new Replayed(stop.Outcome, stop.Outcome == Outcome.Failed ? Same(ctx, stop) : null, ctx.Sent.Count, stop.Message);
        }
    }

    private FailingStep? Failing(Stop stop) => stop.Failing is not { } f
        ? null
        : new FailingStep(f.Action.Machine, f.Action.Name, f.Instance, f.Actor, f.Actor == null ? null : model.Actor(f.Actor)?.Role,
            stop.Before[model.IndexOf(f.Instance)], stop.FailingIsProbe);

    /// <summary>The arguments of a step that its own text does not have: one bound to the values that decide names those itself.</summary>
    private static string ArgsText(Step step, IReadOnlyDictionary<string, string> args)
    {
        var left = args.Where(kv => step.Action.Bound?[kv.Key] == null).Select(kv => $"{kv.Key}={kv.Value}").ToList();
        return left.Count == 0 ? "" : $"{(step.Action.Params.Any(p => step.Action.Bound?[p.Name] != null) ? ", " : " with ")}{string.Join(", ", left)}";
    }

    /// <summary>The values a step was sent that are not their parameter's default.</summary>
    private static Dictionary<string, string> NotDefault(PathStep sent) =>
        sent.Action.Params.Where(p => sent.Args[p.Name] != p.Default).ToDictionary(p => p.Name, p => sent.Args[p.Name]);

    /// <summary>Replays the model's shortest path from a reset: null when the same kind of failure happens at its last step, else what happened instead.</summary>
    private async Task<string?> ReplayShortestAsync(IReadOnlyList<Step> prefix, Stop original, bool waits, CancellationToken ct)
    {
        // The path has no parameters. An attempt that is forbidden for a value it was sent is an allowed step without it: a product that performs that is right.
        if (original.Failing is { } failing && original.FailingIsProbe && Refusals.ReasonFor(model, original.Before, failing, new Dictionary<string, string>()) == null)
            return $"not reproduced: the model allows {failing} without the values the run sent";
        var ctx = new Ctx { Replaying = true };
        try
        {
            await ResetAsync(ctx, ct);
            foreach (var step in prefix) await PerformAsync(ctx, step, new Dictionary<string, string>(), ct);
            if (original.Failing == null) return "not reproduced: the model's shortest path passed";
            if (waits) await WaitAsync(ctx, original.Failing, new Dictionary<string, string>(), ct);
            else if (original.FailingIsProbe)
                await ProbeAsync(ctx, new Probe(original.Failing, "replay", ctx.World[model.IndexOf(original.Failing.Instance)], model.Actor(original.Failing.Actor!)!.Role), new Dictionary<string, string>(), null, ct);
            else await PerformAsync(ctx, original.Failing, new Dictionary<string, string>(), ct);
            return "not reproduced: the model's shortest path passed";
        }
        catch (Stop again)
        {
            if (again.Outcome != Outcome.Failed) return $"not reproduced: the replay of the model's shortest path could not finish: {again.Message}";
            var atEnd = again.Failing == original.Failing || again.Failing != null && original.Failing != null && again.Failing.ToString() == original.Failing.ToString();
            return atEnd && again.Kind == original.Kind
                ? null
                : $"not reproduced: the model's shortest path failed differently: {again.Kind} at {again.Failing?.ToString() ?? "reset"}";
        }
    }
}
