using System.Text.Json.Nodes;
using Statewalk.Binders;
using Statewalk.Engine;
using Statewalk.Gen;
using Statewalk.Kdl;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;

namespace Statewalk.Tests;

/// <summary>Where each obligation goes, what a binder's run shows of it, and that nothing unshown is reported as checked.</summary>
public class BinderTests
{
    /// <summary>A claim on one box, whose reply can be lost: a fault that domain code does not have.</summary>
    private const string Claims = """
        model "claims"
        actor "ann" role="worker"
        actor "net" role="network"
        actor "eve" role="guest"

        machine "Box" {
            state "Free" initial=#true
            state "Taken"
            instance "box"
        }
        machine "Claim" {
            state "Idle" initial=#true
            state "Held"
            state "Unsure"
            state "Done" terminal=#true
            instance "c1"
            action "take" {
                move from="Idle" to="Held"
                roles "worker"
                effect instance="box" from="Free" to="Taken"
            }
            action "loseReply" environment=#true {
                move from="Held" to="Unsure"
                roles "network"
            }
            action "askAgain" {
                move from="Unsure" to="Held"
                roles "worker"
            }
            action "release" {
                move from="Held" to="Done"
                roles "worker"
                effect instance="box" from="Taken" to="Free"
            }
        }
        invariant "held-is-taken" "c1 is Held => box is Taken"
        """;

    private const string Two = """
        binder "domain" driver="d" { performs "Claim.take" "Claim.release"; observes "Claim" "Box"; }
        binder "api" driver="a" { performs "Claim.*"; observes "Claim" "Box"; }
        """;

    private static readonly Model.Model M = Models.Load(Claims);

    private static Placement Place(string binders, Model.Model? model = null) => new(model ?? M, BinderFile.Parse(binders, "binders.kdl", model ?? M));

    private static string? At(Placement p, string id) => p.Obligations.Single(o => o.Obligation.Id == id).At?.Binder.Name;

    /// <summary>Runs what is placed at the binder, or the scenarios given.</summary>
    private static async Task<(IReadOnlyList<ScenarioResult> Results, Evidence Evidence, ModelFake Fake)> Run(Placement p, string binder, Action<ModelFake>? defect = null, string? scenarios = null)
    {
        var b = p.Binder(binder);
        var fake = new ModelFake(p.Model);
        defect?.Invoke(fake);
        var coverage = new Coverage();
        var runner = new ScenarioRunner(b.Model, fake, new RunOptions { Binder = b.Binder }, coverage);
        var results = new List<ScenarioResult>();
        foreach (var s in ScenarioParser.Parse(scenarios ?? Generator.ForBinder(p, b).Text).Scenarios) results.Add(await runner.RunAsync(s));
        return (results, Evidence.Of(b.Binder, "x", coverage), fake);
    }

    private static List<PlaceRow> Rows(Placement p, params Evidence[] evidence) => [.. PlaceReport.Rows(p, evidence.ToDictionary(e => e.Binder))];

    [Fact]
    public void An_obligation_goes_to_the_first_binder_that_gets_to_it_and_a_fault_moves_what_follows_from_it()
    {
        var p = Place(Two);
        Assert.Equal("domain", At(p, "transition take c1: Idle -> Held"));
        Assert.Equal("domain", At(p, "refusal Claim.release c1@Idle by worker (state)"));
        Assert.Equal("domain", At(p, "invariant held-is-taken"));
        Assert.Equal("api", At(p, "transition loseReply c1: Held -> Unsure"));
        // Domain code performs release, but never from a world where a reply was lost.
        Assert.Equal("api", At(p, "refusal Claim.release c1@Unsure by worker (state)"));
        Assert.All(p.Obligations, o => Assert.NotNull(o.At));
        Assert.Equal(["Claim.take allowed", "Claim.release allowed"], p.Wirings.Select(w => $"{w.Action} {(w.Refused ? "refused" : "allowed")}"));
    }

    [Fact]
    public void A_place_rule_moves_what_it_matches_to_its_binder_or_a_later_one()
    {
        var p = Place(Two + "\nplace \"refusal\" reason=\"role\" at=\"api\"");
        Assert.Equal("api", At(p, "refusal Claim.take c1@Idle by guest (role)"));
        Assert.Equal("domain", At(p, "refusal Claim.release c1@Idle by worker (state)"));
    }

    [Fact]
    public async Task A_code_only_a_higher_layer_gives_is_placed_there_and_an_unseen_code_is_not_checked()
    {
        var model = Models.Load(Claims.Replace("effect instance=\"box\" from=\"Taken\" to=\"Free\"",
            "effect instance=\"box\" from=\"Taken\" to=\"Free\"\n refusal \"no-token\" reason=\"role\""));
        const string id = "refusal Claim.release c1@Held by guest (role)";
        var p = Place(Two + "\nplace \"refusal\" code=\"no-token\" at=\"api\"", model);
        Assert.Equal("api", At(p, id));
        Assert.Equal("domain", At(p, "refusal Claim.take c1@Idle by guest (role)"));
        var (_, shown, _) = await Run(p, "api", f => f.Uncoded = true);
        Assert.Equal((PlaceReport.NotChecked, "refused, but the driver could not see the code, which is to be 'no-token'"),
            Rows(p, shown).Where(r => $"{r.Kind} {r.What}" == id).Select(r => (r.Status, r.Note)).Single());
    }

    [Fact]
    public void What_nobody_can_bind_is_listed_with_the_reason()
    {
        var rows = Rows(Place("""binder "domain" driver="d" { performs "Claim.take" "Claim.release"; observes "Claim"; }"""));
        PlaceRow Row(string what) => rows.Single(r => r.What == what);
        Assert.Equal((PlaceReport.NotBindable, "no binder performs Claim.loseReply"), (Row("loseReply c1: Held -> Unsure").Status, Row("loseReply c1: Held -> Unsure").Note));
        // take also changes the box, which this binder does not see: it would show half of the result.
        Assert.Equal("no binder performs Claim.take and observes Box, Claim", Row("take c1: Idle -> Held").Note);
        Assert.Equal("no binder observes Box", Row("held-is-taken").Note!.Replace(", Claim", ""));
        Assert.DoesNotContain(rows, r => r.Status == PlaceReport.Checked);
    }

    [Fact]
    public async Task A_right_product_leaves_nothing_unchecked()
    {
        var p = Place(Two);
        var (domain, shownByDomain, fake) = await Run(p, "domain");
        var (api, shownByApi, _) = await Run(p, "api");
        Assert.All(domain.Concat(api), r => Assert.Equal(Outcome.Passed, r.Outcome));
        Assert.DoesNotContain(fake.Requests, r => r.Action is "loseReply" or "askAgain");
        Assert.All(Rows(p, shownByDomain, shownByApi), r => Assert.Equal(PlaceReport.Checked, r.Status));
        Assert.All(Rows(p, shownByDomain).Where(r => r.Binder == "api"), r => Assert.Equal((PlaceReport.NotChecked, "no run"), (r.Status, r.Note)));
    }

    [Fact]
    public async Task What_a_run_did_and_saw_fail_is_not_checked()
    {
        var p = Place(Two);
        var (results, shown, _) = await Run(p, "domain", f => f.DropEffects.Add("take"));
        Assert.Contains(results, r => r.Outcome == Outcome.Failed);
        var rows = Rows(p, shown);
        Assert.Equal((PlaceReport.NotChecked, "the product disagreed here"), rows.Where(r => r.What == "take c1: Idle -> Held").Select(r => (r.Status, r.Note)).Single());
        Assert.Equal(PlaceReport.NotChecked, rows.Single(r => r.Kind == "invariant").Status);
    }

    [Fact]
    public async Task An_invariant_is_checked_only_once_it_was_judged_after_every_transition_that_touches_it()
    {
        var p = Place(Two);
        var b = p.Binder("domain");
        var coverage = new Coverage();
        var one = ScenarioParser.Parse("Scenario: s\n  Do take on c1 as ann").Scenarios[0];
        await new ScenarioRunner(b.Model, new ModelFake(M), new RunOptions { Binder = b.Binder }, coverage).RunAsync(one);
        var row = Rows(p, Evidence.Of(b.Binder, "x", coverage)).Single(r => r.Kind == "invariant");
        Assert.Equal((PlaceReport.NotChecked, "judged after 1 of the 2 transitions that touch what it reads"), (row.Status, row.Note));
    }

    [Fact]
    public async Task Unsupported_to_a_declared_step_is_a_driver_fault_and_to_an_attempt_it_is_not_checked()
    {
        var p = Place(Two);
        var (steps, _, _) = await Run(p, "domain", f => f.Unsupported.Add("take:ann"));
        Assert.Contains(steps, r => r.Outcome == Outcome.Error && r.Failure!.Kind == "driver-fault" && r.Failure.Message.Contains("declares that it performs Claim.take"));
        var (attempts, shown, _) = await Run(p, "domain", f => f.Unsupported.Add("take:eve"));
        Assert.All(attempts, r => Assert.Equal(Outcome.Passed, r.Outcome));
        Assert.Equal("the driver answered unsupported", Rows(p, shown).Single(r => r.What == "Claim.take c1@Idle by guest (role)").Note);
    }

    [Fact]
    public async Task A_binder_is_asked_only_for_the_machines_it_observes()
    {
        var p = Place("""binder "claims" driver="d" { performs "Claim.*"; observes "Claim"; }""");
        var (results, _, fake) = await Run(p, "claims", f => f.DropEffects.Add("take"));
        Assert.NotEmpty(results);
        Assert.DoesNotContain(fake.Requests, r => r.Machine == "Box");
        // It cannot see that the box stays free, so it must not fail on it, and take is not bindable here (above).
        Assert.All(results, r => Assert.Equal(Outcome.Passed, r.Outcome));
    }

    [Fact]
    public void A_binder_that_never_gets_to_an_action_it_performs_says_so()
    {
        var p = Place(Two + "\nbinder \"ui\" driver=\"u\" { performs \"Claim.release\"; observes \"Claim\" \"Box\"; }");
        var row = Rows(p).Single(r => r.Binder == "ui" && r.What == "Claim.release allowed once");
        Assert.Equal(PlaceReport.NotBindable, row.Status);
    }

    [Theory]
    [InlineData("""binder "d" driver="x" { performs "Claim.tke"; observes "Claim"; }""", "names no action of the model")]
    [InlineData("""binder "d" driver="x" { performs "Claim.*"; observes "Clam"; }""", "is no machine of the model")]
    [InlineData("""binder "d" { performs "Claim.*"; observes "Claim"; }""", "needs a name and driver")]
    [InlineData("""binder "d" driver="x" { performs "Claim.*"; }""", "says no machine it observes")]
    [InlineData("""binder "d" driver="x" { performs "Claim.*"; observes "Claim"; }; place "refusal" reason="rle" at="d" """, "is no reason of a refusal")]
    [InlineData("""binder "d" driver="x" { performs "Claim.*"; observes "Claim"; }; place "refusal" at="api" """, "is no binder of this file")]
    [InlineData("""binder "d" driver="x" { performs "Claim.*"; observes "Claim"; }; place "refusal" code="gone" at="d" """, "names the refusal code 'gone'")]
    [InlineData("""binder "d" driver="x" { performs "Claim.*"; observes "Claim"; }; place "refusal" reason="param" at="d" """, "place \"param\" at=")]
    [InlineData("""binder "d" driver="x" { performs "Claim.*"; observes "Claim"; }; place "refusal" "role" at="d" """, "place takes one name, and has 2: 'refusal', 'role'")]
    [InlineData("""binder "d" "e" driver="x" { performs "Claim.*"; observes "Claim"; }""", "binder takes one name")]
    [InlineData("""binder "d" driver="x" { performs; observes "Claim"; }""", "performs names nothing")]
    [InlineData("""binder "d" driver="x" { performs "Claim.*" only=#true; observes "Claim"; }""", "performs takes names only")]
    [InlineData("", "declares no binder")]
    public void A_file_that_does_not_fit_the_model_is_refused(string text, string problem)
    {
        var e = Assert.Throws<ModelException>(() => BinderFile.Parse(text, "binders.kdl", M));
        Assert.Contains(problem, string.Join("\n", e.Problems));
    }

    /// <summary>A bill on a desk that exists before it: data, a parameter with a domain and a rule for each bill there is.</summary>
    private const string Bills = """
        model "bills"
        actor "ann" role="clerk"
        actor "eve" role="guest"

        machine "Desk" {
            state "Free" initial=#true
            state "Busy"
            instance "desk"
            action "occupy" {
                move from="Free" to="Busy"
                roles "clerk"
            }
            action "leave" {
                move from="Busy" to="Free"
                roles "clerk"
            }
        }
        machine "Bill" {
            state "None" unborn=#true
            state "Open" initial=#true
            state "Paid" terminal=#true
            field "total" type="int" bound=100
            instance "b1" initial="None"
            action "open" creates=#true {
                move from="None" to="Open"
                roles "clerk"
            }
            action "charge" {
                move from="Open" to="Open" {
                    add "total" "param.amount" cap=100
                }
                roles "clerk"
                param "amount" type="int" min=0 max=5 default=1 refusal="bad-amount"
                refusal "no-token" reason="role"
            }
            action "pay" {
                move from="Open" to="Paid"
                roles "clerk"
            }
            invariant "open-somewhere" "self is Open => (desk is Free or desk is Busy)"
        }
        """;

    private const string All = """binder "all" driver="d" { performs "Desk.*" "Bill.*"; observes "Desk" "Bill"; }""";

    private static Placement PlaceBills() => Place(All, Models.Load(Bills));

    private static PlaceRow Row(Placement p, string id, params Evidence[] evidence) => Rows(p, evidence).Single(r => !r.Wiring && $"{r.Kind} {r.What}" == id);

    [Fact]
    public async Task A_value_is_checked_by_a_step_that_took_it_or_by_the_refusal_of_that_very_value()
    {
        var p = PlaceBills();
        var (results, byRole, _) = await Run(p, "all", null, "Scenario: s\n  Do open on b1 as ann\n  Do charge on b1 as eve\n  Expect refused");
        Assert.Equal(Outcome.Passed, Assert.Single(results).Outcome);
        Assert.Contains("refusal Bill.charge b1@Open by guest (role)", byRole.Checked);
        Assert.DoesNotContain(byRole.Checked, id => id.StartsWith("param "));
        var (_, outside, _) = await Run(p, "all", null, "Scenario: s\n  Do open on b1 as ann\n  Do charge on b1 as ann with amount=6\n  Expect refused bad-amount");
        Assert.Equal(["param Bill.charge amount=6"], outside.Checked.Where(id => id.StartsWith("param ")));
        var (_, taken, _) = await Run(p, "all", null, "Scenario: s\n  Do open on b1 as ann\n  Do charge on b1 as ann with amount=5");
        Assert.Equal(["param Bill.charge amount=5"], taken.Checked.Where(id => id.StartsWith("param ")));
    }

    [Fact]
    public async Task A_field_the_driver_leaves_out_leaves_what_changes_it_unchecked()
    {
        var p = PlaceBills();
        var (results, shown, _) = await Run(p, "all", f => f.HideFields.Add("total"));
        Assert.All(results, r => Assert.Equal(Outcome.Passed, r.Outcome));
        foreach (var id in new[] { "transition charge b1: Open -> Open", "param Bill.charge amount=5", "param Bill.charge amount=6", "refusal Bill.charge b1@Open by guest (role)" })
            Assert.Equal((id, PlaceReport.NotChecked, "the driver left out Bill.total"), (id, Row(p, id, shown).Status, Row(p, id, shown).Note));
        // pay changes no data: leaving the field out hides nothing of it.
        Assert.Equal(PlaceReport.Checked, Row(p, "transition pay b1: Open -> Paid", shown).Status);
    }

    [Fact]
    public async Task A_code_that_a_scenario_expects_and_the_model_does_not_name_is_a_disagreement()
    {
        var p = PlaceBills();
        var (results, shown, _) = await Run(p, "all", f => f.WrongCode = "other", "Scenario: s\n  Do open on b1 as ann\n  Do charge on b1 as eve\n  Expect refused other");
        Assert.Equal(Outcome.Passed, Assert.Single(results).Outcome);
        var row = Row(p, "refusal Bill.charge b1@Open by guest (role)", shown);
        Assert.Equal((PlaceReport.NotChecked, "the product disagreed here"), (row.Status, row.Note));
    }

    [Fact]
    public async Task A_rule_of_a_machine_is_judged_only_where_one_of_it_exists()
    {
        var p = PlaceBills();
        var model = p.Model;
        var rule = model.Invariants.Single();
        Assert.False(Semantics.Judged(model, rule, model.Initial, model.InitialData));
        var (_, early, _) = await Run(p, "all", null, "Scenario: s\n  Do occupy on desk as ann\n  Do leave on desk as ann");
        Assert.Empty(early.Judged);
        // The generated steps occupy and leave the desk while there is a bill, so the rule had something to hold for.
        var (_, shown, _) = await Run(p, "all");
        Assert.Contains("occupy desk: Free -> Busy", shown.Judged["open-somewhere"]);
        Assert.All(Rows(p, shown), r => Assert.Equal(PlaceReport.Checked, r.Status));
    }

    [Fact]
    public void One_disagreement_outweighs_any_pass_at_whichever_binder_it_came()
    {
        const string id = "transition take c1: Idle -> Held";
        var p = Place(Two);
        Evidence E(string binder, HashSet<string> passed, HashSet<string> failed) => new() { Binder = binder, Digest = "x", BinderDigest = "y", Checked = passed, Failed = failed };
        Assert.Equal(PlaceReport.Checked, Row(p, id, E("domain", [id], [])).Status);
        var twoRuns = E("domain", [id], []);
        twoRuns.Add(E("domain", [], [id]));
        Assert.Equal((PlaceReport.NotChecked, "the product disagreed here"), (Row(p, id, twoRuns).Status, Row(p, id, twoRuns).Note));
        var later = Row(p, id, E("domain", [id], []), E("api", [], [id]));
        Assert.Equal((PlaceReport.NotChecked, "the product disagreed at api"), (later.Status, later.Note));
    }

    [Fact]
    public async Task What_a_binder_sees_half_of_is_neither_placed_there_nor_checked_by_its_run()
    {
        var p = Place("""binder "claims" driver="d" { performs "Claim.*"; observes "Claim"; }""");
        // A refused take has to leave the box alone, and this binder cannot tell.
        Assert.Null(At(p, "refusal Claim.take c1@Idle by guest (role)"));
        Assert.Equal("claims", At(p, "refusal Claim.askAgain c1@Idle by worker (state)"));
        var (_, shown, _) = await Run(p, "claims", null, "Scenario: s\n  Do take on c1 as eve\n  Expect refused\n  Do take on c1 as ann");
        Assert.Empty(shown.Checked);
        Assert.Equal("Box is not observed", shown.HalfSeen["transition take c1: Idle -> Held"]);
        Assert.Equal("Box is not observed", shown.HalfSeen["refusal Claim.take c1@Idle by guest (role)"]);
    }

    [Fact]
    public async Task What_lies_behind_a_move_without_a_surface_goes_to_the_next_binder()
    {
        // A person's move here: only those can declare a surface, an environment action has none anyway.
        var model = Models.Load(Claims.Replace("\"loseReply\" environment=#true", "\"loseReply\"").Replace("from=\"Held\" to=\"Unsure\"", "from=\"Held\" to=\"Unsure\" surface=\"api\""));
        var p = Place("""
            binder "ui" driver="u" adapter="ui" { performs "Claim.*"; observes "Claim" "Box"; }
            binder "api" driver="a" adapter="api" { performs "Claim.*"; observes "Claim" "Box"; }
            """, model);
        Assert.Equal("ui", At(p, "transition take c1: Idle -> Held"));
        Assert.Equal("api", At(p, "transition loseReply c1: Held -> Unsure"));
        Assert.Equal("api", At(p, "transition askAgain c1: Unsure -> Held"));
        var (results, shown, _) = await Run(p, "ui");
        Assert.All(results, r => Assert.Equal(Outcome.Passed, r.Outcome));
        Assert.All(Rows(p, shown).Where(r => r.Binder == "ui"), r => Assert.Equal(PlaceReport.Checked, r.Status));
    }

    [Fact]
    public void A_place_rule_that_decides_nothing_is_named()
    {
        Assert.Equal("place \"refusal\" reason=\"guard\" at=\"api\"", Assert.Single(Place(Two + "\nplace \"refusal\" reason=\"guard\" at=\"api\"").IdleRules).ToString());
        Assert.Empty(Place(Two + "\nplace \"refusal\" reason=\"role\" at=\"api\"").IdleRules);
    }

    [Fact]
    public void Evidence_reads_back_as_written_and_other_json_is_none()
    {
        var e = new Evidence { Binder = "api", Digest = "abc", BinderDigest = "def", Checked = ["transition a"], Failed = ["param b"], Unsupported = ["refusal c"], HalfSeen = { ["refusal d"] = "no code" }, Judged = { ["rule"] = ["a"] } };
        Assert.Equal(e.ToJson().ToJsonString(), Evidence.Read(new JsonObject { ["binder"] = e.ToJson() }.ToJsonString())!.ToJson().ToJsonString());
        Assert.All(new[] { "{}", "[]", "no json", """{"binder":{"name":"x"}}""" }, t => Assert.Null(Evidence.Read(t)));
    }
}

/// <summary>The same through the command line, against the sample's real driver process, as two binders.</summary>
[Collection("console")]
public class BinderCliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("statewalk-binders-").FullName;
    private readonly string _binders;
    private static readonly string Order = Models.Sample("samples/order/order.kdl");

    public BinderCliTests()
    {
        // The sample's own binders, with the driver of this build.
        var built = Path.Combine(Models.RepoRoot, "samples", "order", "Order.Driver", "bin", AppContext.BaseDirectory.Contains("Release") ? "Release" : "Debug", "net10.0", "Order.Driver.dll");
        _binders = Write("binders.kdl", File.ReadAllText(Models.Sample("samples/order/binders.kdl")).Replace("samples/order/Order.Driver/bin/Debug/net10.0/Order.Driver.dll", built.Replace('\\', '/')));
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Write(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static async Task<(int Exit, JsonNode Json)> Cli(params string[] args)
    {
        var (stdout, stderr) = (Console.Out, Console.Error);
        var o = new StringWriter();
        Console.SetOut(o);
        Console.SetError(new StringWriter());
        try
        {
            var exit = await Program.Main([.. args, "--json"]);
            return (exit, JsonNode.Parse(o.ToString())!);
        }
        finally
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
        }
    }

    private Task<(int Exit, JsonNode Json)> RunAs(string binder) =>
        Cli("run", Order, "--binders", _binders, "--binder", binder, "--jobs", "2", "--coverage", Path.Combine(_dir, "cov", binder + ".json"));

    [Fact]
    public async Task Two_binders_check_everything_between_them_and_place_reads_their_coverage()
    {
        var cov = Directory.CreateDirectory(Path.Combine(_dir, "cov")).FullName;
        Assert.Equal(0, (await RunAs("domain")).Exit);
        var (_, half) = await Cli("place", Order, cov, "--binders", _binders);
        Assert.Equal(0, half["counts"]!["notChecked"]!.GetValue<int>());
        Assert.Contains(half["rows"]!.AsArray(), r => r!["kind"]!.GetValue<string>() == "wiring" && r["status"]!.GetValue<string>() == "not_checked");
        Assert.Equal(0, (await RunAs("api")).Exit);
        var (exit, whole) = await Cli("place", Order, cov, "--binders", _binders);
        Assert.Equal(0, exit);
        Assert.All(whole["rows"]!.AsArray(), r => Assert.Equal("checked", r!["status"]!.GetValue<string>()));

        // Another version of the model: what was shown of the old one counts for nothing.
        var changed = Write("order.kdl", File.ReadAllText(Order).Replace("<= 2", "<= 3"));
        var (_, stale) = await Cli("place", changed, cov, "--binders", _binders);
        Assert.Equal(0, stale["counts"]!["checked"]!.GetValue<int>());
        Assert.Equal(2, stale["warnings"]!.AsArray().Count);

        // Another driver behind the same name: what the old one showed counts for nothing.
        var other = Write("other.kdl", File.ReadAllText(_binders).Replace("Order.Driver.dll api", "Order.Driver.dll api v2"));
        var (_, moved) = await Cli("place", Order, cov, "--binders", other);
        Assert.Contains("as it was declared before", Assert.Single(moved["warnings"]!.AsArray())!.GetValue<string>());
        Assert.All(moved["rows"]!.AsArray(), r => Assert.Equal(r!["binder"]!.GetValue<string>() == "domain" ? "checked" : "not_checked", r["status"]!.GetValue<string>()));
    }

    [Fact]
    public async Task A_route_left_out_is_found_by_the_wiring_alone()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "cov"));
        Environment.SetEnvironmentVariable("ORDER_BUG", "no-revise-route");
        try
        {
            Assert.Equal(0, (await RunAs("domain")).Exit);
            var (exit, api) = await RunAs("api");
            Assert.Equal(1, exit);
            Assert.Contains(api["scenarios"]!.AsArray(), s => s!["failure"]?["action"]?["action"]?.GetValue<string>() == "revise");
        }
        finally
        {
            Environment.SetEnvironmentVariable("ORDER_BUG", null);
        }
    }

    [Fact]
    public async Task An_api_that_shows_an_old_state_fails_and_its_probe_says_that_the_product_inside_is_right()
    {
        var coverage = Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, "cov")).FullName, "api.json");
        var submits = Write("s.feature", "Scenario: submits\n  Navigate o1 to Submitted\n");
        string[] run = ["run", Order, submits, "--binders", _binders, "--binder", "api", "--coverage", coverage];
        var (exit, right) = await Cli(run);
        Assert.Equal((0, 0), (exit, right["summary"]!["findings"]!.GetValue<int>()));
        Assert.NotEqual(0, right["coverage"]!["probes"]!["Order.state"]!["compared"]!.GetValue<int>());

        Environment.SetEnvironmentVariable("ORDER_BUG", "stale-view");
        try
        {
            var (failed, api) = await Cli(run);
            Assert.Equal((1, 1), (failed, api["summary"]!["findings"]!.GetValue<int>()));
            var s = Assert.Single(api["scenarios"]!.AsArray())!;
            Assert.Equal("state-mismatch", s["failure"]!["kind"]!.GetValue<string>());
            Assert.Equal("""{"kind":"probe-disagrees","what":"o1","shown":"Draft","inside":"Submitted","after":"after submit on o1 as cara"}""",
                Assert.Single(s["findings"]!.AsArray())!.ToJsonString());
        }
        finally
        {
            Environment.SetEnvironmentVariable("ORDER_BUG", null);
        }
    }

    [Fact]
    public async Task Of_named_scenarios_a_binder_runs_those_whose_steps_it_performs()
    {
        var few = Write("few.kdl", File.ReadAllText(_binders).Replace("performs \"Order.*\"", "performs \"Order.draft\" \"Order.submit\""));
        var scenarios = Write("s.feature", "Scenario: submits\n  Navigate o1 to Submitted\nScenario: approves\n  Navigate o1 to Approved\n");
        var (exit, j) = await Cli("run", Order, scenarios, "--binders", few, "--binder", "domain");
        Assert.Equal(0, exit);
        Assert.Equal("submits", Assert.Single(j["scenarios"]!.AsArray())!["name"]!.GetValue<string>());
        Assert.Equal("approves", Assert.Single(j["leftOut"]!.AsArray())!.GetValue<string>());
    }

    [Fact]
    public async Task Options_that_contradict_a_binder_exit_2()
    {
        Assert.Equal(2, (await Cli("run", Order, "--binder", "api")).Exit);
        Assert.Equal(2, (await Cli("run", Order, "--binders", _binders, "--binder", "nobody")).Exit);
        Assert.Equal(2, (await Cli("run", Order, "--binders", _binders, "--binder", "api", "--driver", "x")).Exit);
        Assert.Equal(2, (await Cli("place", Order)).Exit);
    }
}
