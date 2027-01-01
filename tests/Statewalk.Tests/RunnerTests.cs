using System.Text.Json;
using Statewalk.Binders;
using Statewalk.Driver;
using Statewalk.Engine;
using Statewalk.Gen;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;

namespace Statewalk.Tests;

public class ScenarioParserTests
{
    private static readonly Model.Model M = Models.Load(Models.Invitation);

    [Fact]
    public void Parses_every_step_kind()
    {
        var f = ScenarioParser.Parse("""
            Feature: invitations
            # a comment
            Scenario: one
              Given link1 is Current
              Navigate link2 to Current as ops
              Do accept on link2 as olive with note=hi, n=2
              Expect owner is Active
              Do accept on link2 as olive   # again
              Expect refused link_invalid
            Scenario: two
              Expect refused
            """);
        Assert.Equal("invitations", f.Feature);
        Assert.Equal(2, f.Scenarios.Count);
        var steps = f.Scenarios[0].Steps;
        Assert.IsType<GivenStep>(steps[0]);
        Assert.Equal("ops", Assert.IsType<NavigateStep>(steps[1]).Actor);
        var d = Assert.IsType<DoStep>(steps[2]);
        Assert.Equal(new Dictionary<string, string> { ["note"] = "hi", ["n"] = "2" }, d.Args);
        Assert.Equal("link_invalid", Assert.IsType<ExpectRefusedStep>(steps[5]).Code);
    }

    [Fact]
    public void Refuses_an_unknown_step_naming_the_line()
    {
        var e = Assert.Throws<ScenarioException>(() => ScenarioParser.Parse("Scenario: x\n  Then it works\n", "s.feature"));
        Assert.Contains("s.feature:2", e.Message);
    }

    [Fact]
    public void Validation_checks_names_and_agreement_with_the_model()
    {
        var f = ScenarioParser.Parse("""
            Scenario: forbidden without refusal
              Do accept on link1 as bob
            Scenario: allowed but expects refusal
              Do accept on link1 as olive
              Expect refused
            Scenario: wrong expectation
              Do accept on link1 as olive
              Expect link1 is Void
            Scenario: unknown names
              Do fly on link1 as olive
            Scenario: unreachable
              Navigate link1 to Void as olive
            """);
        string V(int i) => string.Join(" ", ScenarioParser.Validate(M, f.Scenarios[i]));
        Assert.Contains("forbids accept on link1 as bob", V(0));
        Assert.Contains("allows accept on link1 as olive", V(1));
        Assert.Contains("has link1 in Accepted here, not Void", V(2));
        Assert.Contains("has no action 'fly'", V(3));
        Assert.Contains("no path", V(4));
    }
}

public class RunnerTests
{
    private static readonly Model.Model M = Models.Load(Models.Invitation);

    private static async Task<(ScenarioResult Result, ModelFake Fake, Coverage Coverage)> Run(string text, Action<ModelFake>? defect = null, bool refusals = false, Model.Model? model = null)
    {
        model ??= M;
        var fake = new ModelFake(model);
        defect?.Invoke(fake);
        var coverage = new Coverage();
        var runner = new ScenarioRunner(model, fake, new RunOptions { Refusals = refusals }, coverage);
        var s = ScenarioParser.Parse(text, "t.feature").Scenarios.Single();
        return (await runner.RunAsync(s), fake, coverage);
    }

    [Fact]
    public async Task A_faithful_product_passes_and_every_step_is_observed()
    {
        var (r, fake, cov) = await Run("""
            Scenario: reissue then accept
              Navigate link1 to Void
              Do accept on link2 as olive
              Expect owner is Active
            """);
        Assert.Equal(Outcome.Passed, r.Outcome);
        Assert.Equal(1, fake.Resets);
        // reset + 2 steps, each observing all 3 instances
        Assert.Equal(9, fake.Requests.Count(q => q.Op == "observe"));
        Assert.Equal(2, cov.Transitions.Count);
        Assert.Single(cov.Pairs);
        var reissue = fake.Requests.First(q => q.Op == "perform");
        Assert.Equal(("reissue", "link2", "ops", "host"), (reissue.Action, reissue.Instance, reissue.Actor, reissue.Role));
        Assert.Contains(reissue.Expect!, c => c.Instance == "link1" && c.To == "Void");
    }

    [Fact]
    public async Task An_accepted_forbidden_action_fails_with_the_shortest_path_confirmed()
    {
        var order = ModelLoader.Load(Models.Sample("samples/order/order.kdl"));
        var (r, fake, _) = await Run("""
            Scenario: a long way round, then a forbidden approve
              Do draft on o1 as cara
              Do submit on o1 as cara
              Do reject on o1 as max
              Do revise on o1 as cara
              Do approve on o1 as max
              Expect refused
            """, f => f.AcceptForbidden.Add("approve"), model: order);
        Assert.Equal(Outcome.Failed, r.Outcome);
        var f = r.Failure!;
        Assert.Equal("accepted-forbidden", f.Kind);
        Assert.Contains("o1 is Draft", f.Message);
        Assert.Equal(4, f.Path.Count);
        Assert.Equal(["draft on o1 as cara", "approve on o1 as max (expect refused)"], f.ShortestPath);
        Assert.Equal("reproduced by replaying this path", f.Reproduced);
        Assert.Equal(2, fake.Resets);
    }

    [Fact]
    public async Task A_refused_allowed_action_fails()
    {
        var (r, _, _) = await Run("Scenario: x\n  Do accept on link1 as olive\n", f => f.RefuseAllowed.Add("accept"));
        Assert.Equal(Outcome.Failed, r.Outcome);
        Assert.Equal("refused-allowed", r.Failure!.Kind);
        Assert.Equal(["accept on link1 as olive"], r.Failure.ShortestPath);
    }

    [Fact]
    public async Task A_missing_effect_is_a_state_mismatch_naming_expected_and_observed()
    {
        var (r, _, _) = await Run("Scenario: x\n  Do reissue on link2 as ops\n", f => f.DropEffects.Add("reissue"));
        Assert.Equal(Outcome.Failed, r.Outcome);
        Assert.Equal("state-mismatch", r.Failure!.Kind);
        var mm = Assert.Single(r.Failure.Mismatches);
        Assert.Equal(new Mismatch("link1", "Invalid", "Current"), mm);
        Assert.Contains(r.Failure.Artifacts, a => a.Path == "/tmp/fake/reissue.log");
    }

    [Fact]
    public async Task A_refusal_that_changes_state_fails()
    {
        var (r, _, _) = await Run("Scenario: x\n  Do accept on link1 as bob\n  Expect refused\n", f => f.DirtyRefusalOn.Add("owner"));
        Assert.Equal("refusal-changed-state", r.Failure!.Kind);
    }

    [Fact]
    public async Task A_refusal_with_the_wrong_code_fails_when_the_scenario_names_one()
    {
        var (r, _, _) = await Run("Scenario: x\n  Do accept on link1 as bob\n  Expect refused invitation_email_mismatch\n");
        Assert.Equal("wrong-refusal", r.Failure!.Kind);
    }

    [Fact]
    public async Task Refusal_checks_try_every_forbidden_attempt_after_every_step()
    {
        var (r, fake, cov) = await Run("Scenario: x\n  Do accept on link1 as olive\n", refusals: true);
        Assert.Equal(Outcome.Passed, r.Outcome);
        var probes = fake.Requests.Where(q => q.Op == "perform").Skip(0).Select(q => $"{q.Action} {q.Instance} {q.Actor}").ToList();
        Assert.Contains("accept link1 bob", probes);      // role, initially
        Assert.Contains("accept link1 olive", probes);    // the step, then probed again after: state
        Assert.Contains("reissue link2 ops", probes);     // guard, after accepting
        Assert.True(cov.Refusals.Count >= 4);
    }

    [Fact]
    public async Task Unsupported_probes_are_recorded_not_passed()
    {
        var (r, _, cov) = await Run("Scenario: x\n  Do accept on link1 as olive\n", f => f.Unsupported.Add("reissue:bob"), refusals: true);
        Assert.Equal(Outcome.Passed, r.Outcome);
        Assert.Contains(cov.Unsupported, k => k.Contains("reissue link2"));
        Assert.DoesNotContain(cov.Refusals, k => cov.Unsupported.Contains(k));
    }

    [Fact]
    public async Task An_expected_refusal_the_driver_cannot_attempt_is_listed_not_checked_and_the_scenario_goes_on()
    {
        var (r, _, cov) = await Run("""
            Scenario: x
              Do reissue on link2 as bob
              Expect refused
              Do accept on link1 as bob
              Expect refused
            """, f => f.Unsupported.Add("reissue:bob"));
        Assert.Equal(Outcome.Passed, r.Outcome);
        Assert.Contains(r.NotChecked!, n => n.StartsWith("reissue on link2 as bob"));
        Assert.Contains(cov.Unsupported, k => k.Contains("reissue link2"));
        Assert.Contains(cov.Refusals, k => k.Contains("accept link1"));
        Assert.Contains("1 not checked", Reports.Text(r));
    }

    [Fact]
    public async Task An_invariant_is_checked_over_the_observed_state_after_every_step()
    {
        // The product does what the model says, and the model reaches a world its own rule forbids:
        // the run reports the rule, with the path, as TLC would.
        var strict = Models.Load(Models.Invitation + "\ninvariant \"nobody-accepts\" \"count(Invitation, Accepted) == 0\"\n");
        var (r, _, _) = await Run("Scenario: x\n  Do reissue on link2 as ops\n  Do accept on link2 as olive\n", model: strict);
        Assert.Equal(Outcome.Failed, r.Outcome);
        Assert.Equal("invariant", r.Failure!.Kind);
        Assert.Contains("nobody-accepts", r.Failure.Message);
        Assert.Equal(["reissue on link2 as ops", "accept on link2 as olive"], r.Failure.ShortestPath);
    }

    [Fact]
    public async Task A_driver_fault_is_an_error_not_a_failure()
    {
        var fake = new FaultingDriver();
        var runner = new ScenarioRunner(M, fake, new RunOptions(), new Coverage());
        var r = await runner.RunAsync(ScenarioParser.Parse("Scenario: x\n  Do accept on link1 as olive\n").Scenarios[0]);
        Assert.Equal(Outcome.Error, r.Outcome);
        Assert.Equal("driver-fault", r.Failure!.Kind);
        Assert.Contains("path taken: reset", Reports.Text(r));
        Assert.DoesNotContain("shortest path", Reports.Text(r));
    }

    [Fact]
    public async Task The_sample_scenarios_pass_against_a_faithful_product()
    {
        var model = ModelLoader.Load(Models.Sample("samples/order/order.kdl"));
        var file = ScenarioParser.Load(Models.Sample("samples/order/order.feature"));
        var runner = new ScenarioRunner(model, new ModelFake(model), new RunOptions { Refusals = true }, new Coverage());
        foreach (var s in file.Scenarios) Assert.Equal(Outcome.Passed, (await runner.RunAsync(s)).Outcome);
    }

    private sealed class FaultingDriver : IDriver
    {
        public Task<Reply> SendAsync(Request request, CancellationToken ct = default) =>
            Task.FromResult(request.Op == "perform" ? Reply.Fault("the browser crashed") : new Reply { Result = "ok", State = request.Instance == "owner" ? "Pending" : request.Instance == "link1" ? "Current" : "Unissued" });

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

public class GeneratorTests
{
    [Theory]
    [InlineData("invitation")]
    [InlineData("order")]
    public async Task Generated_scenarios_are_valid_cover_the_model_and_pass_a_faithful_product(string which)
    {
        var model = which == "order" ? ModelLoader.Load(Models.Sample("samples/order/order.kdl")) : Models.Load(Models.Invitation);
        var generated = Generator.Generate(model);
        Assert.Equal(model.Actions.Any(a => a.Params.Count > 0)
            ? ["transitions.feature", "pairs.feature", "refusals.feature", "params.feature"]
            : ["transitions.feature", "pairs.feature", "refusals.feature"], generated.Select(g => g.FileName));
        var coverage = new Coverage();
        var runner = new ScenarioRunner(model, new ModelFake(model), new RunOptions(), coverage);
        foreach (var g in generated)
        {
            var file = ScenarioParser.Parse(g.Text, g.FileName);
            Assert.Equal(g.Scenarios, file.Scenarios.Count);
            foreach (var s in file.Scenarios)
            {
                Assert.Empty(ScenarioParser.Validate(model, s));
                var r = await runner.RunAsync(s);
                Assert.True(r.Outcome == Outcome.Passed, Reports.Text(r));
            }
        }
        var space = StateSpace.Explore(model);
        var (t, p, rf) = Coverage.Targets(space);
        Assert.Equal(t.Count, coverage.Transitions.Count(t.Contains));
        Assert.Equal(p.Count, coverage.Pairs.Count(p.Contains));
        Assert.Equal(rf.Count, coverage.Refusals.Count(rf.Contains));
    }

    /// <summary>Generation reads its paths off the exploration; a scenario must stay the text a search from the start would have written.</summary>
    [Theory]
    [InlineData("invitation")]
    [InlineData("samples/order/order.kdl")]
    [InlineData("samples/timer/timer.kdl")]
    [InlineData("samples/sign-in/sign-in.kdl")]
    [InlineData("samples/runners/runners.kdl")]
    [InlineData("samples/weeks/weeks.kdl")]
    [InlineData("samples/poll/poll.kdl")]
    [InlineData("drivers/react-hooks/sample/use-search.kdl")]
    [InlineData("tests/Statewalk.Tests/models/kept-driver.kdl")]
    public void The_explored_path_to_every_world_is_the_one_a_search_finds(string which)
    {
        var model = which == "invitation" ? Models.Load(Models.Invitation) : ModelLoader.Load(Models.Sample(which));
        var space = StateSpace.Explore(model);
        Assert.True(space.States.Count > 1);
        foreach (var w in space.States) Assert.Equal(Planner.ToWorld(model, model.Initial, w), Generator.PathTo(space, w));
    }

    [Fact]
    public async Task Generated_coverage_catches_an_injected_defect()
    {
        var model = ModelLoader.Load(Models.Sample("samples/order/order.kdl"));
        var fake = new ModelFake(model);
        fake.AcceptForbidden.Add("cancel");
        var runner = new ScenarioRunner(model, fake, new RunOptions(), new Coverage());
        var refusals = Generator.Generate(model).Single(g => g.FileName == "refusals.feature");
        var results = new List<ScenarioResult>();
        foreach (var s in ScenarioParser.Parse(refusals.Text).Scenarios) results.Add(await runner.RunAsync(s));
        var failed = results.Where(r => r.Outcome == Outcome.Failed).ToList();
        Assert.NotEmpty(failed);
        Assert.All(failed, r => Assert.Equal("accepted-forbidden", r.Failure!.Kind));
        Assert.Contains(failed, r => r.Failure!.ShortestPath.Last().StartsWith("cancel on o1"));
    }
}

/// <summary>A scenario that ends in a state the product shows like another goes on until the two differ.</summary>
public class LookAlikeTests
{
    private const string Saves = """
        model "saves"
        actor "pat" role="person"
        actor "net" role="network"
        machine "Save" {
            state "Idle" initial=#true terminal=#true
            state "Pending"
            state "Queued" observe-as="Pending" description="another save waits behind the one on its way"
            instance "save"
            action "leave" {
                param "minutes" type="int" min=1 max=9 default=5
                move from="Idle" to="Pending"
                move from="Pending" to="Queued"
                roles "person"
            }
            action "answer" environment=#true {
                move from="Pending" to="Idle"
                move from="Queued" to="Pending"
                roles "network"
            }
        }
        """;

    /// <summary>A cell that sends one save at a time. It shows whether one is on its way, and not whether another waits.</summary>
    private sealed class Cell(bool dropsQueued) : IDriver
    {
        private bool _sending, _waiting;

        public Task<Reply> SendAsync(Request r, CancellationToken ct = default)
        {
            if (r.Op == "reset") _sending = _waiting = false;
            if (r.Op == "observe") return Task.FromResult(new Reply { Result = "ok", State = _sending ? "Pending" : "Idle" });
            if (r.Action == "leave") (_sending, _waiting) = (true, _sending && !dropsQueued);
            if (r.Action == "answer") (_sending, _waiting) = (_waiting, false);
            return Task.FromResult(new Reply { Result = r.Op is "perform" or "advance" ? "done" : "ok" });
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static async Task<List<string>> Failed(Model.Model model, string text, IDriver driver)
    {
        var runner = new ScenarioRunner(model, driver, new RunOptions(), new Coverage());
        var failed = new List<string>();
        foreach (var s in ScenarioParser.Parse(text).Scenarios)
        {
            Assert.Empty(ScenarioParser.Validate(model, s));
            if ((await runner.RunAsync(s)).Outcome != Outcome.Passed) failed.Add(s.Name);
        }
        return failed;
    }

    private static string Text(Model.Model model, string file) => Generator.Generate(model).Single(g => g.FileName == file).Text;

    private static string Ending(string text, string scenario) => text.Split("\n\n").Single(s => s.StartsWith($"Scenario: {scenario}\n")).TrimEnd();

    /// <summary>The scenarios as they were before they went on: each up to the line that says why it does.</summary>
    private static string CutShort(string text) => string.Join("\n\n", text.Split("\n\n").Select(s => s.Split("  # goes on")[0]));

    [Theory]
    [InlineData("transitions.feature", "leave save: Pending -> Queued")]
    [InlineData("pairs.feature", "leave save: Idle -> Pending, then leave save: Pending -> Queued")]
    public async Task A_dropped_save_is_caught_by_the_answer_to_the_one_before_it(string file, string scenario)
    {
        var model = Models.Load(Saves);
        var text = Text(model, file);
        Assert.EndsWith("  Expect save is Queued\n  # goes on, since save is Queued, which looks like Pending\n  Do answer on save as net\n  Expect save is Pending", Ending(text, scenario));
        Assert.Empty(await Failed(model, text, new Cell(dropsQueued: false)));
        Assert.Contains(scenario, await Failed(model, text, new Cell(dropsQueued: true)));
        Assert.DoesNotContain(scenario, await Failed(model, CutShort(text), new Cell(dropsQueued: true)));
    }

    [Fact]
    public void A_parameter_value_goes_on_too_and_refusals_do_not()
    {
        var files = Generator.Generate(Models.Load(Saves)).ToDictionary(g => g.FileName, g => g.Text);
        Assert.Equal(3, files["params.feature"].Split("# goes on, since save is Pending, which looks like Queued").Length - 1);
        Assert.DoesNotContain("# goes on", files["refusals.feature"]);
    }

    [Fact]
    public async Task A_binder_goes_on_by_the_steps_it_performs()
    {
        var model = Models.Load(Saves);
        string Binder(string performs)
        {
            var p = new Placement(model, BinderFile.Parse($$"""binder "web" driver="x" { performs "{{performs}}"; observes "Save"; }""", "binders.kdl", model));
            return Generator.ForBinder(p, p.Binders[0]).Text;
        }
        Assert.Contains("leave save: Pending -> Queued", await Failed(model, Binder("Save.*"), new Cell(dropsQueued: true)));
        var alone = Binder("Save.leave");
        Assert.Contains("Expect save is Queued", alone);
        Assert.DoesNotContain("Do answer", alone);
    }

    [Fact]
    public void Of_steps_that_tell_equally_soon_the_environments_comes_first()
    {
        // The person's undo is declared first, and a refused undo would tell the two apart as well.
        var model = Models.Load(Saves.Replace("action \"leave\" {", """
            action "undo" {
                move from="Queued" to="Pending"
                roles "person"
            }
            action "leave" {
            """));
        Assert.EndsWith("Do answer on save as net\n  Expect save is Pending", Ending(Text(model, "transitions.feature"), "leave save: Pending -> Queued"));
    }

    /// <summary>Two instances are in doubt at the end. Leaving the cell again would tell of the one as soon, but it is an act that could mend the other.</summary>
    [Fact]
    public void Of_ways_equally_long_the_one_with_fewest_acts_of_a_person_is_taken()
    {
        var model = Models.Load("""
            model "cell"
            actor "pat" role="person"
            actor "net" role="network"
            machine "Cell" {
                state "Stored" initial=#true terminal=#true
                state "Typed" observe-as="Shown"
                state "Sent" observe-as="Shown"
                instance "cell"
                action "type" { move from="Stored" to="Typed"; move from="Sent" to="Typed"; roles "person"; }
                action "leave" {
                    move from="Typed" to="Sent"
                    roles "person"
                    requires "save is Idle"
                    effect instance="save" from="Idle" to="Pending"
                }
                action "leaveWhileSaving" {
                    move from="Typed" to="Sent"
                    roles "person"
                    requires "save is Pending"
                    effect instance="save" from="Pending" to="Queued"
                }
                action "leaveUntouched" { move from="Sent" to="Sent"; roles "person"; }
            }
            machine "Save" {
                state "Idle" initial=#true terminal=#true
                state "Pending"
                state "Queued" observe-as="Pending"
                instance "save"
                action "answer" environment=#true {
                    move from="Pending" to="Idle"
                    roles "network"
                    effect instance="cell" from="Sent" to="Stored"
                }
                action "answerFirst" environment=#true { move from="Queued" to="Pending"; roles "network"; }
            }
            """);
        Assert.EndsWith("""
              # goes on, since save is Queued, which looks like Pending; cell is Sent, which looks like Typed
              Do answerFirst on save as net
              Expect save is Pending
              Do answer on save as net
              Expect save is Idle
            """.ReplaceLineEndings("\n"), Ending(Text(model, "transitions.feature"), "leaveWhileSaving cell: Typed -> Sent"));
    }

    [Fact]
    public void States_no_step_tells_apart_are_left_as_they_are()
    {
        var model = Models.Load(Models.Invitation); // Void and Expired both look Invalid, and nothing follows either
        Assert.All(Generator.Generate(model), g => Assert.DoesNotContain("# goes on", g.Text));
    }

    /// <summary>The two part several steps on, and then only in a field that nothing in the model reads.</summary>
    [Fact]
    public void The_way_on_can_be_long_and_end_in_a_field()
    {
        var model = Models.Load("""
            model "timer"
            actor "pat" role="person"
            machine "Timer" {
                field "minutes" type="int" initial=0 bound=20
                state "Stopped" initial=#true terminal=#true
                state "Running" observe-as="On"
                state "Paused" observe-as="On"
                state "RunningAway" observe-as="Away"
                state "PausedAway" observe-as="Away"
                instance "t"
                action "start" { move from="Stopped" to="Running"; roles "person"; }
                action "pause" { move from="Running" to="Paused"; move from="Paused" to="Paused"; roles "person"; }
                action "leave" { move from="Running" to="RunningAway"; move from="Paused" to="PausedAway"; roles "person"; }
                action "stop" {
                    move from="RunningAway" to="Stopped" { add "minutes" "5"; }
                    move from="PausedAway" to="Stopped"
                    roles "person"
                }
            }
            """);
        Assert.EndsWith("Do leave on t as pat\n  Expect t is PausedAway\n  Do stop on t as pat\n  Expect t is Stopped", Ending(Text(model, "transitions.feature"), "pause t: Running -> Paused"));
    }
}

public class ProtocolTests
{
    private static string Sh(string script) => $"/bin/sh -c '{script}'";

    // findstr reads its input to the end and writes only lines that hold the word.
    private static string Silent => OperatingSystem.IsWindows() ? "findstr no-such-word" : Sh("cat >/dev/null");
    private static string Garbage => OperatingSystem.IsWindows() ? "echo not-json& findstr no-such-word" : Sh("read l; echo not-json");
    private static string Exiting => OperatingSystem.IsWindows() ? "exit 3" : Sh("read l; exit 3");

    [Fact]
    public async Task A_process_driver_round_trips_one_json_line_each_way()
    {
        if (OperatingSystem.IsWindows()) return; // a shell script; BinderCliTests run a .NET driver there
        const string echo = "while IFS= read -r l; do id=$(printf %s \"$l\" | sed -E \"s/.*\\\"id\\\":([0-9]+).*/\\1/\"); printf \"{\\\"id\\\":%s,\\\"result\\\":\\\"ok\\\",\\\"state\\\":\\\"Current\\\"}\\n\" \"$id\"; done";
        await using var d = ProcessDriver.Start(Sh(echo), TimeSpan.FromSeconds(20));
        var r1 = await d.SendAsync(new Request { Op = "observe", Machine = "Invitation", Instance = "link1" });
        var r2 = await d.SendAsync(new Request { Op = "observe", Machine = "Invitation", Instance = "link2" });
        Assert.Equal(("ok", "Current", 1), (r1.Result, r1.State, r1.Id));
        Assert.Equal(2, r2.Id);
    }

    [Fact]
    public async Task A_driver_command_may_quote_its_program_and_its_arguments()
    {
        var built = Path.Combine(Models.RepoRoot, "samples", "order", "Order.Driver", "bin", AppContext.BaseDirectory.Contains("Release") ? "Release" : "Debug", "net10.0", "Order.Driver.dll");
        await using var d = ProcessDriver.Start($"\"dotnet\" \"{built}\" \"api\"", TimeSpan.FromSeconds(60));
        var hello = await d.SendAsync(new Request { Op = "hello", Protocol = 1 });
        Assert.True(hello.Result == "ok", hello.Message);
        Assert.Equal("order-sample-api", hello.Driver); // the driver's word for having read "api"
    }

    [Fact]
    public async Task A_silent_driver_is_a_fault_at_the_deadline()
    {
        await using var d = ProcessDriver.Start(Silent, TimeSpan.FromMilliseconds(300));
        var r = await d.SendAsync(new Request { Op = "reset" });
        Assert.Equal("fault", r.Result);
        Assert.Contains("did not answer", r.Message);
    }

    [Fact]
    public async Task A_driver_that_exits_or_writes_garbage_is_a_fault()
    {
        await using (var d = ProcessDriver.Start(Garbage, TimeSpan.FromSeconds(20)))
            Assert.Contains("not a reply", (await d.SendAsync(new Request { Op = "reset" })).Message);
        await using (var d = ProcessDriver.Start(Exiting, TimeSpan.FromSeconds(20)))
            Assert.Equal("fault", (await d.SendAsync(new Request { Op = "reset" })).Result);
    }

    [Fact]
    public async Task The_driver_host_answers_each_op_and_turns_an_exception_into_a_fault()
    {
        var input = new StringReader(string.Join("\n",
            """{"id":1,"op":"hello","protocol":1}""",
            """{"id":2,"op":"perform","action":"boom"}""",
            """{"id":3,"op":"observe","instance":"x"}""",
            """{"id":4,"op":"hello","protocol":9}""",
            """{"id":5,"op":"bye"}""")
            + "\n");
        var output = new StringWriter();
        await DriverHost.RunAsync(new Handler(), input, output);
        var replies = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonSerializer.Deserialize<Reply>(l, Protocol.Json)!).ToList();
        Assert.Equal([1, 2, 3, 4, 5], replies.Select(r => r.Id));
        Assert.Equal(["ok", "fault", "ok", "fault", "ok"], replies.Select(r => r.Result));
        Assert.Equal("S", replies[2].State);
        Assert.Contains("kaput", replies[1].Message);
    }

    private sealed class Handler : IDriverHandler
    {
        public Reply Hello(Request request) => new() { Result = "ok", Driver = "t" };
        public Task<Reply> ResetAsync(Request request, CancellationToken ct) => Task.FromResult(DriverHost.Ok());
        public Task<Reply> PerformAsync(Request request, CancellationToken ct) => throw new InvalidOperationException("kaput");
        public Task<Reply> ObserveAsync(Request request, CancellationToken ct) => Task.FromResult(DriverHost.Ok("S"));
        public Task ShutdownAsync() => Task.CompletedTask;
    }
}

/// <summary>A driver that says which steps the product is about to take: one the model does not have there is a failure that no scenario asks for.</summary>
public class ReadyTests
{
    private static readonly Model.Model M = Models.Load(Models.Invitation);

    /// <summary>The fake, with what it says is ready after the steps performed since the reset.</summary>
    internal sealed class Telling(IDriver inner, Func<int, List<ReadyStep>?> ready, params string[] actions) : IDriver
    {
        private int _performed;

        public int Asked { get; private set; }

        public async Task<Reply> SendAsync(Request r, CancellationToken ct = default)
        {
            if (r.Op == "ready")
            {
                Asked++;
                return new Reply { Result = "ok", Ready = ready(_performed) };
            }
            if (r.Op == "hello") return new Reply { Result = "ok", Capabilities = ["ready"], ReadyActions = [.. actions] };
            var reply = await inner.SendAsync(r, ct);
            if (r.Op == "reset") _performed = 0;
            else if (reply.Is("done")) _performed++;
            return reply;
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    private static async Task<(ScenarioResult Result, Coverage Coverage)> Run(Model.Model model, IDriver driver, string steps, RunOptions? options = null)
    {
        var coverage = new Coverage();
        var s = ScenarioParser.Parse($"Scenario: s\n{steps}", "t.feature").Scenarios.Single();
        return (await new ScenarioRunner(model, driver, options ?? new RunOptions { Ready = [] }, coverage).RunAsync(s), coverage);
    }

    private const string Accept = "  Do accept on link1 as olive\n";

    [Theory]
    [InlineData("expire", "link1", "link1 is Accepted and expire has no move from it")]
    [InlineData("expire", null, "link1 is Accepted and expire has no move from it")]
    [InlineData("explode", "link1", "Invitation has no action 'explode'")]
    [InlineData("expire", "link9", "Invitation has no instance 'link9'")]
    public async Task A_step_the_model_does_not_have_there_fails_with_the_path_to_it(string action, string? instance, string why)
    {
        foreach (var limit in new[] { 0, RunOptions.DefaultShrinkLimit })
        {
            var driver = new Telling(new ModelFake(M), n => n == 0 ? [] : [new("Invitation", action, instance)]);
            var (r, coverage) = await Run(M, driver, Accept, new RunOptions { Ready = [], ShrinkLimit = limit });
            Assert.Equal((Outcome.Failed, "extra-step"), (r.Outcome, r.Failure!.Kind));
            Assert.Contains($"which the model does not have after accept on link1 as olive: {why}", r.Failure.Message);
            Assert.Equal("accept on link1 as olive", Assert.Single(r.Failure.ShortestPath));
            // The step itself did what the model says.
            Assert.Empty(coverage.Disagreed);
        }
    }

    [Fact]
    public async Task One_that_is_ready_from_the_start_fails_at_the_reset()
    {
        var (r, _) = await Run(M, new Telling(new ModelFake(M), _ => [new("Invitation", "expire", "link2")]), Accept);
        Assert.Equal(("extra-step", 0), (r.Failure!.Kind, r.Failure.ShortestPath.Count));
        Assert.Contains("after reset", r.Failure.Message);
    }

    [Theory]
    [InlineData("link1")]
    // The driver does not know whose: one the model has it for is enough.
    [InlineData(null)]
    public async Task A_step_the_model_allows_passes_and_is_asked_for_after_the_reset_and_each_step(string? instance)
    {
        var driver = new Telling(new ModelFake(M), n => n == 0 ? [new("Invitation", "expire", instance)] : []);
        var (r, _) = await Run(M, driver, Accept);
        Assert.True(r.Outcome == Outcome.Passed, r.Failure?.Message);
        Assert.Equal(2, driver.Asked);
    }

    private const string Doors = """
        model "doors"
        actor "sky" role="weather"
        machine "Door" {
            state "Open" initial=#true
            state "Shut"
            field "by" one-of="nobody wind rain"
            instance "a"
            instance "b"
            action "shut" environment=#true {
                param "how" type="choice" one-of="wind rain" default="wind"
                move from="Open" to="Shut"
                requires "how == rain or b is Shut"
                roles "weather"
                set "by" "how"
            }
            action "hold" {
                move from="Open" to="Open"
                requires "a is Shut" waits=#true
                roles "weather"
            }
        }
        """;

    [Theory]
    [InlineData("shut", "rain", true)]
    [InlineData("shut", "wind", false)]
    [InlineData("shut", "snow", false)]
    // Not said which: the model has it for one of them.
    [InlineData("shut", null, true)]
    // The product may stand before a step it will be held at.
    [InlineData("hold", null, true)]
    public async Task What_the_driver_says_of_a_step_is_held_against_the_model(string action, string? how, bool has)
    {
        var model = Models.Load(Doors);
        var ready = new ReadyStep("Door", action, "a", how == null ? null : new() { ["how"] = how });
        var (r, _) = await Run(model, new Telling(new ModelFake(model), n => n == 0 ? [ready] : []), "  Do shut on a as sky with how=rain\n");
        Assert.True(has == (r.Outcome == Outcome.Passed), r.Failure?.Message);
        if (!has) Assert.Equal("extra-step", r.Failure!.Kind);

        // Named once in the path, though the action is bound to it too.
        (r, _) = await Run(model, new Telling(new ModelFake(model), n => n == 0 ? [] : [new("Door", "slam")]), "  Do shut on a as sky with how=rain\n");
        Assert.Equal("shut on a as sky with how=rain", Assert.Single(r.Failure!.ShortestPath));
    }

    [Fact]
    public async Task A_driver_that_cannot_say_is_never_asked_and_one_that_answers_no_list_is_at_fault()
    {
        var silent = new Telling(new ModelFake(M), _ => null);
        Assert.Equal(Outcome.Passed, (await Run(M, silent, Accept, new RunOptions())).Result.Outcome);
        Assert.Equal(0, silent.Asked);
        var (r, _) = await Run(M, silent, Accept);
        Assert.Equal((Outcome.Error, "driver-fault"), (r.Outcome, r.Failure!.Kind));
    }

    // The binder's own model has no `expire`, and the product does it all the same.
    [Fact]
    public async Task A_step_another_binder_performs_is_no_extra_step()
    {
        var binder = new BinderDef("page", "p", null, ["Invitation.accept"], ["Person", "Invitation"]);
        var options = new RunOptions { Ready = [], Binder = binder };
        Assert.Equal(Outcome.Passed, (await Run(binder.Narrow(M), new Telling(new ModelFake(M), n => n == 0 ? [new("Invitation", "expire", "link1")] : []), Accept, options)).Result.Outcome);
        Assert.Equal("extra-step", (await Run(binder.Narrow(M), new Telling(new ModelFake(M), _ => [new("Invitation", "expire", "link2")]), Accept, options)).Result.Failure!.Kind);
    }

    [Fact]
    public async Task In_a_configuration_the_parts_that_can_say_are_asked()
    {
        var file = BinderFile.Parse("""
            binder "able" driver="x" { performs "Invitation.*"; observes "Invitation"; }
            binder "plain" driver="y" { observes "Person"; }
            configuration "both" { use "able"; use "plain"; }
            binder "mute" driver="z" { performs "Invitation.*"; observes "Invitation"; }
            configuration "neither" { use "mute"; use "plain"; }
            """, "binders.kdl", M);
        ConfiguredDriver Start(string name) => new(file.Binders.Single(b => b.Name == name), M, b => b.Name == "able" ? new Telling(new ModelFake(M), _ => [new("Invitation", "expire", "link1")], "Invitation.expire") : new ModelFake(M));
        await using var both = Start("both");
        Assert.Equal(["Invitation.expire"], RunOptions.ReadyOf(await both.SendAsync(new Request { Op = "hello" }))!);
        Assert.Equal("Invitation.expire on link1", Assert.Single((await both.SendAsync(new Request { Op = "ready" })).Ready!).ToString());
        await using var neither = Start("neither");
        Assert.Null(RunOptions.ReadyOf(await neither.SendAsync(new Request { Op = "hello" })));
    }

    private sealed class Handler : IDriverHandler
    {
        public Reply Hello(Request request) => new() { Result = "ok" };
        public Task<Reply> ResetAsync(Request request, CancellationToken ct) => Task.FromResult(DriverHost.Ok());
        public Task<Reply> PerformAsync(Request request, CancellationToken ct) => Task.FromResult(DriverHost.Done());
        public Task<Reply> ObserveAsync(Request request, CancellationToken ct) => Task.FromResult(DriverHost.Ok());
        public Task ShutdownAsync() => Task.CompletedTask;
    }

    [Fact]
    public async Task A_handler_that_does_not_say_answers_unsupported()
    {
        var output = new StringWriter();
        await DriverHost.RunAsync(new Handler(), new StringReader("""{"id":1,"op":"ready"}"""), output);
        Assert.Equal("unsupported", JsonSerializer.Deserialize<Reply>(output.ToString(), Protocol.Json)!.Result);
    }
}
