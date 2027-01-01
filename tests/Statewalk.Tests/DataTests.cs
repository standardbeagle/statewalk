using System.Text.Json.Nodes;
using Statewalk.Contract;
using Statewalk.Driver;
using Statewalk.Engine;
using Statewalk.Export;
using Statewalk.Gen;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;

namespace Statewalk.Tests;

/// <summary>A timer whose entries carry minutes and notes, with parameter domains, refusal codes, controls and a role with no route.</summary>
public static class Timer
{
    public const string Text = """
        model "timer"
        actor "olive" role="owner"
        actor "vic" role="viewer"

        machine "Entry" {
            state "Absent" unborn=#true observe="no row in the Day view"
            state "Running" observe="the row shows the Running badge"
            state "Stopped" initial=#true observe="the row shows its duration"
            field "minutes" type="minutes" tolerance=1 bound=100 observe="the row's duration, H:MM"
            field "notes" type="string" observe="the row's notes"
            instance "e1" initial="Absent"
            instance "e2" initial="Absent"

            action "start" creates=#true {
                move from="Absent" to="Running"
                roles "owner"
                no-route "viewer"
                set "notes" "$instance"
                effect machine="Entry" from="Running" to="Stopped"
                control "Timer" "Start timer" adapter="ui"
            }
            action "track" creates=#true {
                move from="Absent" to="Stopped"
                roles "owner"
                param "duration" type="minutes" min=0 max=1440 default=30 refusal="invalid_duration"
                set "minutes" "param.duration"
                set "notes" "$instance"
            }
            action "stop" {
                move from="Running" to="Stopped" {
                    add "minutes" "param.elapsed" cap=1440
                }
                move from="Stopped" to="Stopped"
                roles "owner"
                param "elapsed" type="minutes" min=0 max=2880 default=25
                keep "notes"
            }
            action "edit" {
                move from="Stopped" to="Stopped"
                roles "owner"
                param "duration" type="minutes" min=0 max=1440 default=45 refusal="invalid_duration"
                set "minutes" "param.duration"
                refusal "entry_running" from="Running" reason="state" text="Stop the timer first, then edit"
                control "Edit" "Save"
            }

            invariant "day-cap" "minutes <= 1440"
        }

        invariant "one-timer" "count(Entry, Running) <= 1"
        """;

    public static Model.Model Load(string? text = null) => ModelLoader.Parse(text ?? Text, "timer.kdl");
}

public class DataModelTests
{
    [Fact]
    public void Reads_fields_ops_params_refusals_controls_and_no_route()
    {
        var m = Timer.Load();
        var e = m.Machine("Entry");
        Assert.Equal(["minutes", "notes"], e.Fields.Select(f => f.Name));
        Assert.Equal((1L, 100L), (e.Fields[0].Tolerance, e.Fields[0].Bound!.Value));
        Assert.Equal("the row shows the Running badge", e.State("Running").Observe);
        var stop = m.Action("stop")!;
        Assert.DoesNotContain(stop.DataOpsFrom("Stopped"), o => o.Kind != "keep");
        Assert.Equal("add minutes param.elapsed (cap 1440)", stop.DataOpsFrom("Running").First(o => o.Kind == "add").ToString());
        var edit = m.Action("edit")!;
        Assert.Equal("entry_running", edit.RefusalCodeFor("Running", "state", "owner"));
        Assert.Null(edit.RefusalCodeFor("Stopped", "role", "viewer"));
        Assert.Equal(["Edit", "Save"], edit.Controls.Single().Names);
        Assert.Equal(["viewer"], m.Action("start")!.NoRoute);
        Assert.Equal("Entry", m.Invariants.Single(i => i.Name == "day-cap").Machine);
        Assert.Equal(4, m.DataSlots.Count);
    }

    [Theory]
    [InlineData("add \"minutes\" \"param.elapsed\"", "grows without bound")]
    [InlineData("set \"minutes\" \"'text'\"", "is a string, and the field is a int")]
    [InlineData("set \"notes\" \"param.elapsed\"", "is a int, and the field is a string")]
    [InlineData("set \"colour\" \"1\"", "no field 'colour'")]
    [InlineData("set \"minutes\" \"param.nope\"", "has no param 'nope'")]
    [InlineData("set \"minutes\" \"reported.nope\"", "declares no report 'nope'")]
    [InlineData("set \"ghost.minutes\" \"1\"", "unknown instance 'ghost'")]
    [InlineData("keep \"minutes\"\n set \"minutes\" \"1\"", "both kept and changed")]
    [InlineData("requires \"reported.nope > 0\"", "known only after the step")]
    [InlineData("no-route \"owner\"", "which the action allows")]
    [InlineData("refusal \"x\" reason=\"mood\"", "has reason 'mood'")]
    [InlineData("param \"n\" type=\"int\" min=1 max=5 default=9", "outside its own domain")]
    public void Refuses_bad_data_declarations(string line, string message)
    {
        var text = $$"""
            model "m"
            actor "a" role="owner"
            machine "Entry" {
                state "S" initial=#true
                field "minutes" type="int"
                field "notes" type="string"
                instance "e1"
                action "go" {
                    move from="S" to="S"
                    roles "owner"
                    param "elapsed" type="int" min=0 max=5 default=1
                    {{line}}
                }
            }
            """;
        var e = Assert.Throws<ModelException>(() => ModelLoader.Parse(text, "m.kdl"));
        Assert.Contains(e.Problems, p => p.Contains(message));
    }

    // BeagleTerm's mailbox model wrote initial="'inbox'", mirroring a string literal in an expression; it loaded, every
    // observed value then differed by its quotes, and every scenario failed at reset.
    [Theory]
    [InlineData("field \"folder\" type=\"string\" initial=\"'inbox'\"", "initial=\"inbox\"")]
    [InlineData("field \"folder\" type=\"string\" initial=\"\\\"inbox\\\"\"", "initial=\"inbox\"")]
    [InlineData("field \"folder\" type=\"string\" initial=\"''\"", "initial=\"\"")]
    public void Refuses_a_quoted_string_field_value_naming_what_to_write(string field, string fix)
    {
        var text = $$"""
            model "m"
            actor "a" role="owner"
            machine "Box" {
                state "S" initial=#true
                {{field}}
                instance "b1"
                action "go" {
                    move from="S" to="S"
                    roles "owner"
                }
            }
            """;
        var e = Assert.Throws<ModelException>(() => ModelLoader.Parse(text, "m.kdl"));
        var problem = Assert.Single(e.Problems, p => p.Contains("field 'folder'"));
        Assert.Contains("quoted", problem);
        Assert.Contains(fix, problem);
    }

    [Fact]
    public void A_string_field_value_with_an_apostrophe_inside_loads()
    {
        var model = ModelLoader.Parse("""
            model "m"
            actor "a" role="owner"
            machine "Box" {
                state "S" initial=#true
                field "title" type="string" initial="Ann's box"
                instance "b1"
                action "go" {
                    move from="S" to="S"
                    roles "owner"
                }
            }
            """, "m.kdl");
        Assert.Equal("Ann's box", model.Machines[0].Fields[0].Initial);
    }

    [Theory]
    [InlineData("int", "42", 42L)]
    [InlineData("minutes", "1:05", 65L)]
    [InlineData("minutes", "24:00", 1440L)]
    [InlineData("minutes", "90", 90L)]
    [InlineData("minutes", "1:5", null)]
    [InlineData("int", "x", null)]
    public void Parses_typed_values(string type, string text, long? expected) =>
        Assert.Equal(expected, Values.Parse(type, text) as long?);

    [Fact]
    public void Varies_a_parameter_over_its_boundaries_and_classes()
    {
        var p = Timer.Load().Action("edit")!.Params.Single();
        Assert.Equal(["0:min:True", "45:default:True", "1440:max:True", "-1:below min:False", "1441:above max:False"],
            Params.Variants(p).Select(v => $"{v.Value}:{v.Class}:{v.InDomain}"));
        Assert.Equal([0L, 45L, 1440L], Params.CheckValues(p));
        var choice = new ParamDef("c", "choice", "a", ["a", "b"]);
        Assert.Equal(["a", "b"], Params.Variants(choice).Select(v => v.Value));
        var str = new ParamDef("s", "string", "hi", [], MinLength: 1, MaxLength: 3, Refusal: "too_long");
        Assert.Equal(["hi:True", "x:True", "xxx:True", ":False", "xxxx:False"], Params.Variants(str).Select(v => $"{v.Value}:{v.InDomain}"));
    }

    [Fact]
    public void Expressions_read_fields_strings_and_sums_and_an_unknown_read_is_not_a_break()
    {
        var m = Timer.Load();
        var world = new World(["Stopped", "Running"]);
        var data = new DataValues([30L, "e1", 1500L, "e2"]);
        IEnv Env(string? self) => new WorldEnv(m, world, data, self);
        Assert.True(ExprParser.Parse("e1.minutes + 10 == 40").Holds(Env(null)));
        Assert.True(ExprParser.Parse("notes == 'e1'").Holds(Env("e1")));
        Assert.True(ExprParser.Parse("self is Running and minutes > 1440").Holds(Env("e2")));
        Assert.Equal("e2!", ExprParser.ParseValue("$instance + '!'").Eval(Env("e2")));
        var unknown = new WorldEnv(m, world, null, "e1");
        Assert.False(ExprParser.Parse("minutes <= 1440").IsBroken(unknown));
        Assert.False(ExprParser.Parse("minutes <= 1440").Holds(unknown));
        Assert.Equal("e2", Semantics.BrokenFor(m, m.Invariants.Single(i => i.Name == "day-cap"), world, data));
        Assert.Null(Semantics.BrokenFor(m, m.Invariants.Single(i => i.Name == "day-cap"), world, null));
    }
}

public class DataSpaceTests
{
    [Fact]
    public void A_capped_add_keeps_the_day_cap_within_the_bound()
    {
        var space = DataSpace.Explore(Timer.Load());
        Assert.Empty(space.Violations);
        Assert.False(space.Truncated);
        Assert.True(space.OutOfBound > 0, "the max elapsed takes minutes past the bound, which is checked but not explored");
        Assert.Contains(space.States, n => n.Data[0] is 1440L);
    }

    [Fact]
    public void An_uncapped_add_breaks_the_day_cap_and_the_path_names_the_parameter()
    {
        var m = Timer.Load(Timer.Text.Replace("add \"minutes\" \"param.elapsed\" cap=1440", "add \"minutes\" \"param.elapsed\""));
        var space = DataSpace.Explore(m);
        var v = Assert.Single(space.Violations);
        Assert.Equal(("day-cap", "e1"), (v.Rule, v.Instance));
        Assert.Contains(v.Path, s => s.ToString().Contains("elapsed=2880"));
    }

    [Fact]
    public void The_tla_export_carries_fields_parameters_caps_and_the_bound()
    {
        var tla = TlaExport.Module(Timer.Load());
        Assert.Contains("EXTENDS Integers, Sequences", tla);
        Assert.Contains("VARIABLES st_e1, st_e2, f_e1_minutes, f_e1_notes, f_e2_minutes, f_e2_notes", tla);
        Assert.Contains("stop_e1 == \\E p_elapsed \\in {0, 25, 2880} : ", tla);
        Assert.Contains("f_e1_minutes' = CASE st_e1 = \"Running\" -> (IF (f_e1_minutes + p_elapsed) > 1440 THEN 1440 ELSE (f_e1_minutes + p_elapsed)) [] st_e1 = \"Stopped\" -> f_e1_minutes [] OTHER -> f_e1_minutes", tla);
        Assert.Contains("f_e1_notes' = \"e1\"", tla);
        Assert.Contains("InBound == f_e1_minutes =< 100 /\\ f_e2_minutes =< 100", tla);
        Assert.Contains("Done == (Settled \\/ AtCapacity \\/ ~InBound) /\\ UNCHANGED vars", tla);
        Assert.Contains("Inv_day_cap == ((st_e1 \\notin {\"Absent\"} => (f_e1_minutes =< 1440)) /\\ (st_e2 \\notin {\"Absent\"} => (f_e2_minutes =< 1440)))", tla);
        // Only parameters a data op reads are quantified: track's duration is, edit's is too, start has none.
        Assert.DoesNotContain("start_e1 == \\E", tla);
    }
}

public class DataRunnerTests
{
    private static async Task<(ScenarioResult Result, ModelFake Fake, Coverage Coverage)> Run(string text, Action<ModelFake>? defect = null, bool refusals = false, Model.Model? model = null)
    {
        model ??= Timer.Load();
        var fake = new ModelFake(model);
        defect?.Invoke(fake);
        var coverage = new Coverage();
        var runner = new ScenarioRunner(model, fake, new RunOptions { Refusals = refusals }, coverage);
        var s = ScenarioParser.Parse(text, "t.feature").Scenarios.Single();
        Assert.Empty(ScenarioParser.Validate(model, s));
        return (await runner.RunAsync(s), fake, coverage);
    }

    [Fact]
    public async Task A_faithful_product_passes_and_every_field_is_compared()
    {
        var (r, _, cov) = await Run("""
            Scenario: x
              Do start on e1 as olive
              Do stop on e1 as olive with elapsed=25
              Do track on e2 as olive with duration=90
              Do edit on e2 as olive with duration=60
            """);
        Assert.True(r.Outcome == Outcome.Passed, Reports.Text(r));
        Assert.True(cov.DataCompared["Entry.minutes"] >= 5);
        Assert.True(cov.DataCompared["Entry.notes"] >= 5);
        Assert.Contains("Entry.stop elapsed=25", cov.Params);
    }

    [Fact]
    public async Task A_stop_that_adds_the_elapsed_time_twice_is_a_data_mismatch()
    {
        var (r, _, _) = await Run("""
            Scenario: x
              Do start on e1 as olive
              Do stop on e1 as olive with elapsed=25
            """, f => f.DoubleData.Add("stop"));
        Assert.Equal(Outcome.Failed, r.Outcome);
        Assert.Equal("data-mismatch", r.Failure!.Kind);
        var mm = Assert.Single(r.Failure.Mismatches);
        Assert.Equal(("e1.minutes", "25", "50"), (mm.Instance, mm.Expected, mm.Observed));
        Assert.Contains("add minutes param.elapsed (cap 1440)", r.Failure.Message);
        Assert.Contains("stop on e1 as olive with elapsed=25", r.Failure.ShortestPath);
    }

    /// <summary>A product whose fault needs an edit on the way: from then on <paramref name="faulty"/> answers in its place where it has an answer.</summary>
    private sealed class AfterAnEdit(ModelFake inner, Func<Request, string?, Reply?> faulty, Func<Request, Reply?>? before = null) : IDriver
    {
        private bool _edited;
        private string? _last;

        public async Task<Reply> SendAsync(Request r, CancellationToken ct = default)
        {
            if (r.Op == "reset") (_edited, _last) = (false, null);
            if (r.Op == "perform") _last = $"{r.Action} {r.Instance}";
            var reply = await inner.SendAsync(r, ct);
            var instead = _edited ? faulty(r, _last) : before?.Invoke(r);
            if (r.Action == "edit" && reply.Result == "done") _edited = true;
            return instead ?? reply;
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    private static readonly string[] WithAnEdit =
        ["start on e1 as olive", "stop on e1 as olive with elapsed=40", "edit on e1 as olive with duration=60"];

    private static async Task<Failure> FailsAfterAnEdit(string last, Func<Request, string?, Reply?> faulty, Func<Request, Reply?>? before = null, bool confirm = true)
    {
        var model = Timer.Load();
        var s = ScenarioParser.Parse($"Scenario: x\n{string.Concat(WithAnEdit.Select(x => $"  Do {x}\n"))}{last}", "t.feature").Scenarios.Single();
        Assert.Empty(ScenarioParser.Validate(model, s));
        var options = new RunOptions { ShrinkLimit = 0, ConfirmRepro = confirm };
        var r = await new ScenarioRunner(model, new AfterAnEdit(new ModelFake(model), faulty, before), options, new Coverage()).RunAsync(s);
        Assert.Equal(Outcome.Failed, r.Outcome);
        return r.Failure!;
    }

    /// <summary>After an edit, a tracked entry shows as one that is running.</summary>
    private static Reply? ShowsRunning(Request r, string? last) =>
        r.Op == "observe" && r.Instance == "e2" && last == "track e2" ? new Reply { Result = "ok", State = "Running" } : null;

    [Fact]
    public async Task A_state_mismatch_the_shortest_path_does_not_show_prints_the_path_the_run_took()
    {
        const string track = "  Do track on e2 as olive with duration=90\n";
        var f = await FailsAfterAnEdit(track, ShowsRunning);
        Assert.Equal("state-mismatch", f.Kind);
        Assert.Equal([.. WithAnEdit, "track on e2 as olive with duration=90"], f.ShortestPath);
        Assert.Equal("the run took this path; not reproduced: the model's shortest path passed", f.Reproduced);

        f = await FailsAfterAnEdit(track, ShowsRunning, confirm: false);
        Assert.Equal(["track on e1 as olive", "track on e2 as olive"], f.ShortestPath);
        Assert.Null(f.Reproduced);
    }

    [Theory]
    [InlineData("refused", "not reproduced: the model's shortest path failed differently: refused-allowed at track on e1 as olive")]
    [InlineData("error", "not reproduced: the replay of the model's shortest path could not finish: ")]
    public async Task A_replay_that_ends_otherwise_prints_the_path_the_run_took_and_says_how_it_ended(string answer, string why)
    {
        var f = await FailsAfterAnEdit("  Do track on e2 as olive with duration=90\n", ShowsRunning,
            r => r.Action == "track" ? new Reply { Result = answer, Message = "no" } : null);
        Assert.Equal([.. WithAnEdit, "track on e2 as olive with duration=90"], f.ShortestPath);
        Assert.StartsWith($"the run took this path; {why}", f.Reproduced);
    }

    [Fact]
    public async Task A_step_the_product_did_not_perform_ends_the_path_the_run_took()
    {
        Reply? Track(Request r, string? _, Reply answer) => r.Action == "track" ? answer : null;

        var accepted = await FailsAfterAnEdit("  Do track on e2 as olive with duration=1441\n  Expect refused\n", (r, l) => Track(r, l, new Reply { Result = "done" }));
        Assert.Equal("accepted-forbidden", accepted.Kind);
        Assert.Equal([.. WithAnEdit, "track on e2 as olive with duration=1441 (expect refused)"], accepted.ShortestPath);
        Assert.Equal("the run took this path; not reproduced: the model allows track on e2 as olive without the values the run sent", accepted.Reproduced);

        var refused = await FailsAfterAnEdit("  Do track on e2 as olive with duration=90\n", (r, l) => Track(r, l, new Reply { Result = "refused", Code = "busy" }));
        Assert.Equal("refused-allowed", refused.Kind);
        Assert.Equal([.. WithAnEdit, "track on e2 as olive with duration=90"], refused.ShortestPath);
        Assert.Equal("the run took this path; not reproduced: the model's shortest path passed", refused.Reproduced);
    }

    [Fact]
    public async Task A_run_that_took_the_shortest_steps_prints_their_parameters()
    {
        var (r, fake, _) = await Run("""
            Scenario: x
              Do track on e1 as olive with duration=90
            """, f => f.RefuseAllowed.Add("track"));
        Assert.Equal(["track on e1 as olive with duration=90"], r.Failure!.ShortestPath);
        Assert.Equal("the run took this path", r.Failure.Reproduced);
        Assert.Equal(1, fake.Resets);
    }

    [Theory]
    [InlineData(1, Outcome.Passed)]
    [InlineData(2, Outcome.Failed)]
    public async Task An_int_field_agrees_within_its_tolerance(long noise, Outcome expected)
    {
        var (r, _, _) = await Run("""
            Scenario: x
              Do track on e1 as olive with duration=30
            """, f => f.Noise = noise);
        Assert.Equal(expected, r.Outcome);
    }

    [Fact]
    public async Task A_field_the_driver_does_not_return_is_not_checked()
    {
        var (r, _, cov) = await Run("""
            Scenario: x
              Do track on e1 as olive
            """, f =>
        {
            f.HideFields.Add("minutes");
            f.DoubleData.Add("track");
        });
        Assert.Equal(Outcome.Passed, r.Outcome);
        Assert.False(cov.DataCompared.ContainsKey("Entry.minutes"));
        Assert.True(cov.DataNotObserved["Entry.minutes"] > 0);
    }

    [Fact]
    public async Task A_refusal_that_changes_data_fails()
    {
        var (r, _, _) = await Run("""
            Scenario: x
              Do start on e1 as olive
              Do edit on e1 as olive
              Expect refused
            """, f =>
        {
            f.OverrideData["e1.notes"] = "changed";
            f.OverrideAfter = "edit";
        });
        Assert.Equal(Outcome.Failed, r.Outcome);
        Assert.Equal("refusal-changed-data", r.Failure!.Kind);
        Assert.Contains("a refusal changes no data", r.Failure.Message);
    }

    [Fact]
    public async Task The_spec_code_is_checked_on_a_refusal()
    {
        const string text = """
            Scenario: x
              Do start on e1 as olive
              Do edit on e1 as olive
              Expect refused
            """;
        var (ok, _, cov) = await Run(text);
        Assert.Equal(Outcome.Passed, ok.Outcome);
        Assert.Single(cov.CodesChecked);
        var (wrong, _, _) = await Run(text, f => f.WrongCode = "not_found");
        Assert.Equal("wrong-refusal", wrong.Failure!.Kind);
        Assert.Contains("not 'entry_running'", wrong.Failure.Message);
        var (uncoded, _, cov2) = await Run(text, f =>
        {
            f.WrongCode = "ui_refused";
            f.Uncoded = true;
        });
        Assert.Equal(Outcome.Passed, uncoded.Outcome);
        Assert.Single(cov2.CodesUnchecked);
    }

    [Fact]
    public async Task A_value_outside_a_parameter_domain_must_be_refused_with_its_code()
    {
        const string text = """
            Scenario: x
              Do track on e1 as olive with duration=1441
              Expect refused
            """;
        var (r, fake, cov) = await Run(text);
        Assert.True(r.Outcome == Outcome.Passed, Reports.Text(r));
        Assert.Equal("1441", fake.Requests.Single(q => q.Op == "perform").Args!["duration"]);
        Assert.Single(cov.CodesChecked);
        Assert.Contains("Entry.track duration=1441", cov.Params);
        var problems = ScenarioParser.Validate(Timer.Load(), ScenarioParser.Parse("Scenario: y\n  Do track on e1 as olive with duration=-1\n").Scenarios.Single());
        Assert.Contains(problems, p => p.Contains("forbids"));
    }

    [Fact]
    public async Task An_allowed_step_the_driver_cannot_perform_is_not_checked_not_an_error()
    {
        var (r, _, cov) = await Run("""
            Scenario: x
              Do start on e1 as olive
              Do edit on e1 as olive
              Expect refused
              Do stop on e1 as olive
              Do stop on e1 as olive
            """, f => f.Unsupported.Add("stop:olive"));
        Assert.Equal(Outcome.NotChecked, r.Outcome);
        Assert.Equal("unsupported", r.Failure!.Kind);
        Assert.Contains("Entry.stop@Running", cov.UnsupportedSteps);
        Assert.Equal(new FailingStep("Entry", "stop", "e1", "olive", "owner", "Running", false), r.Failure.Action);
        var junit = Reports.JUnit("timer", [r]).ToString();
        Assert.Contains("<skipped", junit);
        Assert.Contains("skipped=\"1\"", junit);
        Assert.StartsWith("NOT CHECKED", Reports.Text(r));
    }

    [Fact]
    public async Task A_role_with_no_route_is_never_sent_and_is_listed_not_checked()
    {
        var (r, fake, cov) = await Run("""
            Scenario: x
              Do start on e1 as olive
            """, refusals: true);
        Assert.True(r.Outcome == Outcome.Passed, Reports.Text(r));
        Assert.Contains(cov.NoRoute, k => k.Contains("start") && k.Contains("viewer"));
        Assert.DoesNotContain(fake.Requests, q => q.Op == "perform" && q.Action == "start" && q.Actor == "vic");
        Assert.Contains(fake.Requests, q => q.Op == "perform" && q.Action == "track" && q.Actor == "vic");
    }

    [Fact]
    public async Task A_data_invariant_is_checked_over_what_the_product_shows()
    {
        var text = Timer.Text
            .Replace("""param "elapsed" type="minutes" min=0 max=2880 default=25""", """report "elapsed" type="minutes" min=0 max=60 default=25""")
            .Replace("param.elapsed", "reported.elapsed");
        var model = Timer.Load(text);
        var (r, _, _) = await Run("""
            Scenario: x
              Do start on e1 as olive
              Do stop on e1 as olive
            """, f =>
        {
            f.OverrideData["e1.minutes"] = 2000L;
            f.OverrideAfter = "stop";
        }, model: model);
        Assert.Equal(Outcome.Failed, r.Outcome);
        Assert.Equal("invariant", r.Failure!.Kind);
        Assert.Contains("day-cap", r.Failure.Message);
        Assert.Contains("for e1", r.Failure.Message);
    }

    [Fact]
    public async Task A_reported_value_feeds_the_model()
    {
        var text = Timer.Text
            .Replace("""param "elapsed" type="minutes" min=0 max=2880 default=25""", """report "elapsed" type="minutes" min=0 max=60 default=25""")
            .Replace("param.elapsed", "reported.elapsed");
        var model = Timer.Load(text);
        const string s = """
            Scenario: x
              Do start on e1 as olive
              Do stop on e1 as olive
            """;
        var (ok, _, _) = await Run(s, f => f.Report["elapsed"] = 7, model: model);
        Assert.True(ok.Outcome == Outcome.Passed, Reports.Text(ok));
        var (bad, _, _) = await Run(s, f =>
        {
            f.Report["elapsed"] = 7;
            f.DoubleData.Add("stop");
        }, model: model);
        Assert.Equal("data-mismatch", bad.Failure!.Kind);
    }

    [Fact]
    public async Task Generated_parameter_scenarios_vary_each_domain_and_pass_a_faithful_product()
    {
        var model = Timer.Load();
        var gen = Generator.Generate(model).Single(g => g.FileName == "params.feature");
        Assert.Contains("Do edit on e1 as olive with duration=1441", gen.Text);
        Assert.Contains("Expect refused invalid_duration", gen.Text);
        Assert.Contains("Do stop on e1 as olive with elapsed=2880", gen.Text);
        Assert.DoesNotContain("elapsed=2881", gen.Text);
        var coverage = new Coverage();
        var runner = new ScenarioRunner(model, new ModelFake(model), new RunOptions(), coverage);
        foreach (var s in ScenarioParser.Parse(gen.Text, "params.feature").Scenarios)
        {
            Assert.Empty(ScenarioParser.Validate(model, s));
            var r = await runner.RunAsync(s);
            Assert.True(r.Outcome == Outcome.Passed, Reports.Text(r));
        }
        var targets = Coverage.ParamTargets(model);
        Assert.Equal(targets.Count, coverage.Params.Count(targets.Contains));
    }

    [Fact]
    public async Task Every_generated_scenario_passes_a_faithful_product_with_data()
    {
        var model = Timer.Load();
        var coverage = new Coverage();
        var runner = new ScenarioRunner(model, new ModelFake(model), new RunOptions { Refusals = true }, coverage);
        foreach (var g in Generator.Generate(model))
        foreach (var s in ScenarioParser.Parse(g.Text, g.FileName).Scenarios)
        {
            var r = await runner.RunAsync(s);
            Assert.True(r.Outcome == Outcome.Passed, Reports.Text(r));
        }
        var json = coverage.ToJson(StateSpace.Explore(model));
        Assert.Equal(json["transitions"]!["total"]!.GetValue<int>(), json["transitions"]!["covered"]!.GetValue<int>());
        Assert.True(json["refusals"]!["noRoute"]!.GetValue<int>() > 0);
        Assert.True(json["data"]!["Entry.minutes"]!["compared"]!.GetValue<int>() > 0);
        var items = json["items"]!;
        Assert.All(items["transitions"]!.AsArray(), t => Assert.Equal(("Entry", "covered"), (t!["machine"]!.GetValue<string>(), t["status"]!.GetValue<string>())));
        Assert.Contains(items["refusals"]!.AsArray(), x => x!["status"]!.GetValue<string>() == "no_route" && x["action"]!.GetValue<string>() == "start");
        Assert.Contains(items["refusals"]!.AsArray(), x => x!["code"]?.GetValue<string>() == "entry_running" && x["codeChecked"]!.GetValue<bool>());
        Assert.Equal("Entry", items["pairs"]![0]!["first"]!["machine"]!.GetValue<string>());
    }
}

public class ContractTests
{
    [Fact]
    public void The_contract_names_observations_codes_controls_and_roles_with_no_route()
    {
        var m = Timer.Load();
        var text = ContractView.Text(m);
        Assert.Contains("Running: the row shows the Running badge", text);
        Assert.Contains("refusal entry_running: from Running, reason state — \"Stop the timer first, then edit\"", text);
        Assert.Contains("control: \"Timer\" → \"Start timer\" (adapter ui)", text);
        Assert.Contains("param duration: minutes 0..1440, default 30; outside it: refused invalid_duration", text);
        Assert.Contains("roles with no route:", text);
        Assert.Contains("viewer: start", text);
        Assert.Contains("minutes (minutes, ±1, initially 0): the row's duration, H:MM", text);
        Assert.Contains("refusals: (not stated in the model)", text);

        var json = ContractView.Json(m);
        Assert.Equal("statewalk.contract/1", json["schema"]!.GetValue<string>());
        var entry = json["machines"]![0]!;
        Assert.Equal("the row shows the Running badge", entry["states"]![1]!["observe"]!.GetValue<string>());
        var edit = entry["actions"]!.AsArray().Single(a => a!["name"]!.GetValue<string>() == "edit")!;
        Assert.Equal("entry_running", edit["refusals"]![0]!["code"]!.GetValue<string>());
        Assert.Equal("viewer", entry["noRoute"]![0]!["role"]!.GetValue<string>());
        Assert.NotNull(JsonNode.Parse(json.ToJsonString()));
    }
}
