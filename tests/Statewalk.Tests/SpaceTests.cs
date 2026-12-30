using System.Text.Json.Nodes;
using Statewalk.Driver;
using Statewalk.Engine;
using Statewalk.Model;
using Statewalk.Spaces;

namespace Statewalk.Tests;

/// <summary>A copy of samples/spaces in a folder of its own, where a test changes the files, with the sample's own driver and the faults it can put back.</summary>
public abstract class ShopSpaces : IDisposable
{
    protected string Folder { get; } = Directory.CreateTempSubdirectory("statewalk-spaces-").FullName;

    protected string SpacesFile => Path.Combine(Folder, "spaces.kdl");

    protected static string Driver(string? fault = null) => $"python3 {Models.Sample("samples/spaces/shop_driver.py").Replace('\\', '/')}{(fault == null ? "" : $" {fault}")}";

    /// <summary>The driver is a Python script; the platforms that need none of it have their own runs.</summary>
    protected static bool NoPython => !OperatingSystem.IsLinux() || !TlcOwnershipTests.OnPath("python3");

    protected ShopSpaces()
    {
        foreach (var f in Directory.GetFiles(Models.Sample("samples/spaces"), "*.kdl")) File.WriteAllText(Path.Combine(Folder, Path.GetFileName(f)), File.ReadAllText(f).ReplaceLineEndings("\n"));
        Change("spaces.kdl", "python3 samples/spaces/shop_driver.py", Driver());
    }

    public void Dispose() => Directory.Delete(Folder, recursive: true);

    /// <summary>Changes a file; what is to be changed has to be there.</summary>
    protected void Change(string file, string from, string to)
    {
        var path = Path.Combine(Folder, file);
        var text = File.ReadAllText(path);
        Assert.Contains(from, text);
        File.WriteAllText(path, text.Replace(from, to));
    }

    protected SpaceFile Spaces(params string[] only)
    {
        var file = SpaceFile.Load(SpacesFile);
        return only.Length == 0 ? file : file with { Spaces = [.. file.Spaces.Where(s => only.Contains(s.Name))], Rules = [] };
    }

    protected async Task<SpacesResult> Judge(SpaceFile file, string? fault = null, string? only = null, SpaceOverrides? overrides = null) =>
        await new SpaceJudge(file, Path.Combine(Folder, "out"), command => ProcessDriver.Start(fault == null ? command : $"{command} {fault}", TimeSpan.FromSeconds(30), TextWriter.Null)).JudgeAsync(only, overrides: overrides);

    protected async Task<SpaceResult> JudgeOne(string space, string? fault = null, SpaceOverrides? overrides = null) => (await Judge(Spaces(), fault, space, overrides)).Spaces.Single();
}

public class SpaceTests : ShopSpaces
{
    /// <summary>Without the spaces the rule does not need.</summary>
    private SpaceFile OfTheRule()
    {
        var file = Spaces();
        return file with { Spaces = [.. file.Spaces.Where(s => s.Name is "shelf" or "returns" or "orders").Select(s => s.Name == "orders" ? s with { Requests = 300 } : s)] };
    }

    [Fact]
    public async Task A_fault_in_the_large_space_is_found_by_fuzzing_and_again_from_its_seed()
    {
        if (NoPython) return;
        var found = await JudgeOne("orders", "paid-cancel-keeps");
        Assert.False(found.Ok);
        var failure = found.Run!.Failure!;
        Assert.Equal("walk", failure.From);
        var walk = int.Parse(failure.Scenario.Name.Split(' ')[1]);
        Assert.Contains($"--space orders --seed 1 --walk {walk}", string.Join('\n', found.Problems));

        var again = await JudgeOne("orders", "paid-cancel-keeps", new SpaceOverrides(Seed: 1, Walk: walk));
        var same = Assert.Single(again.Run!.Scenarios);
        Assert.Equal(failure.Result.Failure!.Message, same.Result.Failure!.Message);
        Assert.Equal(failure.Result.Failure.ShortestPath, same.Result.Failure.ShortestPath);
        Assert.True((await JudgeOne("orders", overrides: new SpaceOverrides(Seed: 1, Walk: walk))).Ok);
    }

    [Fact]
    public async Task Fuzzing_that_finds_nothing_says_what_it_did_not_reach_and_is_not_complete()
    {
        if (NoPython) return;
        var s = await JudgeOne("orders", overrides: new SpaceOverrides(Requests: 600));
        Assert.True(s.Ok, string.Join('\n', s.Problems));
        Assert.Contains(s.LeftOut, l => l.StartsWith("of the states", StringComparison.Ordinal) && l.Contains("there are more than"));
        Assert.Contains(s.LeftOut, l => l.StartsWith("refusals never tried", StringComparison.Ordinal));
        var text = new StringWriter();
        SpaceReport.Write(text, new SpacesResult([s], [], false), estimate: false);
        Assert.Contains("found nothing, which is not complete", text.ToString());
    }

    [Fact]
    public void A_walk_depends_on_its_seed_and_number_alone()
    {
        var model = ModelLoader.Load(Path.Combine(Folder, "orders.kdl"));
        string Text(ulong seed, int number, int before)
        {
            var walks = new Walks(model, seed, 30);
            for (var k = 1; k <= before; k++) walks.Walk(k, "x");
            return string.Join('\n', walks.Walk(number, "x").Steps.Select(s => s.Text));
        }
        Assert.Equal(Text(3, 5, 0), Text(3, 5, 4));
        Assert.NotEqual(Text(3, 5, 0), Text(4, 5, 0));
        Assert.NotEqual(Text(3, 5, 0), Text(3, 6, 0));
        // Pinned: a seed written down today has to find the same walk with a later version.
        Assert.StartsWith(FirstWalk, Text(1, 1, 0));
        var dice = new Dice(0);
        Assert.Equal((0xE220A8397B1DCDAFUL, 0x6E789E6AA1B965F4UL), (dice.Next(), dice.Next()));
    }

    private const string FirstWalk = "Do place on o6 as ann with units=3\nDo pla";

    [Fact]
    public async Task A_space_that_claims_complete_and_is_cut_off_fails()
    {
        File.WriteAllText(Path.Combine(Folder, "ticks.kdl"), """
            model "ticks"
            actor "a" role="r"
            machine "Clock" {
                state "On" initial=#true
                instance "c"
                field "n" type="int" initial=0 bound=1000000
                action "tick" {
                    roles "r"
                    move from="On" to="On"
                    add "n" "1"
                }
            }
            invariant "up" "c.n >= 0"
            """);
        var started = false;
        async Task<SpaceResult> With(string evidence) => (await new SpaceJudge(SpaceFile.Parse($"space \"ticks\" model=\"ticks.kdl\" evidence=\"{evidence}\" driver=\"x\" covers=\"a clock\"", SpacesFile), Folder, _ =>
        {
            started = true;
            return new ModelFake(ModelLoader.Load(Path.Combine(Folder, "ticks.kdl")));
        }).JudgeAsync(overrides: new SpaceOverrides(Requests: 100))).Spaces.Single();

        var complete = await With("complete");
        // The clock's number decides nothing, so it is the exploration of its data that is cut off.
        Assert.False(StateSpace.Explore(complete.Model).Truncated);
        Assert.True(complete.Size.CutOff);
        Assert.False(complete.Ok);
        Assert.Contains("claims complete and was cut off", complete.Problems.Single());
        Assert.Contains("fuzzed is suggested", complete.Problems.Single());
        Assert.Equal(EvidenceKind.Complete, complete.Def.Evidence);
        Assert.False(started, "nothing is driven for a claim that cannot hold");

        var fuzzed = await With("fuzzed");
        Assert.True(fuzzed.Ok, string.Join('\n', fuzzed.Problems));
        Assert.True(started);
    }

    [Fact]
    public async Task Complete_drives_every_move_and_every_refusal()
    {
        if (NoPython) return;
        var s = await JudgeOne("shelf");
        Assert.True(s.Ok, string.Join('\n', s.Problems));
        Assert.Empty(s.LeftOut);
        Assert.Equal((s.Size.States, s.Size.Moves, s.Size.Refusals), (s.Run!.Reach.States, s.Run.Reach.Moves, s.Run.Reach.Refusals));
        Assert.Equal(StateSpace.Explore(s.Model).States.Count, s.Run.Reach.States);
    }

    [Fact]
    public async Task Partial_covers_each_move_pair_and_kind_of_refusal_and_says_what_is_left()
    {
        if (NoPython) return;
        var file = Spaces("shelf");
        var s = (await Judge(file with { Spaces = [file.Spaces[0] with { Evidence = EvidenceKind.Partial }] })).Spaces.Single();
        Assert.True(s.Ok, string.Join('\n', s.Problems));
        var whole = await JudgeOne("shelf");
        Assert.Equal(whole.Run!.Reach.Transitions.Order(), s.Run!.Reach.Transitions.Order());
        Assert.Equal(whole.Run.Reach.RefusalKinds.Order(), s.Run.Reach.RefusalKinds.Order());
        Assert.True(s.Run.Requests < whole.Run.Requests, $"{s.Run.Requests} of {whole.Run.Requests}");
        Assert.Contains(s.LeftOut, l => l.StartsWith($"of {s.Size.States} states", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_space_without_a_driver_is_undriven_and_fails()
    {
        var file = Spaces("returns");
        var s = (await Judge(file with { Spaces = [file.Spaces[0] with { Driver = null }] })).Spaces.Single();
        Assert.StartsWith("undriven", s.Problems.Single());
    }

    [Fact]
    public async Task A_rule_that_spans_two_spaces_holds_in_its_home_and_on_the_product()
    {
        if (NoPython) return;
        var r = await Judge(OfTheRule());
        var rule = Assert.Single(r.Rules);
        Assert.True(r.Ok, string.Join('\n', rule.Problems.Concat(r.Spaces.SelectMany(s => s.Problems))));
        Assert.True(rule.JudgedIn > 0);
        Assert.Equal(["orders", "returns"], rule.Check.Looked.Select(l => l.Space));
        Assert.All(rule.Check.Looked, l => Assert.True(l.Moves > 0));
    }

    [Theory]
    [InlineData("oversell", "sells-what-is-gone")]
    [InlineData("return-unshipped", "takes-back-what-never-left")]
    public async Task A_fault_in_either_flow_breaks_the_rule_in_the_home_and_in_a_driven_run(string fault, string variant)
    {
        if (NoPython) return;
        var broken = ModelCheck.Of(ModelLoader.Load(Path.Combine(Folder, "shelf.kdl"), variant));
        Assert.Contains(broken.Violations, v => v.Rule == "shelf-is-real");

        var rule = (await Judge(OfTheRule(), fault)).Rules.Single();
        Assert.Contains(rule.Problems, p => p.StartsWith($"it breaks on the product, as in variant {variant}: ", StringComparison.Ordinal) && p.Contains("invariant 'shelf-is-real'"));
        Assert.Contains(rule.Problems, p => p == "its home 'shelf' does not hold");
    }

    [Fact]
    public async Task A_rule_with_no_home_fails()
    {
        Change("spaces.kdl", "rule \"shelf-is-real\" home=\"shelf\"", "rule \"shelf-is-real\"");
        Assert.Contains("has no home", await Problem());
        Change("spaces.kdl", "rule \"shelf-is-real\"", "rule \"shelf-is-real\" home=\"attic\"");
        Assert.Contains("'attic' is no space of this file", await Problem());
        Change("spaces.kdl", "home=\"attic\"", "home=\"shelf-idea\"");
        Assert.Contains("has no invariant of that name", await Problem());
    }

    /// <summary>What is wrong with the rule in the models alone.</summary>
    private Task<string> Problem()
    {
        var file = Spaces();
        var rule = file.Rules.Single();
        ModelCheck Of(string space, int limit) => ModelCheck.Of(ModelLoader.Load(file.Space(space)!.ModelPath), null, limit);
        var home = rule.Home != null && file.Space(rule.Home) is { } h ? Of(h.Name, 10_000) : null;
        var variants = home == null ? [] : home.Model.Variants.Select(v => new VariantCheck(v, ModelCheck.Of(ModelLoader.Load(file.Space(rule.Home!)!.ModelPath, v.Name)))).ToList();
        return Task.FromResult(string.Join('\n', SpanningRules.Check(rule, home, variants, [.. rule.Spans.Select(s => (s, Of(s, 3_000).Space))]).Problems));
    }

    [Fact]
    public async Task The_parts_of_a_rule_s_home_may_not_drift_from_the_full_models()
    {
        Assert.Equal("", await Problem());
        // The full model learns something the home does not know.
        Change("orders.kdl", "move from=\"Paid\" to=\"Cancelled\"", "move from=\"Paid\" to=\"Cancelled\"\n        move from=\"Shipped\" to=\"Cancelled\"");
        Assert.Contains("orders and shelf have drifted: orders allows cancel", await Problem());
        Change("orders.kdl", "\n        move from=\"Shipped\" to=\"Cancelled\"", "");
        Change("returns.kdl", "add \"shelf.back\" \"of.units\"", "add \"shelf.back\" \"of.units + 1\"");
        Assert.Contains("ends otherwise", await Problem());
        Change("returns.kdl", "of.units + 1", "of.units");
        // The home asks for more than the full model does: what it proves is not about the full one.
        Change("shelf.kdl", "param.units <= shelf.stock + shelf.back\"", "param.units < shelf.stock + shelf.back\"");
        Assert.Contains("and shelf does not: it requires", await Problem());
        Change("shelf.kdl", "param.units < shelf.stock + shelf.back\"", "param.units <= shelf.stock + shelf.back\"");
        Assert.Equal("", await Problem());
        // Orders know no returns, so an order may be placed while one is open, whatever the home makes of that.
        Change("shelf.kdl", "param.units <= shelf.stock + shelf.back\"", "param.units <= shelf.stock + shelf.back and not (r1 is Asked)\"");
        Assert.Contains("orders and shelf have drifted: orders allows place", await Problem());
    }

    [Fact]
    public async Task A_step_that_two_flows_share_is_a_sign_of_neither()
    {
        Change("spaces.kdl", "spans \"orders\" \"returns\"", "spans \"orders\" \"thorny-orders\" \"returns\"");
        var problem = await Problem();
        Assert.Contains("'orders' has no step in shelf that no other spanned space has", problem);
        Assert.Contains("'thorny-orders' has no step in shelf that no other spanned space has", problem);
        Assert.DoesNotContain("'returns' has no step", problem);
    }

    /// <summary>A space of a model written here, driven against a fake of it.</summary>
    private async Task<SpaceResult> JudgeModel(string evidence, string text, Action<ModelFake>? fault = null)
    {
        File.WriteAllText(Path.Combine(Folder, "own.kdl"), text);
        var driver = evidence is "proved" or "concept" ? "" : "driver=\"x\"";
        return (await new SpaceJudge(SpaceFile.Parse($"space \"own\" model=\"own.kdl\" evidence=\"{evidence}\" {driver} covers=\"it\"", SpacesFile), Folder, _ =>
        {
            var fake = new ModelFake(ModelLoader.Load(Path.Combine(Folder, "own.kdl")));
            fault?.Invoke(fake);
            return fake;
        }).JudgeAsync(overrides: evidence == "fuzzed" ? new SpaceOverrides(Requests: 500) : null)).Spaces.Single();
    }

    [Fact]
    public async Task Complete_drives_every_wait_in_every_state()
    {
        const string turns = """
            model "turns"
            actor "a" role="r"
            machine "Lock" {
                state "Free" initial=#true
                state "Held"
                instance "l1"
                instance "l2"
                action "take" { roles "r"; requires "count(Lock, Held) < 1" waits=#true; move from="Free" to="Held"; }
                action "drop" { roles "r"; move from="Held" to="Free"; }
            }
            machine "Lamp" {
                state "Off" initial=#true
                state "On"
                instance "lamp"
                action "switch" { roles "r"; move from="Off" to="On"; move from="On" to="Off"; }
            }
            """;
        var s = await JudgeModel("complete", turns);
        Assert.True(s.Ok, string.Join('\n', s.Problems));
        // Each of the two locks waits for the other, with the lamp off and with it on.
        var waits = s.Run!.Scenarios.Where(d => d.Scenario.Name.StartsWith("every wait", StringComparison.Ordinal)).ToList();
        Assert.Equal(4, waits.Count);
        Assert.Equal(s.Size.Refusals, s.Run.Reach.Refusals);
        Assert.False((await JudgeModel("complete", turns, f => f.RefuseInsteadOfWaiting.Add("take"))).Ok);
    }

    [Fact]
    public async Task A_state_outside_the_model_s_own_range_fails_its_space_and_not_the_tool()
    {
        // Two wrong passwords are now neither open, warned nor locked.
        var text = File.ReadAllText(Models.Sample("samples/sign-in/sign-in.kdl"));
        Assert.Contains("wrong > 0\"", text);
        var s = await JudgeModel("complete", text.Replace("wrong > 0\"", "wrong == 1\""));
        Assert.Contains(s.Problems, p => p.Contains("Account is always in one of its states"));
    }

    [Fact]
    public void A_walk_asks_for_one_reason_at_a_time()
    {
        var model = Models.Load("""
            model "desk"
            actor "a" role="staff"
            actor "b" role="guest"
            machine "Desk" {
                state "Shut" initial=#true
                state "Open"
                instance "d"
                action "open" { roles "staff"; move from="Shut" to="Open"; }
                action "shut" { roles "staff"; move from="Open" to="Shut"; }
            }
            """);
        var walks = new Walks(model, 1, 30);
        var refused = Enumerable.Range(1, 30).SelectMany(k => ScenarioText.Walk(model, walks.Walk(k, "x"))).Where(a => a.Attempt.Expect == Statewalk.Runner.Expected.Refused).ToList();
        // What a guest may not do anyway is tried where it could be done, so that the role is the only reason.
        Assert.Contains(refused, a => a.Attempt.Step.Actor == "b");
        Assert.All(refused.Where(a => a.Attempt.Step.Actor == "b"), a => Assert.Equal("role", Refusals.ReasonFor(model, a.At, a.Attempt.Step with { Actor = "a" }) ?? "role"));
    }

    [Fact]
    public async Task A_proof_names_what_it_cannot_take()
    {
        const string timer = """
            model "ticks"
            actor "a" role="r"
            machine "Clock" {
                state "On" initial=#true
                instance "c"
                field "n" type="int" initial=0 bound=10
                action "tick" { roles "r"; move from="On" to="On"; add "n" "1"; }
            }
            invariant "up" "c.n >= 0"
            """;
        Assert.Contains("Clock.n is read by a rule and decides nothing", (await JudgeModel("proved", timer)).Problems.Single());
        // The number is cut off by its bound, though it is in no state of the search.
        Assert.Contains("claims complete and was cut off", (await JudgeModel("complete", timer)).Problems.Single());
        // Read through a reference that starts as none: no value of it is a fact to build a proof on.
        var none = Models.Load("""
            model "keys"
            actor "a" role="r"
            machine "Key" {
                state "Kept" initial=#true
                state "Lost"
                instance "k"
                action "lose" { roles "r"; move from="Kept" to="Lost"; }
            }
            machine "Door" {
                state "Shut" initial=#true
                state "Open"
                instance "d"
                field "key" ref="Key"
                action "open" { roles "r"; requires "key is Kept"; move from="Shut" to="Open"; }
            }
            invariant "one" "count(Door, Open) <= 1"
            """);
        Assert.Contains(ProofScope.Obstacles(none), o => o.Contains("a reference that can be none"));
    }

    [Fact]
    public async Task An_eventually_that_was_not_judged_is_said_to_be_left_out()
    {
        var s = await JudgeModel("fuzzed", $$"""
            model "many"
            actor "a" role="r"
            machine "Door" {
                state "Shut" initial=#true
                state "Open"
                {{string.Join("\n    ", Enumerable.Range(1, 14).Select(i => $"instance \"d{i}\""))}}
                action "open" { roles "r"; move from="Shut" to="Open"; }
                action "shut" { roles "r"; move from="Open" to="Shut"; }
            }
            eventually "all-open" "count(Door, Open) == 14" within=60
            """);
        Assert.True(s.Check.Space.Truncated);
        Assert.Contains(s.LeftOut, l => l.StartsWith("eventually 'all-open' was not judged", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_time_of_a_budget_starts_with_the_first_scenario()
    {
        var budget = new Statewalk.Runner.RunBudget(null, 0.0005);
        await Task.Delay(60);
        Assert.Null(budget.Spent());
        await Task.Delay(60);
        Assert.Equal("the budget of time", budget.Spent());
    }

    [Fact]
    public async Task The_rule_is_judged_in_the_states_of_the_full_models_too()
    {
        // The home starts with a shelf of two and is sound. The full model starts with more promised than there is.
        Change("returns.kdl", "field \"stock\" type=\"int\" initial=3", "field \"stock\" type=\"int\" initial=2");
        Assert.Contains("shelf-is-real breaks in a state of returns", await Problem());
    }

    [Fact]
    public async Task A_driver_that_can_do_nothing_gives_no_evidence()
    {
        var file = Spaces("orders");
        var s = (await new SpaceJudge(file, Folder, _ => new Mute()).JudgeAsync(overrides: new SpaceOverrides(Requests: 50))).Spaces.Single();
        Assert.StartsWith("nothing was driven to its end", s.Problems.Single());
    }

    private sealed class Mute : IDriver
    {
        public Task<Reply> SendAsync(Request request, CancellationToken ct = default) => Task.FromResult(new Reply { Id = request.Id, Result = request.Op is "hello" or "bye" ? "ok" : "unsupported" });

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_state_the_home_does_not_know_is_named_or_reported()
    {
        Change("spaces.kdl", "    state \"Order.Packed\" as=\"Placed\"\n", "");
        Assert.Contains("say which it takes them for", await Problem());
    }

    [Fact]
    public async Task A_rule_fails_when_no_variant_breaks_it_in_one_of_its_flows()
    {
        Change("shelf.kdl", "change \"Return.ask\" \"requires\" from=\"of is Shipped\" to=\"of is Shipped or of is Cancelled\"", "remove \"Order.place\" \"requires\"");
        var problem = await Problem();
        Assert.Contains("no variant of shelf changes a step of 'returns' and breaks shelf-is-real", problem);
        Assert.DoesNotContain("changes a step of 'orders'", problem);
    }

    [Fact]
    public async Task A_split_that_leaves_a_rule_reading_what_no_part_has_fails()
    {
        Change("shelf.kdl", "invariant \"shelf-is-real\" \"", "machine \"Bin\" {\n    state \"Empty\" initial=#true\n    instance \"bin\"\n}\ninvariant \"shelf-is-real\" \"bin is Empty and ");
        Assert.Contains("reads Bin, which none of orders, returns has", await Problem());
    }

    [Fact]
    public async Task A_home_that_is_only_fuzzed_is_none()
    {
        var file = OfTheRule();
        var rule = (await new SpaceJudge(file with { Spaces = [.. file.Spaces.Select(s => s with { Driver = null, Evidence = EvidenceKind.Fuzzed })] }, Folder, _ => throw new InvalidOperationException()).JudgeAsync()).Rules.Single();
        Assert.Contains(rule.Problems, p => p.Contains("is fuzzed: a home sees every state"));
    }

    [Fact]
    public void A_file_with_problems_names_them_all()
    {
        var e = Assert.Throws<ModelException>(() => SpaceFile.Parse("""
            space "a" model="gone.kdl" evidence="complete" covers="x"
            space "b" model="shelf.kdl" evidence="verified" covers="x"
            space "c" model="shelf.kdl" evidence="concept" driver="x" covers="x" coverage="y"
            space "d" model="shelf.kdl" evidence="fuzzed" seed="x"
            rule "r" { spans "a" "nowhere"; }
            """, SpacesFile));
        var all = string.Join('\n', e.Problems);
        foreach (var part in new[] { "no model file 'gone.kdl'", "evidence= is one of complete, partial, fuzzed, proved, concept", "has no driver", "no property 'coverage'", "covers=", "seed= takes a whole number", "spans 'nowhere'" }) Assert.Contains(part, all);
    }

    [Fact]
    public async Task A_concept_model_is_concept_evidence_and_nothing_else()
    {
        Change("spaces.kdl", "model=\"shelf-idea.kdl\" evidence=\"concept\"", "model=\"returns.kdl\" evidence=\"concept\"");
        var e = await Assert.ThrowsAsync<ModelException>(() => JudgeOne("shelf-idea"));
        Assert.Contains("claims concept and its model is of kind application", e.Message);
    }

    [Fact]
    public void An_estimate_suggests_a_kind_and_a_split()
    {
        SpaceSize Of(string text) => SpaceSize.Of(ModelCheck.Of(Models.Load(text)));
        string Doors(string machine, int count) => $$"""
            machine "{{machine}}" {
                state "Shut" initial=#true
                state "Open"
                {{string.Join("\n    ", Enumerable.Range(1, count).Select(i => $"instance \"{machine.ToLowerInvariant()}{i}\""))}}
                action "open-{{machine.ToLowerInvariant()}}" { roles "r"; move from="Shut" to="Open"; }
                action "shut-{{machine.ToLowerInvariant()}}" { roles "r"; move from="Open" to="Shut"; }
            }
            """;
        var small = Of($"model \"m\"\nactor \"a\" role=\"r\"\n{Doors("Door", 3)}");
        Assert.Equal((8, 24L, 24L, 192L, EvidenceKind.Complete, null), (small.States, small.Moves, small.Refusals, small.Requests, small.Suggested, small.Split));
        var large = Of($"model \"m\"\nactor \"a\" role=\"r\"\n{Doors("Door", 6)}\n{Doors("Gate", 6)}");
        Assert.Equal(EvidenceKind.Partial, large.Suggested);
        Assert.Contains("nothing connects Door with Gate", large.Split);
        Assert.Contains("64 + 64 states", large.Split);
    }

    [Fact]
    public void A_proof_is_for_any_number_of_what_is_alike()
    {
        Assert.Equal(["Order"], ProofScope.AnyNumberOf(ModelLoader.Load(Path.Combine(Folder, "amounts.kdl"))));
        // A return names its order, so two orders are not all there is to it.
        Assert.Empty(ProofScope.AnyNumberOf(ModelLoader.Load(Path.Combine(Folder, "shelf.kdl"))));
        Change("amounts.kdl", "invariant \"never", "invariant \"few\" \"count(Order, Placed) <= 3\"\ninvariant \"never");
        Assert.Empty(ProofScope.AnyNumberOf(ModelLoader.Load(Path.Combine(Folder, "amounts.kdl"))));
        Assert.Contains(ProofScope.Obstacles(ModelLoader.Load(Models.Sample("samples/order/order.kdl")) with { Invariants = [] }), o => o.Contains("no invariant"));
    }

    [Fact]
    public async Task A_rule_that_breaks_is_not_proved_and_the_step_is_shown()
    {
        if (NoPython || !TlcOwnershipTests.OnPath("docker")) return;
        // Four orders reach what three of this size do not: the exploration's bound hides nothing from the proof.
        Change("amounts.kdl", "requires \"shelf.out + param.units <= shelf.stock + shelf.back\"", "requires \"shelf.out + param.units <= shelf.stock + shelf.back + 1\"");
        var s = await JudgeOne("amounts");
        Assert.Null(s.Fault);
        Assert.False(s.Ok);
        Assert.Contains(s.Problems, p => p.Contains("breaks in the model") || p.StartsWith("not proved: from ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_rule_that_is_true_and_not_inductive_is_not_proved()
    {
        if (NoPython || !TlcOwnershipTests.OnPath("docker")) return;
        // True of every state that is reached. A step from a state nobody reaches, with a stock other than 500, breaks it.
        Change("amounts.kdl", "\"shelf.out <= shelf.stock + shelf.back\"\n", "\"shelf.out <= 500 + shelf.back\"\n");
        var s = await JudgeOne("amounts");
        Assert.Null(s.Fault);
        Assert.Contains(s.Problems, p => p.StartsWith("not proved: from ", StringComparison.Ordinal) && p.Contains("f_shelf_out="));
        Assert.Null(s.Run);
    }
}

[Collection("console")]
public class SpaceCommandTests : ShopSpaces
{
    private static async Task<(int Exit, JsonNode Json)> Cli(params string[] args)
    {
        var (exit, text) = await CliTests.Cli([.. args, "--json"]);
        return (exit, JsonNode.Parse(text)!);
    }

    [Fact]
    public async Task The_sample_shows_its_kinds_apart()
    {
        if (NoPython || !TlcOwnershipTests.OnPath("docker")) return;
        var (exit, json) = await Cli("spaces", SpacesFile, "--out", Path.Combine(Folder, "out"));
        Assert.True(exit == 0, json.ToJsonString());
        Assert.Equal("statewalk.spaces/1", (string)json["schema"]!);
        Assert.Equal(["complete", "partial", "fuzzed", "proved", "concept"], json["evidence"]!.AsObject().Select(k => k.Key));
        JsonNode Of(string kind, string name) => json["evidence"]![kind]!.AsArray().Single(s => (string)s!["name"]! == name)!;
        Assert.Empty(Of("complete", "shelf")["leftOut"]!.AsArray());
        Assert.NotEmpty(Of("fuzzed", "orders")["leftOut"]!.AsArray());
        Assert.True((bool)Of("proved", "amounts")["proof"]!["proved"]!);
        Assert.Equal("1 of Shelf, as declared, any number of Order", (string)Of("proved", "amounts")["proof"]!["for"]!);
        Assert.Equal("driven", (string)Of("proved", "amounts")["product"]!);
        Assert.Equal("not driven", (string)Of("concept", "shelf-idea")["product"]!);
        var rule = Assert.Single(json["rules"]!.AsArray())!;
        Assert.Equal("model and product", (string)rule["holdsFor"]!);
        // One number over the kinds would say nothing true.
        Assert.DoesNotContain(json.AsObject(), f => f.Key is "total" or "percent" or "states" or "requests");
    }

    [Fact]
    public async Task An_estimate_runs_nothing()
    {
        Change("spaces.kdl", Driver(), "exit 9");
        var (exit, json) = await Cli("spaces", SpacesFile, "--estimate", "--out", Path.Combine(Folder, "out"));
        Assert.Equal(0, exit);
        var shelf = json["evidence"]!["complete"]![0]!;
        Assert.Equal(3876, (long)shelf["size"]!["requests"]!);
        Assert.Null(shelf["ok"]);
        Assert.True((bool)json["evidence"]!["fuzzed"]![0]!["size"]!["cutOff"]!);
    }

    [Fact]
    public async Task What_belongs_to_one_space_needs_its_name()
    {
        foreach (var option in new[] { "--seed", "--walk", "--requests", "--minutes" }) Assert.Equal(2, (await CliTests.Cli("spaces", SpacesFile, option, "3")).Exit);
        Assert.Equal(2, (await CliTests.Cli("spaces", SpacesFile, "--space", "attic")).Exit);
    }

    [Fact]
    public async Task A_driver_that_does_not_run_is_a_fault_and_no_finding()
    {
        Assert.Equal(3, (await CliTests.Cli("spaces", SpacesFile, "--space", "returns", "--driver", "exit 9", "--out", Path.Combine(Folder, "out"))).Exit);
    }

    [Fact]
    public async Task A_run_with_a_budget_names_what_it_did_not_run()
    {
        if (NoPython) return;
        var file = Path.Combine(Folder, "two.feature");
        File.WriteAllText(file, """
            Scenario: first
              Do ask on r1 as ann
            Scenario: second
              Do ask on r2 as ann
            """);
        var (exit, json) = await Cli("run", Path.Combine(Folder, "returns.kdl"), file, "--driver", Driver(), "--requests", "3");
        Assert.Equal(0, exit);
        Assert.Equal(["first"], json["scenarios"]!.AsArray().Select(s => (string)s!["name"]!));
        Assert.Equal(["second"], json["notRun"]!.AsArray().Select(s => (string)s!));
        (_, json) = await Cli("run", Path.Combine(Folder, "returns.kdl"), file, "--driver", Driver());
        Assert.False(json.AsObject().ContainsKey("notRun"));
    }
}
