using Statewalk.Contract;
using Statewalk.Engine;
using Statewalk.Export;
using Statewalk.Gen;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;
using Statewalk.Tlc;

namespace Statewalk.Tests;

/// <summary>Data that decides: fields with named values, ranges and flags, guards that read them, ordered cases, states that are views.</summary>
public class CaseTests
{
    private static readonly string File = Models.Sample("samples/sign-in/sign-in.kdl");
    private static readonly Model.Model M = ModelLoader.Load(File);

    /// <summary>Two jobs and one worker: cases that move, an effect on another machine, an action that follows, and a creating one.</summary>
    private const string Jobs = """
        model "jobs"
        actor "ann" role="user"
        machine "Worker" {
            state "Idle" initial=#true
            state "Busy"
            instance "worker"
        }
        machine "Job" {
            state "Absent" unborn=#true
            state "Queued"
            state "Running"
            state "Done" terminal=#true
            instance "j1" initial="Absent"
            instance "j2" initial="Absent"
            field "tries" type="int" min=0 max=2
            field "urgent" type="bool"
            action "submit" creates=#true {
                param "size" type="int" min=1 max=2 default="1"
                param "now" type="bool" default="false"
                set "urgent" "now"
                case "size == 1 or now" { to "Queued"; }
                else { to "Queued"; set "tries" 1; }
            }
            action "start" follows=#true {
                requires "worker is Idle"
                case "self is Queued and urgent" { to "Running"; effect instance="worker" from="Idle" to="Busy"; }
                case "self is Queued" { to "Running"; effect instance="worker" from="Idle" to="Busy"; }
            }
            action "end" {
                param "ok" type="bool" default="true"
                requires "self is Running"
                effect instance="worker" from="Busy" to="Idle"
                case "ok or tries == 2" { to "Done"; }
                else { to "Queued"; add "tries" 1; }
            }
            invariant "one-runs" "count(Job, Running) <= 1"
        }
        """;

    private static string Problem(string change, string to, string? text = null)
    {
        text ??= System.IO.File.ReadAllText(File);
        Assert.Contains(change, text);
        return string.Join("\n", Assert.Throws<ModelException>(() => Models.Load(text.Replace(change, to))).Problems);
    }

    [Fact]
    public void A_state_is_what_the_fields_make_it_and_only_fields_that_are_read_count()
    {
        var space = StateSpace.Explore(M);
        Assert.Empty(space.Violations);
        Assert.Equal(["Locked", "Open", "Warned"], space.States.Select(w => w[0]).Distinct().Order());
        // Open; one and two wrong; locked by the clock; held after none, one, two or three wrong.
        Assert.Equal(8, space.States.Count);
        Assert.DoesNotContain("last", space.States[0].Describe(M));
        Assert.Equal("olive-account=Open, olive-account.wrong=0, olive-account.lock=none, olive-account.told=false", space.States[0].Describe(M));
        Assert.Empty(space.UnreachableMoves());
    }

    [Fact]
    public void The_first_case_that_holds_is_taken_for_every_value_of_what_is_asked()
    {
        var space = StateSpace.Explore(M);
        var taken = space.LocalTransitions().Select(t => t.ToString()).Where(t => t.StartsWith("sign-in", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(
        [
            "sign-in olive-account with password=right: Open -> Open (case 1)",
            "sign-in olive-account with password=right: Warned -> Open (case 1)",
            "sign-in olive-account with password=wrong: Open -> Warned (case 3)",
            "sign-in olive-account with password=wrong: Warned -> Locked (case 2)",
            "sign-in olive-account with password=wrong: Warned -> Warned (case 3)",
        ], taken);
    }

    [Fact]
    public async Task The_generated_scenarios_agree_with_the_model_and_cover_it()
    {
        foreach (var m in new[] { M, Models.Load(Jobs) })
        {
            var space = StateSpace.Explore(m);
            var coverage = new Coverage();
            var runner = new ScenarioRunner(m, new ModelFake(m), new RunOptions { Refusals = true }, coverage);
            foreach (var f in Generator.Generate(m))
            foreach (var s in ScenarioParser.Parse(f.Text, f.FileName).Scenarios)
            {
                var r = await runner.RunAsync(s);
                Assert.True(r.Outcome == Outcome.Passed, $"{f.FileName}: {s.Name}: {r.Failure?.Message}");
            }
            var (t, p, refusals) = Coverage.Targets(space);
            Assert.Subset(coverage.Transitions, t.ToHashSet());
            Assert.Subset(coverage.Pairs, p.ToHashSet());
            Assert.Subset(coverage.Refusals, refusals.ToHashSet());
            Assert.Subset(coverage.Params, Coverage.ParamTargets(m).ToHashSet());
        }
    }

    [Fact]
    public async Task A_driver_may_show_the_fields_alone_and_a_field_nothing_reads_is_still_compared()
    {
        async Task<ScenarioResult> Run(ModelFake driver)
        {
            var s = ScenarioParser.Parse("""
                Feature: f
                Scenario: s
                  Do sign-in on olive-account as olive with password=wrong
                  Expect olive-account is Warned
                """, "s.feature").Scenarios[0];
            return await new ScenarioRunner(M, driver, new RunOptions(), new Coverage()).RunAsync(s);
        }
        Assert.Equal(Outcome.Passed, (await Run(new ModelFake(M) { HideStates = true })).Outcome);
        var state = await Run(new ModelFake(M) { HideStates = true, OverrideAfter = "sign-in", OverrideData = { ["olive-account.lock"] = "timed" } });
        Assert.Contains(state.Failure!.Mismatches, x => x is { Expected: "Warned", Observed: "Locked" });
        var audit = await Run(new ModelFake(M) { OverrideAfter = "sign-in", OverrideData = { ["olive-account.last"] = "right" } });
        Assert.Equal("data-mismatch", audit.Failure!.Kind);
        // Without the fields there is nothing to tell the state from.
        var blind = await Run(new ModelFake(M) { HideStates = true, HideFields = { "lock" } });
        Assert.Equal((Outcome.Error, "driver-fault"), (blind.Outcome, blind.Failure!.Kind));
    }

    [Fact]
    public void Each_variant_breaks_its_rule_and_an_added_case_is_tried_first()
    {
        foreach (var v in M.Variants)
            Assert.Contains(StateSpace.Explore(ModelLoader.Load(File, v.Name)).Violations, x => x.Rule == v.Expect[0]);
        var text = System.IO.File.ReadAllText(File) + """

            variant "back-door" expect="three-wrong-lock-it" { add "Account.sign-in" { case "wrong == 2" { add "wrong" 1; } } }
            variant "later" expect="three-wrong-lock-it" { change "Account.sign-in" "case" from="wrong >= 2" to="wrong >= 3"; }
            """;
        var first = ModelLoader.Parse(text, "test.kdl", "back-door");
        Assert.Equal("wrong == 2", first.Action("sign-in")!.Cases[0].WhenText);
        foreach (var v in new[] { "back-door", "later" })
            Assert.Contains(StateSpace.Explore(ModelLoader.Parse(text, "test.kdl", v)).Violations, x => x.Rule == "three-wrong-lock-it");
    }

    [Fact]
    public void A_world_in_no_state_in_two_or_out_of_range_is_a_fault_in_the_model()
    {
        var text = System.IO.File.ReadAllText(File);
        text = text[..text.IndexOf("variant \"never", StringComparison.Ordinal)];
        Violation One(string from, string to, string kind) => Assert.Single(StateSpace.Explore(Models.Load(text.Replace(from, to))).Violations, v => v.Kind == kind);
        Assert.Equal("Account is always in one of its states", One("wrong > 0\"", "wrong == 1\"", "view").Rule);
        Assert.Equal("Account is in one state, not in Warned and Locked", One("\"lock != none\"\n\n", "\"lock != none or wrong == 2\"\n\n", "view").Rule);
        Assert.Equal("Account.wrong stays within 0 to 3", One("add \"wrong\" 1; set \"lock\"", "add \"wrong\" 2; set \"lock\"", "range").Rule);
    }

    [Fact]
    public void A_word_that_fits_nothing_or_two_things_is_a_problem()
    {
        Assert.Contains("'timd' is no value of 'lock' (none, timed, manual)", Problem("\"lock == timed\"", "\"lock == timd\""));
        Assert.Contains("'timd' is no value of 'lock'", Problem("\"lock in (timed", "\"lock in (timd"));
        Assert.Contains("'other' is no value of 'lock'", Problem("set \"lock\" \"timed\"", "set \"lock\" \"other\""));
        Assert.Contains("'wrong' is not true or false", Problem("wrong == 3 => lock != none", "wrong => lock != none"));
Assert.Contains("'lock' is a value of 'last' and a field too", Problem("\"wrong >= 2\"", "\"last == lock\"", System.IO.File.ReadAllText(File).Replace("nothing right wrong\"", "lock right wrong\"")));
        Assert.Contains("nothing is tried after else", Problem("else { add \"wrong\" 1; }", "else { add \"wrong\" 1; }\n case \"wrong == 1\""));
        Assert.Contains("decides what happens, so every value of it is tried", Problem("param \"password\" one-of=\"right wrong\"", "param \"password\" default=\"right\""));
        Assert.Contains("needs when=", Problem("state \"Locked\" when=\"lock != none\"", "state \"Locked\""));
        Assert.Contains("starts in no one state", Problem("\"lock == none and wrong == 0\"", "\"lock == none and wrong == 1\""));
        Assert.Contains("known only after the step", Problem("requires \"lock == timed\"", "report \"at\" type=\"int\"\n requires \"reported.at == 1\""));
    }

    [Fact]
    public void The_exports_name_the_cases()
    {
        var tla = TlaExport.Module(M);
        Assert.DoesNotContain("st_olive_account", tla);
        Assert.DoesNotContain("last", tla.Split("Next ==")[0].Split("VARIABLES")[1]);
        Assert.Contains("OneState ==", tla);
        Assert.Contains("INVARIANT OneState", TlaExport.Config(M));
        Assert.Contains("Warned --> Locked", MermaidExport.Render(M));
        Assert.Contains("case wrong >= 2: add wrong 1; set lock timed; set told true", ContractView.Text(M));
    }

    [Fact]
    public async Task TLC_counts_the_same_worlds()
    {
        if (!OperatingSystem.IsLinux() || !TlcOwnershipTests.OnPath("docker")) return;
        var output = Directory.CreateTempSubdirectory("statewalk-tlc-cases-");
        try
        {
            foreach (var m in new[] { M, Models.Load(Jobs) })
            {
                var space = StateSpace.Explore(m);
                var right = await TlcRunner.RunAsync(m, Path.Combine(output.FullName, m.Name));
                Assert.True(right.Completed && right.Findings.Count == 0, right.Output);
                Assert.Equal(space.States.Count, right.DistinctStates);
            }
            var broken = await TlcRunner.RunAsync(ModelLoader.Load(File, "never-locks"), Path.Combine(output.FullName, "broken"));
            Assert.Equal("Inv_three_wrong_lock_it", Assert.Single(broken.Findings).Rule);
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }
}
