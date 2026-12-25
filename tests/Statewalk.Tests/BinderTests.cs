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

    private static async Task<(IReadOnlyList<ScenarioResult> Results, Evidence Evidence, ModelFake Fake)> Run(Placement p, string binder, Action<ModelFake>? defect = null)
    {
        var b = p.Binder(binder);
        var fake = new ModelFake(p.Model);
        defect?.Invoke(fake);
        var coverage = new Coverage();
        var runner = new ScenarioRunner(b.Model, fake, new RunOptions { Binder = b.Binder }, coverage);
        var results = new List<ScenarioResult>();
        foreach (var s in ScenarioParser.Parse(Generator.ForBinder(p, b).Text).Scenarios) results.Add(await runner.RunAsync(s));
        return (results, Evidence.Of(binder, "x", coverage), fake);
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
        Assert.Equal((PlaceReport.NotChecked, "a run failed here"), rows.Where(r => r.What == "take c1: Idle -> Held").Select(r => (r.Status, r.Note)).Single());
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
        var row = Rows(p, Evidence.Of("domain", "x", coverage)).Single(r => r.Kind == "invariant");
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
    [InlineData("", "declares no binder")]
    public void A_file_that_does_not_fit_the_model_is_refused(string text, string problem)
    {
        var e = Assert.Throws<ModelException>(() => BinderFile.Parse(text, "binders.kdl", M));
        Assert.Contains(problem, string.Join("\n", e.Problems));
    }

    [Fact]
    public void Evidence_reads_back_as_written_and_other_json_is_none()
    {
        var e = new Evidence { Binder = "api", Digest = "abc", Checked = ["transition a"], Failed = ["param b"], Unsupported = ["refusal c"], Uncoded = ["refusal d"], Judged = { ["rule"] = ["a"] } };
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
        _binders = Write("binders.kdl", File.ReadAllText(Models.Sample("samples/order/binders.kdl")).Replace("samples/order/Order.Driver/bin/Debug/net10.0/Order.Driver.dll", built));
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
