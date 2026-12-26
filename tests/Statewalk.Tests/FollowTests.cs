using Statewalk.Binders;
using Statewalk.Contract;
using Statewalk.Engine;
using Statewalk.Export;
using Statewalk.Gen;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;
using Statewalk.Tlc;
using Statewalk.Traces;

namespace Statewalk.Tests;

/// <summary>An action that nobody performs (follows=#true): taken in the same step as whatever makes its guard true.</summary>
public class FollowTests
{
    private const string Locks = """
        model "handover"
        actor "app" role="writer"

        machine "Row" {
            state "Free" initial=#true
            state "Locked"
            instance "row"
            field "writes" type="int" bound=4
        }
        machine "Tx" {
            state "Open" initial=#true
            state "Waiting"
            state "Wrote"
            state "Done" terminal=#true
            instance "t1"
            instance "t2"
            field "saw" type="int"
            action "write" {
                move from="Open" to="Wrote"
                requires "row is Free" waits=#true
                effect instance="row" from="Free" to="Locked"
            }
            action "write-behind" {
                move from="Open" to="Waiting"
                requires "row is Locked" bound=#true
            }
            action "resume" follows=#true {
                move from="Waiting" to="Wrote"
                requires "row is Free"
                effect instance="row" from="Free" to="Locked"
                set "saw" "row.writes"
            }
            action "commit" {
                move from="Wrote" to="Done"
                effect instance="row" from="Locked" to="Free"
                add "row.writes" 1
            }
        }
        invariant "one-writer" "count(Tx, Wrote) <= 1"
        invariant "nobody-waits-for-nothing" "row is Free => count(Tx, Waiting) == 0"

        """;

    private const string LostWakeUp = """variant "lost-wake-up" expect="deadlock" { remove "Tx.resume"; }""";

    private const string Handover = """
        Scenario: t2 goes on
          Do write on t1 as app
          Do write-behind on t2 as app
          Do commit on t1 as app
          Expect t2 is Wrote
        """;

    private static readonly Model.Model M = Models.Load(Locks);

    private static string Problems(string text) => Assert.Throws<ModelException>(() => Models.Load(text)).Message;

    private static async Task<(IReadOnlyList<ScenarioResult> Results, Coverage Coverage, ModelFake Fake)> Run(string scenarios, Action<ModelFake>? defect = null)
    {
        var fake = new ModelFake(M);
        defect?.Invoke(fake);
        var coverage = new Coverage();
        var runner = new ScenarioRunner(M, fake, new RunOptions(), coverage);
        var results = new List<ScenarioResult>();
        foreach (var s in ScenarioParser.Parse(scenarios).Scenarios) results.Add(await runner.RunAsync(s));
        return (results, coverage, fake);
    }

    [Fact]
    public void The_step_ends_where_nothing_follows_any_more()
    {
        var space = StateSpace.Explore(M);
        Assert.Empty(space.Violations);
        Assert.Empty(space.UnreachableMoves());
        Assert.DoesNotContain(space.Edges, e => e.Step.Action.Follows);
        Assert.DoesNotContain(space.States, w => Semantics.Following(M, w).Any());

        var before = new World(["Locked", "Wrote", "Waiting"]);
        var commit = M.Action("commit")!;
        Assert.Equal(["commit on t1", "resume on t2"], Semantics.Take(M, before, commit, "t1").Select(t => t.Step.ToString()));
        Assert.Equal(new World(["Locked", "Done", "Wrote"]), Semantics.Apply(M, before, commit, "t1"));
        // It reads what the commit wrote, not what was there before the step.
        var data = DataSemantics.Apply(M, before, M.InitialData, commit, "t1", null, null);
        Assert.Equal((1L, 1L), (data[M.SlotOf("row", "writes")], data[M.SlotOf("t2", "saw")]));
        Assert.Empty(DataSpace.Explore(M).Violations);
    }

    [Fact]
    public async Task Every_transition_is_shown_by_the_step_it_follows()
    {
        var files = Generator.Generate(M);
        Assert.DoesNotContain(files, f => f.Text.Contains("Do resume"));
        Assert.Contains("""
            Scenario: resume t2: Waiting -> Wrote, follows commit t1: Wrote -> Done
              Do write on t1 as app
              Expect t1 is Wrote
              Do write-behind on t2 as app
              Expect t2 is Waiting
              Do commit on t1 as app
              Expect t1 is Done
              Expect t2 is Wrote
            """.ReplaceLineEndings("\n"), files.Single(f => f.FileName == "transitions.feature").Text.ReplaceLineEndings("\n"));

        var coverage = new Coverage();
        var fake = new ModelFake(M);
        var runner = new ScenarioRunner(M, fake, new RunOptions(), coverage);
        foreach (var f in files)
        foreach (var s in ScenarioParser.Parse(f.Text).Scenarios)
        {
            Assert.Empty(ScenarioParser.Validate(M, s));
            Assert.Equal(Outcome.Passed, (await runner.RunAsync(s)).Outcome);
        }
        var space = StateSpace.Explore(M);
        var (transitions, pairs, refusals) = Coverage.Targets(space);
        Assert.Equal(8, transitions.Count);
        Assert.Contains($"transitions 8/8, transition pairs {pairs.Count}/{pairs.Count}, refusals {refusals.Count}/{refusals.Count}", coverage.Summary(space));
        Assert.DoesNotContain(fake.Requests, r => r.Action == "resume");
    }

    [Fact]
    public async Task A_waiter_that_nobody_wakes_fails_and_the_message_names_what_should_have_followed()
    {
        var (results, coverage, _) = await Run(Handover, f => f.LoseFollows = true);
        var failure = Assert.Single(results).Failure!;
        Assert.Equal("state-mismatch", failure.Kind);
        Assert.Contains("after commit on t1 as app, which resume on t2 follows", failure.Message);
        Assert.Contains(failure.Mismatches, m => m is { Instance: "t2", Expected: "Wrote", Observed: "Waiting" });
        Assert.Contains("transition resume t2: Waiting -> Wrote", coverage.Disagreed);

        var (good, held, fake) = await Run(Handover);
        Assert.Equal(Outcome.Passed, Assert.Single(good).Outcome);
        Assert.Contains("transition resume t2: Waiting -> Wrote", held.Held);
        Assert.Contains("resume t2: Waiting -> Wrote", held.Judged["one-writer"]);
        Assert.Contains(fake.Requests.Last(r => r.Op == "perform").Expect!, c => c.Instance == "t2" && c.To == "Wrote");
    }

    [Fact]
    public async Task What_follows_changes_data_that_is_compared_too()
    {
        var (results, _, _) = await Run(Handover, f => f.OverrideData["t2.saw"] = 0L);
        var failure = Assert.Single(results).Failure!;
        Assert.Equal("data-mismatch", failure.Kind);
        Assert.Contains("set saw row.writes", failure.Message);
    }

    [Fact]
    public void Nobody_performs_it() => Assert.Contains("follows by itself",
        Assert.Single(ScenarioParser.Validate(M, ScenarioParser.Parse("Scenario: s\n Do write on t1 as app\n Do write-behind on t2 as app\n Do resume on t2 as app").Scenarios[0])));

    [Theory]
    [InlineData("requires \"row is Free\"\n        effect", "roles \"writer\"\n requires \"row is Free\"\n effect", "roles has no meaning")]
    [InlineData("requires \"row is Free\"\n        effect", "requires \"row is Free\" waits=#true\n effect", "waits=#true has no meaning")]
    [InlineData("requires \"row is Free\"\n        effect", "effect", "needs a requires")]
    [InlineData("follows=#true", "follows=#true environment=#true", "environment=#true has no meaning")]
    [InlineData("instance \"t2\"", "instance \"t2\" initial=\"Waiting\"", "from the start")]
    public void An_action_that_cannot_follow_is_refused_at_load(string old, string with, string problem)
    {
        var text = Locks.ReplaceLineEndings("\n");
        Assert.Contains(old, text);
        Assert.Contains(problem, Problems(text.Replace(old, with)));
    }

    [Fact]
    public void A_model_that_does_not_say_who_goes_first_is_reported()
    {
        var three = Models.Load(Locks.Replace("instance \"t2\"", "instance \"t2\"\n instance \"t3\""));
        var v = Assert.Single(DataSpace.Explore(three).Violations);
        Assert.Equal(Semantics.Ambiguous, v.Kind);
        Assert.Equal("commit on t1", v.Path[^1].ToString());

        // t2 before t3 whenever both wait: the model says it, and the report is gone.
        var ordered = Models.Load(Locks.Replace("instance \"t2\"", "instance \"t2\"\n instance \"t3\"")
            .Replace("action \"resume\" follows=#true {", "action \"resume\" follows=#true {\n requires \"self == t1 or (t1 in (Open, Wrote, Done) and (self == t2 or t2 in (Open, Wrote, Done)))\""));
        Assert.Empty(DataSpace.Explore(ordered).Violations);
        Assert.Empty(StateSpace.Explore(ordered).Violations);
    }

    private static Model.Model Button(string machines, string fields = "", string action = "") => Models.Load($$"""
        model "button"
        actor "a" role="r"
        machine "Button" {
            state "Up" initial=#true
            state "Down" terminal=#true
            instance "button"
            {{fields}}
            action "press" {
                move from="Up" to="Down"
                {{action}}
            }
        }
        {{machines}}
        """);

    [Fact]
    public void A_chain_that_never_ends_is_reported()
    {
        var m = Button("""
            machine "Lamp" {
                state "Off" initial=#true
                state "On"
                instance "lamp"
                action "blink" follows=#true { move from="Off" to="On"; move from="On" to="Off"; requires "button is Down"; }
            }
            """);
        var v = Assert.Single(StateSpace.Explore(m).Violations, v => v.Kind == Semantics.Endless);
        Assert.Equal("press on button", Assert.Single(v.Path).ToString());
    }

    [Fact]
    public void An_order_that_only_the_data_shows_is_reported()
    {
        var m = Button("""
            machine "Log" { state "Kept" initial=#true; instance "log"; field "last" type="string"; }
            machine "Bell" {
                state "Still" initial=#true
                state "Rang" terminal=#true
                instance "b1"
                instance "b2"
                action "ring" follows=#true { move from="Still" to="Rang"; requires "button is Down"; set "log.last" "$instance"; }
            }
            """);
        Assert.DoesNotContain(StateSpace.Explore(m).Violations, v => v.Kind == Semantics.Ambiguous);
        Assert.Equal(Semantics.Ambiguous, Assert.Single(DataSpace.Explore(m).Violations).Kind);
        // Both ring in one step, and where the order leaves no trace there is nothing to report.
        var silent = Button("""
            machine "Bell" {
                state "Still" initial=#true
                state "Rang" terminal=#true
                instance "b1"
                instance "b2"
                action "ring" follows=#true { move from="Still" to="Rang"; requires "button is Down"; }
            }
            """);
        var space = StateSpace.Explore(silent);
        Assert.Empty(space.Violations);
        Assert.Equal(2, space.States.Count);
    }

    [Fact]
    public async Task TLC_counts_the_same_worlds_and_finds_the_lost_wake_up()
    {
        Assert.Contains("RECURSIVE Follow(_)", TlaExport.Module(M));
        Assert.DoesNotContain("resume_t1 ==", TlaExport.Module(M));
        if (!OperatingSystem.IsLinux() || !TlcOwnershipTests.OnPath("docker")) return;
        var output = Directory.CreateTempSubdirectory("statewalk-tlc-follows-");
        try
        {
            var right = await TlcRunner.RunAsync(M, Path.Combine(output.FullName, "right"));
            Assert.True(right.Completed && right.Findings.Count == 0, right.Output);
            Assert.Equal(DataSpace.Explore(M).States.Count, right.DistinctStates);
            var lost = await TlcRunner.RunAsync(ModelLoader.Parse(Locks + LostWakeUp, "test.kdl", "lost-wake-up"), Path.Combine(output.FullName, "lost"));
            // TLC stops at the first rule that breaks: the row is free, and t2 still waits.
            Assert.Equal("Inv_nobody_waits_for_nothing", Assert.Single(lost.Findings).Rule);
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task It_is_an_obligation_of_the_binder_that_sees_all_that_changes()
    {
        const string id = "transition resume t2: Waiting -> Wrote";
        Placement Place(string binders) => new(M, BinderFile.Parse(binders, "binders.kdl", M));
        var p = Place("""binder "db" driver="d" { performs "Tx.*"; observes "Tx" "Row"; }""");
        var b = p.Binder("db");
        Assert.Equal(b, p.Obligations.Single(o => o.Obligation.Id == id).At);
        async Task<PlaceRow> Row(ModelFake driver)
        {
            var coverage = new Coverage();
            var runner = new ScenarioRunner(b.Model, driver, new RunOptions { Binder = b.Binder }, coverage);
            foreach (var s in ScenarioParser.Parse(Generator.ForBinder(p, b).Text).Scenarios) await runner.RunAsync(s);
            return PlaceReport.Rows(p, new Dictionary<string, Evidence> { ["db"] = Evidence.Of(b.Binder, "x", coverage) }).Single(r => $"{r.Kind} {r.What}" == id);
        }
        Assert.Equal(PlaceReport.Checked, (await Row(new ModelFake(M))).Status);
        Assert.Equal("the product disagreed here", (await Row(new ModelFake(M) { LoseFollows = true })).Note);

        var blind = Place("""binder "db" driver="d" { performs "Tx.*"; observes "Tx"; }""").Obligations.Single(o => o.Obligation.Id == id);
        Assert.Null(blind.At);
        Assert.StartsWith("Tx.resume follows by itself", blind.Why);
        Assert.Contains("which nobody does", Assert.Throws<ModelException>(() => Place("""binder "db" driver="d" { performs "Tx.commit" "Tx.resume"; observes "Tx"; }""")).Message);
    }

    [Fact]
    public async Task A_driver_sees_the_variant_that_loses_the_wake_up()
    {
        var model = Models.Load(Locks + LostWakeUp);
        var test = new VariantTest(model, null, null, name => ModelLoader.Parse(Locks + LostWakeUp, "test.kdl", name));
        var r = await test.RunAsync(Assert.Single(test.Cases), new ModelFake(model), new RunOptions());
        Assert.Equal(Outcome.Passed, r.Outcome);
    }

    [Fact]
    public void A_trace_shows_where_it_led_and_not_the_action()
    {
        IReadOnlyList<Trace> Parse(string sees, string last) => TraceFile.Parse(M, $$"""
            {"sees": [{{sees}}]}
            {"action": "write", "id": "t1", "actor": "app"}
            {"action": "write-behind", "id": "t2", "actor": "app"}
            {"action": "commit", "id": "t1", "actor": "app"}
            {{last}}
            """, "t.jsonl");
        TraceResult Of(string state) => new Explainer(M, 3).Explain(Assert.Single(Parse("\"Tx.*\", \"Tx\"", $$"""{"state": "{{state}}", "machine": "Tx", "id": "t2"}""")));
        Assert.Equal("explained", Of("Wrote").Outcome);
        Assert.Equal("not explained", Of("Waiting").Outcome);

        Assert.Contains("is no event", Assert.ThrowsAny<Exception>(() => Parse("\"Tx.*\"", """{"action": "resume", "id": "t2", "actor": "app"}""")).Message);
        Assert.Contains("is no event", Assert.ThrowsAny<Exception>(() => Parse("\"Tx.resume\"", "")).Message);
    }

    [Fact]
    public void The_contract_and_the_chart_say_that_nobody_performs_it()
    {
        var actions = ContractView.Json(M)["machines"]![1]!["actions"]!.AsArray();
        Assert.True(actions.Single(a => a!["name"]!.GetValue<string>() == "resume")!["follows"]!.GetValue<bool>());
        Assert.False(actions.Single(a => a!["name"]!.GetValue<string>() == "commit")!.AsObject().ContainsKey("follows"));
        Assert.Contains("resume, follows by itself", MermaidExport.Render(M));
    }

    private const string Post = """
        model "post"
        actor "a" role="r"
        machine "Order" {
            state "Draft" initial=#true
            state "Submitted"
            state "Closed" terminal=#true
            instance "order"
            action "submit" { move from="Draft" to="Submitted"; }
            action "close" { move from="Submitted" to="Closed"; }
        }
        machine "Mail" {
            state "Unsent" initial=#true
            state "Sent" terminal=#true
            instance "mail"
            action "send" follows=#true { move from="Unsent" to="Sent"; requires "order is Submitted"; }
        }
        """;

    [Fact]
    public async Task A_binder_goes_past_a_step_whose_follower_it_does_not_observe()
    {
        var m = Models.Load(Post);
        var p = new Placement(m, BinderFile.Parse("""binder "db" driver="d" { performs "Order.*"; observes "Order"; }""", "binders.kdl", m));
        var b = p.Binder("db");
        var scenarios = ScenarioParser.Parse(Generator.ForBinder(p, b).Text).Scenarios;
        Assert.NotEmpty(scenarios);
        Assert.All(scenarios, s => Assert.True(b.Takes(s), s.Name));
        var coverage = new Coverage();
        var runner = new ScenarioRunner(b.Model, new ModelFake(m), new RunOptions { Binder = b.Binder }, coverage);
        foreach (var s in scenarios) Assert.Equal(Outcome.Passed, (await runner.RunAsync(s)).Outcome);
        var rows = PlaceReport.Rows(p, new Dictionary<string, Evidence> { ["db"] = Evidence.Of(b.Binder, "x", coverage) });
        Assert.Equal(PlaceReport.Checked, rows.Single(r => r.What == "close order: Submitted -> Closed").Status);
        // It gets there, and does not see all that the step changes.
        Assert.Equal("no binder performs Order.submit and observes Mail, Order", p.Obligations.Single(o => o.Obligation.Key == "submit order: Draft -> Submitted").Why);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("add \"button.rung\" 1", true)]
    public async Task What_nothing_shows_is_not_checked(string trace, bool shown)
    {
        var m = Button($$"""
            machine "Bell" {
                state "Still" initial=#true observe-as="Bell"
                state "Rang" terminal=#true observe-as="Bell"
                instance "bell"
                action "ring" follows=#true { move from="Still" to="Rang"; requires "button is Down"; {{trace}}; }
            }
            """.Replace("; ;", ";"), "field \"rung\" type=\"int\" bound=4");
        var coverage = new Coverage();
        var r = await new ScenarioRunner(m, new ModelFake(m), new RunOptions(), coverage).RunAsync(ScenarioParser.Parse("Scenario: s\n Do press on button as a").Scenarios[0]);
        Assert.Equal(Outcome.Passed, r.Outcome);
        const string id = "transition ring bell: Still -> Rang";
        Assert.Contains("transition press button: Up -> Down", coverage.Held);
        Assert.Equal(shown, coverage.Held.Contains(id));
        if (!shown) Assert.Equal("nothing the driver shows tells whether it followed", coverage.HalfSeen[id]);
    }

    private static string Bells(int count, string op) => $$"""
        machine "Log" { state "Kept" initial=#true; instance "log"; field "last" type="string"; field "n" type="int" bound=30; }
        machine "Bell" {
            state "Still" initial=#true
            state "Rang" terminal=#true
            {{string.Join("\n", Enumerable.Range(1, count).Select(i => $"instance \"b{i}\""))}}
            action "ring" follows=#true { move from="Still" to="Rang"; requires "button is Down"; {{op}}; }
        }
        """;

    [Fact]
    public void Looking_at_every_order_ends_at_the_limit()
    {
        // Two worlds, and 2^25 ways between them.
        var m = Button(Bells(25, "add \"log.n\" 1"));
        var space = StateSpace.Explore(m, limit: 2000);
        Assert.True(space.Truncated);
        Assert.Equal(2, space.States.Count);
        Assert.True(DataSpace.Explore(m, limit: 2000).Truncated);
        // Where the first two orders already differ there is nothing more to look for.
        var v = Assert.Single(DataSpace.Explore(Button(Bells(12, "set \"log.last\" \"$instance\"")), limit: 2000).Violations);
        Assert.Equal(Semantics.Ambiguous, v.Kind);
    }

    [Fact]
    public void An_order_that_the_worlds_show_is_found_past_a_bound_of_the_data()
    {
        var text = Locks.Replace("instance \"t2\"", "instance \"t2\"\n instance \"t3\"").Replace("bound=4", "bound=0").Replace("move from=\"Open\" to=\"Waiting\"", "move from=\"Open\" to=\"Waiting\"\n add \"row.writes\" 1");
        var m = Models.Load(text);
        Assert.DoesNotContain(DataSpace.Explore(m).Violations, v => v.Kind == Semantics.Ambiguous);
        Assert.Contains(StateSpace.Explore(m).Violations, v => v.Kind == Semantics.Ambiguous);
    }

    [Fact]
    public void Of_two_effects_from_one_state_the_later_wins_in_TLA_too()
    {
        var m = Button("""
            machine "Lamp" {
                state "Off" initial=#true
                state "On"
                state "Broken"
                instance "lamp"
            }
            """, action: "effect instance=\"lamp\" from=\"Off\" to=\"On\"\n effect machine=\"Lamp\" from=\"Off\" to=\"Broken\"");
        Assert.Equal(new World(["Down", "Broken"]), Semantics.Apply(m, m.Initial, m.Action("press")!, "button"));
        var tla = TlaExport.Module(m);
        Assert.Contains("= \"Off\" -> \"Broken\"", tla);
        Assert.DoesNotContain("= \"Off\" -> \"On\"", tla);
    }

    [Theory]
    [InlineData("ui", 1, 0)]
    [InlineData("api", 0, 1)]
    public void What_follows_only_a_step_without_a_surface_has_none_either(string adapter, int noSurface, int missing)
    {
        var m = Models.Load(Post.Replace("to=\"Submitted\"; }", "to=\"Submitted\" surface=\"api\"; }"));
        var json = new Coverage { Adapter = adapter }.ToJson(StateSpace.Explore(m));
        var send = json["items"]!["transitions"]!.AsArray().Where(t => t!["action"]!.GetValue<string>() == "send").Select(t => t!["status"]!.GetValue<string>()).ToList();
        Assert.Equal((noSurface, missing), (send.Count(s => s == "no_surface"), send.Count(s => s == "missing")));
    }

    [Fact]
    public async Task Of_a_follower_taken_twice_each_move_has_to_show()
    {
        var m = Button("""
            machine "Bell" {
                state "Still" initial=#true
                state "Ready" observe-as="Ringing"
                state "Rang" terminal=#true observe-as="Ringing"
                instance "bell"
                action "ring" follows=#true { move from="Still" to="Ready"; move from="Ready" to="Rang"; requires "button is Down"; }
            }
            """);
        var coverage = new Coverage();
        await new ScenarioRunner(m, new ModelFake(m), new RunOptions(), coverage).RunAsync(ScenarioParser.Parse("Scenario: s\n Do press on button as a").Scenarios[0]);
        Assert.Contains("transition ring bell: Still -> Ready", coverage.Held);
        Assert.DoesNotContain("transition ring bell: Ready -> Rang", coverage.Held);
        Assert.Contains("transition ring bell: Ready -> Rang", coverage.HalfSeen.Keys);
    }

    [Fact]
    public void A_binder_shows_a_follower_where_its_data_changes_something()
    {
        // The first way to ring has set the flag before; only the longer one leaves it for the bell to set.
        var m = Models.Load("""
            model "flags"
            actor "a" role="r"
            machine "Button" {
                state "Up" initial=#true
                state "Set"
                state "Clear"
                state "Later"
                state "Down" terminal=#true
                instance "button"
                field "flag" type="int" bound=1
                action "raise" { move from="Up" to="Set"; set "flag" "1"; }
                action "wait" { move from="Up" to="Clear"; }
                action "go-on" { move from="Clear" to="Later"; }
                action "press" { move from="Set" to="Down"; move from="Later" to="Down"; }
            }
            machine "Bell" {
                state "Still" initial=#true observe-as="Bell"
                state "Rang" terminal=#true observe-as="Bell"
                instance "bell"
                action "ring" follows=#true { move from="Still" to="Rang"; requires "button is Down"; set "button.flag" "1"; }
            }
            """);
        var b = new Placement(m, BinderFile.Parse("""binder "db" driver="d" { performs "Button.*"; observes "Button" "Bell"; }""", "binders.kdl", m)).Binder("db");
        Assert.Equal("Later", b.Transitions["ring bell: Still -> Rang"].From[0]);
    }

    [Fact]
    public void A_parameter_of_a_step_whose_follower_is_not_observed_has_the_same_reason()
    {
        var m = Models.Load(Post.Replace("to=\"Submitted\"; }", "to=\"Submitted\"; param \"copies\" type=\"int\" min=1 max=2 default=1; }"));
        var p = new Placement(m, BinderFile.Parse("""binder "db" driver="d" { performs "Order.*"; observes "Order"; }""", "binders.kdl", m));
        Assert.All(p.Obligations.Where(o => o.Obligation.Kind == ObligationKind.Param), o => Assert.Equal("no binder performs Order.submit and observes Mail, Order", o.Why));
        Assert.Contains(p.Obligations, o => o.Obligation.Kind == ObligationKind.Param);
    }

    [Fact]
    public void Worlds_that_nothing_follows_do_not_count_as_orders()
    {
        // Five steps that nothing follows, then one that two bells follow: 7 worlds, and 3 more in between.
        var m = Models.Load("""
            model "stairs"
            actor "a" role="r"
            machine "Step" {
                state "S0" initial=#true
                state "S1"
                state "S2"
                state "S3"
                state "S4"
                state "S5"
                state "Top" terminal=#true
                instance "step"
                action "climb" { move from="S0" to="S1"; move from="S1" to="S2"; move from="S2" to="S3"; move from="S3" to="S4"; move from="S4" to="S5"; move from="S5" to="Top"; }
            }
            machine "Bell" {
                state "Still" initial=#true
                state "Rang" terminal=#true
                instance "b1"
                instance "b2"
                action "ring" follows=#true { move from="Still" to="Rang"; requires "step is Top"; }
            }
            """);
        var space = StateSpace.Explore(m, limit: 7);
        Assert.Equal(7, space.States.Count);
        Assert.False(space.Truncated);
    }
}
