using Statewalk.Driver;
using Statewalk.Engine;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;
using Statewalk.Tlc;

namespace Statewalk.Spaces;

/// <summary>What was driven of a space.</summary>
/// <param name="From"><c>walk</c>, <c>scout</c>, or null for what the kind of evidence itself asks for.</param>
public sealed record Driven(Scenario Scenario, ScenarioResult Result, string? From, IReadOnlySet<string> Judged);

/// <summary>A rule that broke on the product itself: on the way a variant of the model breaks it, the product went along.</summary>
public sealed record BrokenOnProduct(string Rule, string Variant, IReadOnlyList<string> Path, string Message);

/// <param name="NotRun">Scenarios that were chosen and that the budget, or the first failure, ended before.</param>
/// <param name="Requests">What was sent until the end or the first failure; making a failing path smaller is not counted.</param>
public sealed record DrivenRun(string? DriverName, IReadOnlyList<Driven> Scenarios, int Requests, TimeSpan Took, IReadOnlyList<string> NotRun, string? EndedBy, Reach Reach)
{
    public Driven? Failure => Scenarios.FirstOrDefault(s => s.Result.Outcome == Outcome.Failed);

    public Driven? Error => Scenarios.FirstOrDefault(s => s.Result.Outcome == Outcome.Error);

    /// <summary>Of a space that is the home of a spanning rule, and in which the product differs: whether the rule itself breaks there.</summary>
    public IReadOnlyList<BrokenOnProduct> Broken { get; init; } = [];

    /// <summary>What the driver has no way to do.</summary>
    public IReadOnlyList<string> NotChecked => [.. Scenarios.Where(s => s.Result.Outcome == Outcome.NotChecked).Select(s => $"{s.Scenario.Name}: {s.Result.Failure?.Message}").Concat(Scenarios.SelectMany(s => s.Result.NotChecked ?? [])).Distinct()];

    public int Walks => Scenarios.Count(s => s.From == "walk");
}

/// <summary>What is known about one space, held to what it claims.</summary>
public sealed record SpaceResult(SpaceDef Def, Model.Model Model, ModelCheck Check, SpaceSize Size)
{
    /// <summary>Why the space does not have the evidence it claims; empty when it has.</summary>
    public List<string> Problems { get; } = [];

    /// <summary>What a run left out, in words.</summary>
    public List<string> LeftOut { get; } = [];

    /// <summary>A tool or a driver that could not do its part: nothing is known then.</summary>
    public string? Fault { get; set; }

    public DrivenRun? Run { get; set; }

    public ProofResult? Proof { get; set; }

    public IReadOnlyList<ScoutedPath>? Scouted { get; set; }

    /// <summary>Actions the scout knows nothing of.</summary>
    public IReadOnlyList<string> NotScouted { get; set; } = [];

    public IReadOnlyList<WalkedViolation> Walked { get; set; } = [];

    /// <summary>The scenarios of the run that failed, and the scouted ones, as files <c>run</c> takes.</summary>
    public List<string> Files { get; } = [];

    public bool Ok => Problems.Count == 0 && Fault == null;
}

/// <param name="Problems">Why the rule fails; empty when it holds in the model.</param>
/// <param name="JudgedIn">The passed scenarios that acted in every flow and in which the rule was judged on what the product showed.</param>
public sealed record RuleResult(RuleDef Rule, SpanningCheck Check, IReadOnlyList<string> Problems, int JudgedIn)
{
    public bool Ok => Problems.Count == 0;
}

public sealed record SpacesResult(IReadOnlyList<SpaceResult> Spaces, IReadOnlyList<RuleResult> Rules, bool RulesLeftOut)
{
    public bool Ok => Spaces.All(s => s.Ok) && Rules.All(r => r.Ok);
}

/// <summary>What a run of one space is asked for on the command line, in place of what its file says.</summary>
/// <param name="Walk">Only this walk of the seed.</param>
public sealed record SpaceOverrides(ulong? Seed = null, int? Requests = null, double? Minutes = null, int? Walk = null, string? Driver = null);

/// <summary>Gives each space of a file the evidence it claims, or says why it has not got it. It never takes one kind for another.</summary>
/// <param name="start">Starts a driver by its command.</param>
/// <param name="working">Told what is going on.</param>
/// <param name="before">Told, before a space is driven or proved, how large it is and which kind would fit.</param>
public sealed class SpaceJudge(SpaceFile file, string outDir, Func<string, IDriver> start, Action<string>? working = null, string apalache = ApalacheRunner.DefaultImage, Action<string>? before = null)
{
    /// <summary>How far a space is explored whose evidence does not rest on it: to say how large it is, and to compare a home with it.</summary>
    private const int Glance = 10_000, ProvedGlance = 200;

    /// <summary>How far a failing path's shortest way is searched for: the failure is there already, and a large space would take minutes.</summary>
    private const int SearchLimit = 5_000;

    private readonly Dictionary<string, SpaceResult> _explored = new(StringComparer.Ordinal);

    /// <summary>One model can be in two spaces, as a fuzzed and a scouted one.</summary>
    private readonly Dictionary<(string Model, int Limit), (ModelCheck Check, SpaceSize Size)> _checks = [];

    private readonly Dictionary<string, IReadOnlyList<VariantCheck>> _variants = new(StringComparer.Ordinal);

    /// <param name="only">One space; its rules are then not judged. Null for all.</param>
    /// <param name="estimate">Only how large each space is: nothing is driven and nothing proved.</param>
    public async Task<SpacesResult> JudgeAsync(string? only = null, bool estimate = false, SpaceOverrides? overrides = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(outDir);
        var results = new List<SpaceResult>();
        foreach (var def in file.Spaces.Where(s => only == null || s.Name == only))
        {
            var result = Explored(overrides == null ? def : def with
            {
                Seed = overrides.Seed ?? def.Seed,
                Requests = overrides.Requests ?? def.Requests,
                Minutes = overrides.Minutes ?? def.Minutes,
                Driver = overrides.Driver ?? def.Driver,
            });
            results.Add(result);
            if (estimate) continue;
            before?.Invoke($"{def.Name}: {string.Join("; ", SpaceReport.Sized(result))}");
            await JudgeAsync(result, overrides?.Walk, ct);
        }
        if (only != null || estimate) return new SpacesResult(results, [], file.Rules.Count > 0);
        return new SpacesResult(results, [.. file.Rules.Select(Judge)], false);
    }

    private SpaceResult Explored(SpaceDef def)
    {
        if (_explored.TryGetValue(def.Name, out var explored)) return explored;
        var model = ModelLoader.Load(def.ModelPath);
        if ((def.Evidence == EvidenceKind.Concept) != (model.Kind == ModelKind.Concept))
            throw new ModelException([$"{file.Path}:{def.Line}: space '{def.Name}' claims {def.Word} and its model is of kind {model.KindName}: a concept model is concept evidence, and only a concept model is"]);
        var limit = def.Evidence switch
        {
            EvidenceKind.Fuzzed => Glance,
            EvidenceKind.Partial when def.Scout != null => Glance,
            EvidenceKind.Proved => ProvedGlance,
            _ => StateSpace.DefaultLimit,
        };
        if (!_checks.TryGetValue((def.ModelPath, limit), out var known))
        {
            working?.Invoke($"{def.Name}: exploring");
            var check = ModelCheck.Of(model, (states, _) => working?.Invoke($"{def.Name}: {states} states explored"), limit);
            _checks[(def.ModelPath, limit)] = known = (check, SpaceSize.Of(check));
        }
        return _explored[def.Name] = new SpaceResult(def, model, known.Check, known.Size);
    }

    private IReadOnlyList<VariantCheck> VariantsOf(SpaceResult s)
    {
        if (!_variants.TryGetValue(s.Def.Name, out var known))
            _variants[s.Def.Name] = known = [.. s.Model.Variants.Select(v => new VariantCheck(v, ModelCheck.Of(ModelLoader.Load(s.Def.ModelPath, v.Name))))];
        return known;
    }

    private async Task JudgeAsync(SpaceResult s, int? walk, CancellationToken ct)
    {
        var def = s.Def;
        foreach (var v in s.Check.Violations) s.Problems.Add($"{v.Kind} {v.Rule} breaks in the model: {v.State}{(v.Path.Count == 0 ? "" : $", by {string.Join(" → ", v.Path)}")}");
        if (s.Problems.Count > 0) return;
        if (s.Check.Space.Truncated)
            foreach (var e in s.Model.Eventually) s.LeftOut.Add($"eventually '{e.Name}' was not judged: that takes every state, and {s.Size.States} were explored");
        switch (def.Evidence)
        {
            case EvidenceKind.Concept:
                if (s.Size.CutOff) s.LeftOut.Add($"cut off: it holds in the first {s.Size.States} states");
                return;
            case EvidenceKind.Proved:
                await ProveAsync(s, ct);
                if (s.Size.CutOff) s.LeftOut.Add($"the proof is of the invariants: a state with no way on was looked for in the first {s.Size.States} states only");
                if (s.Ok && def.Driver != null) await DriveAsync(s, walk, ct);
                return;
            case EvidenceKind.Complete when s.Size.CutOff:
                s.Problems.Add($"claims complete and was cut off at {s.Size.States} states: what lies past them is not known. Another kind of evidence or a smaller space fits; {s.Size.Suggested.ToString().ToLowerInvariant()} is suggested");
                return;
        }
        if (def.Driver == null)
        {
            s.Problems.Add($"undriven: it claims {def.Word} and names no driver=, so no application code ran for it");
            return;
        }
        await DriveAsync(s, walk, ct);
    }

    private async Task ProveAsync(SpaceResult s, CancellationToken ct)
    {
        if (ProofScope.Obstacles(s.Model) is { Count: > 0 } obstacles)
        {
            s.Problems.Add($"cannot be proved: {string.Join("; ", obstacles)}");
            return;
        }
        working?.Invoke($"{s.Def.Name}: proving");
        try
        {
            s.Proof = await ApalacheRunner.RunAsync(s.Model, Path.Combine(outDir, s.Def.Name + ".proof"), apalache, ct);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            s.Fault = $"the proof could not run: {e.Message}";
            return;
        }
        if (s.Proof.Fault != null) s.Fault = $"the proof could not run: {s.Proof.Fault} (see {s.Proof.Output})";
        else if (s.Proof.Against is { } against)
            s.Problems.Add(against.AtStart ? $"not proved: the rules do not hold at the start ({Values(against.Before)})"
                : $"not proved: from {Values(against.Before)}, where every rule holds, a step leads to {Changes(against)}, where one does not. If the first state cannot be reached, add an invariant that says so");
    }

    private static string Values(IReadOnlyDictionary<string, string> state) => string.Join(", ", state.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => $"{v.Key}={v.Value}"));

    private static string Changes(NotInductive n) => string.Join(", ", n.After.Where(v => n.Before.GetValueOrDefault(v.Key) != v.Value).OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => $"{v.Key}={v.Value}"));

    private async Task DriveAsync(SpaceResult s, int? walk, CancellationToken ct)
    {
        var def = s.Def;
        var name = def.Name + ".spaces";
        var walks = new Walks(s.Model, def.Seed, def.Steps);
        IEnumerable<(Scenario, string?)> Walking()
        {
            for (var k = 1; ; k++) yield return (walks.Walk(k, name), "walk");
        }
        var requests = def.Requests ?? (def.Minutes != null || def.Evidence is EvidenceKind.Complete || def is { Evidence: EvidenceKind.Partial, Scout: null } ? null : SpaceDef.DefaultWalkRequests);
        IReadOnlyList<Scenario> chosen = [];
        var parts = new List<(IEnumerable<(Scenario, string?)> Scenarios, double Share)>();
        if (walk is { } one) parts.Add(([(walks.Walk(one, name), "walk")], 1));
        else if (def.Evidence is EvidenceKind.Complete)
        {
            chosen = [.. Tour.Complete(s.Check.Space, name), .. Tour.Waits(s.Check.Space, name), .. Values(s.Model, name)];
            parts.Add((chosen.Select(c => (c, (string?)null)), 1));
        }
        else if (def is { Evidence: EvidenceKind.Partial, Scout: { } map })
        {
            var scout = Explored(file.Space(map.Space)!);
            if (scout.Check.Violations.Count > 0) throw new ModelException([$"{file.Path}:{def.Line}: the scout '{map.Space}' breaks its own rule {scout.Check.Violations[0].Rule}: put it right first"]);
            CheckMap(def, map, scout.Model, s.Model);
            s.Scouted = Scout.Paths(scout.Check, VariantsOf(scout), map, s.Model, name);
            s.NotScouted = Scout.NotScouted(scout.Model, map, s.Model);
            chosen = [.. s.Scouted.Select(p => p.Scenario).OfType<Scenario>()];
            WriteFile(s, "scout", string.Join('\n', s.Scouted.Where(p => p.Scenario != null).Select(p => $"# {p.Why.ReplaceLineEndings(" ")}\n{Text(p.Scenario!)}")));
            parts.Add((chosen.Select(c => (c, (string?)"scout")), 1 - def.Fuzz / 100.0));
            // The rest of the budget, and what the scouted paths leave of theirs.
            parts.Add((Walking(), 1));
        }
        else if (def.Evidence is EvidenceKind.Partial)
        {
            chosen = [.. Tour.Covering(s.Check.Space, name), .. Values(s.Model, name)];
            parts.Add((chosen.Select(c => (c, (string?)null)), 1));
        }
        else parts.Add((Walking(), 1));

        var budget = new RunBudget(requests, def.Minutes);
        var driver = start(def.Driver!);
        await using (driver)
        {
            try
            {
                s.Run = await RunAsync(s, driver, budget, parts, chosen, ct);
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException)
            {
                s.Fault = $"the driver could not run: {e.Message}";
                return;
            }
        }
        s.Walked = walks.Violations;
        Say(s, chosen);
        s.Fault ??= (driver as IDriverLifetime)?.EndFault;
    }

    private async Task<DrivenRun> RunAsync(SpaceResult s, IDriver driver, RunBudget budget, IReadOnlyList<(IEnumerable<(Scenario, string?)> Scenarios, double Share)> parts, IReadOnlyList<Scenario> chosen, CancellationToken ct)
    {
        var (def, reach) = (s.Def, new Reach(s.Model));
        var driven = new List<Driven>();
        var hello = await driver.SendAsync(new Request { Op = "hello", Protocol = Protocol.Version, Model = s.Model.Name }, ct);
        if (!hello.Is("ok"))
        {
            s.Fault = $"the driver refused hello: {hello.Message ?? hello.Result}";
            return new DrivenRun(hello.Driver, [], 0, TimeSpan.Zero, [], "a fault", reach);
        }
        var options = new RunOptions { ShrinkLimit = RunOptions.DefaultShrinkLimit, SearchLimit = SearchLimit, Clock = hello.Capabilities?.Contains("clock") == true };
        string? ended = null;
        var sent = 0;
        foreach (var (scenarios, share) in parts)
        {
            if (ended is "a failure" or "a fault") break;
            ended = null;
            foreach (var (scenario, from) in scenarios)
            {
                ct.ThrowIfCancellationRequested();
                ended = budget.Spent(share);
                if (ended != null) break;
                var before = budget.Sent;
                var coverage = new Coverage();
                var result = await new ScenarioRunner(s.Model, budget.On(driver), options, coverage).RunAsync(scenario, ct);
                driven.Add(new Driven(scenario, result, from, coverage.Judged.Keys.ToHashSet(StringComparer.Ordinal)));
                working?.Invoke($"{def.Name}: {driven.Count} scenarios, {budget.Sent} requests");
                if (result.Outcome is Outcome.Failed or Outcome.Error)
                {
                    sent = before;
                    ended = result.Outcome == Outcome.Failed ? "a failure" : "a fault";
                    break;
                }
                sent = budget.Sent;
                if (result.Outcome == Outcome.Passed) reach.Add(scenario);
            }
        }
        var broken = ended == "a failure" ? await BreakAsync(s, driver, options with { ShrinkLimit = 0, ConfirmRepro = false }, ct) : [];
        await driver.SendAsync(new Request { Op = "bye" }, ct);
        var ran = driven.Select(d => d.Scenario).ToHashSet(ReferenceEqualityComparer.Instance);
        return new DrivenRun(hello.Driver, driven, sent, budget.Took, [.. chosen.Where(c => !ran.Contains(c)).Select(c => c.Name)], ended, reach) { Broken = broken };
    }

    /// <summary>
    /// A product that differs in the home of a rule may break the rule, or only be about to. Each variant shows a way on which the rule breaks: the product is
    /// taken along it, with the variant's model to say what to expect, until the rule breaks on what is observed or the product refuses.
    /// </summary>
    private async Task<IReadOnlyList<BrokenOnProduct>> BreakAsync(SpaceResult s, IDriver driver, RunOptions options, CancellationToken ct)
    {
        var broken = new List<BrokenOnProduct>();
        foreach (var rule in file.Rules.Where(r => r.Home == s.Def.Name))
        foreach (var v in VariantsOf(s))
        {
            if (v.Check.Space.Violations.FirstOrDefault(b => b.Kind == "invariant" && b.Rule == rule.Name) is not { } way) continue;
            var variant = v.Check.Model;
            var scenario = ScenarioText.Of(v.Variant.Name, way.Path.Select(x => new Attempt(x, Tour.Args(x), Expected.Done)), variant, s.Def.Name);
            var result = await new ScenarioRunner(variant, driver, options, new Coverage()).RunAsync(scenario, ct);
            if (result.Failure is { Kind: "invariant" } f && f.Message.StartsWith($"invariant '{rule.Name}'", StringComparison.Ordinal))
                broken.Add(new BrokenOnProduct(rule.Name, v.Variant.Name, [.. way.Path.Select(x => x.ToString())], f.Message));
        }
        return broken;
    }

    /// <summary>What a run comes to: the failure, or what it left out, held to what the space claims.</summary>
    private void Say(SpaceResult s, IReadOnlyList<Scenario> chosen)
    {
        var (def, run, space) = (s.Def, s.Run!, s.Check.Space);
        if (s.Fault != null) return;
        if (run.Error is { } error)
        {
            s.Fault = $"{error.Scenario.Name}: {error.Result.Failure?.Message}";
            return;
        }
        foreach (var v in s.Walked) s.Problems.Add($"{v.Rule} breaks in the model on walk {v.Walk}, past what was explored: {string.Join(" → ", v.Path)}");
        if (run.Failure is { } bad)
        {
            WriteFile(s, bad.Scenario.Name.Replace(' ', '-'), Text(bad.Scenario));
            var again = bad.From == "walk" ? $" Again: --space {def.Name} --seed {def.Seed} --walk {bad.Scenario.Name.Split(' ')[^1]}." : "";
            var lacks = bad.From == "walk" && bad.Result.Failure!.Action is { } at && s.NotScouted.Contains($"{at.Machine}.{at.Action}") ? $" The scout '{def.Scout!.Space}' does not know {at.Machine}.{at.Action}: its model should." : "";
            s.Problems.Add($"the product differs, found by {bad.Scenario.Name}: {bad.Result.Failure!.Message}. Shortest: {string.Join(" → ", bad.Result.Failure.ShortestPath)}.{again}{lacks}");
        }
        else if (run.Scenarios.All(d => d.Result.Outcome != Outcome.Passed)) s.Problems.Add($"nothing was driven to its end: no scenario of {run.Scenarios.Count} passed");
        if (run.NotChecked.Count > 0) s.LeftOut.Add($"the driver has no way to do: {string.Join("; ", run.NotChecked)}");
        if (run.NotRun.Count > 0) s.LeftOut.Add($"{run.NotRun.Count} of {chosen.Count} chosen scenarios were not run: {run.EndedBy} ended the run");
        foreach (var p in (s.Scouted ?? []).Where(p => p.Unmapped != null).GroupBy(p => p.Unmapped)) s.LeftOut.Add($"scouted and not run, {p.Count()} path{(p.Count() == 1 ? "" : "s")}: {p.Key}");

        if (def.Evidence == EvidenceKind.Complete)
        {
            var moves = space.Edges.Count(e => !run.Reach.HasMove(e.From, e.Step));
            var refusals = space.States.Sum(w => Tour.Forbidden(s.Model, w).Count(p => !run.Reach.HasRefusal(w, p.Step)));
            if (moves + refusals > 0) s.LeftOut.Add($"{moves} of {s.Size.Moves} moves and {refusals} refusals were not driven");
            if (s.LeftOut.Count > 0 && run.Failure == null) s.Problems.Add("claims complete and left something out");
            return;
        }
        var all = space.LocalTransitions().Select(t => (t with { With = "" }).ToString()).Distinct().ToList();
        var not = all.Where(t => !run.Reach.Transitions.Contains(t)).ToList();
        if (not.Count > 0) s.LeftOut.Add($"moves never made: {Some(not)}");
        // Of a large space, the first states: which kinds of refusal there are shows early.
        var kinds = space.States.Take(2_000).SelectMany(w => Tour.Forbidden(s.Model, w).Select(p => Reach.KindOf(s.Model, w, p.Step, p.Reason))).Distinct().Where(k => !run.Reach.RefusalKinds.Contains(k)).ToList();
        if (kinds.Count > 0) s.LeftOut.Add($"refusals never tried: {Some(kinds)}");
        s.LeftOut.Add(s.Size.CutOff ? $"of the states {run.Reach.States} were reached; there are more than {s.Size.States}" : $"of {s.Size.States} states {run.Reach.States} were reached");
    }

    private RuleResult Judge(RuleDef rule)
    {
        var def = rule.Home == null ? null : file.Space(rule.Home);
        var home = def == null ? null : Explored(def);
        var spans = rule.Spans.Select(n => (Space: n, Explored(file.Space(n)!).Check.Space)).ToList();
        var check = SpanningRules.Check(rule, home?.Check, home == null ? [] : VariantsOf(home), spans);
        var problems = check.Problems.ToList();
        if (home == null) return new RuleResult(rule, check, problems, 0);
        if (def!.Evidence is EvidenceKind.Partial or EvidenceKind.Fuzzed) problems.Add($"its home '{def.Name}' is {def.Word}: a home sees every state (complete, proved, or a concept explored to its end)");
        else if (def.Evidence != EvidenceKind.Proved && home.Size.CutOff) problems.Add($"its home '{def.Name}' was cut off at {home.Size.States} states");
        if (!home.Ok) problems.Add($"its home '{def.Name}' does not hold");
        foreach (var b in home.Run?.Broken.Where(b => b.Rule == rule.Name) ?? []) problems.Add($"it breaks on the product, as in variant {b.Variant}: {string.Join(" → ", b.Path)}: {b.Message}");
        // A scenario of the home that acted in every flow, and in which what the product showed was held to the rule.
        var flows = SpanningRules.Flows(home.Model, [.. spans.Select(s => s.Item2.Model)]);
        var judged = home.Run?.Scenarios.Count(d => d.Result.Outcome == Outcome.Passed && d.Judged.Contains(rule.Name)
            && ScenarioText.Walk(home.Model, d.Scenario).Where(a => a.Attempt.Expect == Expected.Done).Select(a => $"{a.Attempt.Step.Action.Machine}.{a.Attempt.Step.Action.Name}").ToHashSet() is var did
            && flows.All(f => f.Overlaps(did))) ?? 0;
        return new RuleResult(rule, check, problems, judged);
    }

    /// <summary>A name the scout's map has and neither model: a step that was renamed must not fall out of the map unseen.</summary>
    private void CheckMap(SpaceDef def, ScoutDef map, Model.Model scout, Model.Model driven)
    {
        static HashSet<string> Names(Model.Model m) => [.. m.Actions.Select(a => $"{a.Machine}.{a.Name}")];
        List<string> problems =
        [
            .. map.Steps.Keys.Except(Names(scout)).Select(a => $"the scout '{map.Space}' has no step {a}"),
            .. map.Steps.Values.SelectMany(d => d).Select(d => d.Action).Except(Names(driven)).Select(a => $"{driven.Name} has no step {a}"),
            .. map.Instances.Keys.Where(i => scout.IndexOf(i) < 0).Select(i => $"the scout '{map.Space}' has no instance {i}"),
            .. map.Instances.Values.Where(i => driven.IndexOf(i) < 0).Select(i => $"{driven.Name} has no instance {i}"),
        ];
        if (problems.Count > 0) throw new ModelException([.. problems.Select(p => $"{file.Path}:{def.Line}: space '{def.Name}': {p}")]);
    }

    /// <summary>The values of parameters, and the attempts that wait: what no walk over the states shows.</summary>
    private static IEnumerable<Scenario> Values(Model.Model model, string name) =>
        !model.Actions.Any(a => a.Params.Count > 0 || a.RequiresWaits) ? []
            : Gen.Generator.Generate(model).Where(g => g.FileName is "params.feature" or "waits.feature").SelectMany(g => ScenarioParser.Parse(g.Text, name).Scenarios);

    private static string Text(Scenario s) => $"Scenario: {s.Name}\n{string.Concat(s.Steps.Select(x => $"  {x.Text}\n"))}";

    private void WriteFile(SpaceResult s, string what, string text)
    {
        var path = Path.Combine(outDir, $"{s.Def.Name}.{what}.feature");
        File.WriteAllText(path, text);
        s.Files.Add(path);
    }

    internal static string Some(IReadOnlyList<string> all) => string.Join("; ", all.Take(5)) + (all.Count > 5 ? $"; and {all.Count - 5} more" : "");
}
