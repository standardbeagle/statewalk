using System.Text.Json.Nodes;
using System.Xml.Linq;
using Statewalk.Binders;
using Statewalk.Engine;
using Statewalk.Gen;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;

namespace Statewalk.Tests;

/// <summary>What a model that names its levels asks of each of them, and that nothing a level cannot reach is left out unsaid.</summary>
public class LevelTests
{
    /// <summary>A door whose bolt only the API can draw, and that no guest has a way to open.</summary>
    private const string Door = """
        model "door"
        levels "ui" "classes" "api"
        actor "ann" role="owner"
        actor "gus" role="guest"
        machine "Door" {
            state "Shut" initial=#true
            state "Open"
            state "Bolted"
            instance "d1"
            action "open" {
                move from="Shut" to="Open"
                roles "owner"
                param "width" type="int" min=1 max=9 default="5" refusal="too_wide"
                no-route "guest"
            }
            action "shut" { move from="Open" to="Shut"; }
            action "bolt" {
                move from="Shut" to="Bolted" surface="api"
                roles "owner"
            }
            action "unbolt" { move from="Bolted" to="Shut"; }
        }
        invariant "one-door" "count(Door, Open) <= 1"
        """;

    private const string Three = """
        binder "classes" driver="c" { performs "Door.*"; observes "Door"; }
        binder "api" driver="a" adapter="api" { performs "Door.*"; observes "Door"; }
        binder "ui" driver="u" adapter="ui" { performs "Door.open" "Door.shut" "Door.bolt"; observes "Door"; }
        """;

    private static readonly Model.Model M = Models.Load(Door);

    private static IReadOnlyList<string> Problems(Action parse) => Assert.Throws<ModelException>(parse).Problems;

    private static BinderFile Binders(string text, Model.Model? model = null) => BinderFile.Parse(text, "binders.kdl", model ?? M);

    private static Placement At(string level, string binders = Three)
    {
        var file = Binders(binders);
        return new Placement(M, file.GroupOf(file.Levels.Single(l => l.Level == level).Binder));
    }

    private static async Task<(IReadOnlyList<ScenarioResult> Results, Evidence Evidence)> Run(Placement p, Action<ModelFake>? defect = null)
    {
        var b = p.Binders.Single();
        var fake = new ModelFake(M);
        defect?.Invoke(fake);
        var coverage = new Coverage();
        var runner = new ScenarioRunner(b.Model, fake, new RunOptions { Binder = b.Binder, Adapter = b.Binder.Adapter }, coverage);
        var results = new List<ScenarioResult>();
        foreach (var s in ScenarioParser.Parse(Generator.ForBinder(p, b).Text).Scenarios) results.Add(await runner.RunAsync(s));
        return (results, Evidence.Of(b.Binder, "x", coverage));
    }

    [Fact]
    public void A_model_names_its_levels_and_they_are_kept_lowest_first()
    {
        Assert.Equal(["classes", "api", "ui"], M.Levels);
        Assert.Empty(Models.Load(Models.Invitation).Levels);
        Assert.Equal(["classes", "api", "ui"], ModelLoader.Parse(Door + "\nvariant \"v\" expect=\"one-door\" { remove \"Door.shut\"; }", "test.kdl", "v").Levels);
        Assert.Equal(["classes", "api", "ui"], new Pass(new Dictionary<string, string>(), 1, []).Of(M).Levels);
    }

    [Theory]
    [InlineData("levels \"classes\" \"page\"", "'page' is no level (expected classes, api, ui)")]
    [InlineData("levels \"api\" \"api\"", "'api' is named twice")]
    [InlineData("levels", "levels takes the names")]
    [InlineData("levels \"api\"\nlevels \"ui\"", "names its levels already in line 2")]
    public void Levels_that_are_not_right_are_named(string levels, string problem) =>
        Assert.Contains(Problems(() => Models.Load(Door.Replace("levels \"ui\" \"classes\" \"api\"", levels))), p => p.Contains(problem));

    [Fact]
    public void A_concept_model_has_no_levels() =>
        Assert.Contains("a concept model is of no application", Assert.Single(Problems(() => Models.Load(Door.Replace("model \"door\"", "model \"door\" kind=\"concept\"")))));

    [Fact]
    public void A_level_without_a_binder_is_an_error_that_names_the_level() =>
        Assert.Contains("the model has to run at level 'ui', and no binder is at it", Assert.Single(Problems(() => Binders(Three[..Three.IndexOf("binder \"ui\"", StringComparison.Ordinal)]))));

    [Fact]
    public void A_binder_is_at_the_level_it_names_before_the_one_it_is_called_like()
    {
        var file = Binders(Three + "\nbinder \"browser\" driver=\"b\" level=\"ui\" { performs \"Door.*\"; observes \"Door\"; }");
        Assert.Equal(["classes", "api", "browser"], file.Levels.Select(l => l.Binder.Name));
        Assert.Equal(["ui"], file.BesideTheLevels.Select(b => b.Name));
        // Several binders are one level as a configuration, and its parts are not left over.
        var joined = Binders(Three + "\nconfiguration \"whole\" level=\"api\" { use \"api\" \"Door.bolt\"; use \"classes\"; }");
        Assert.Equal(["classes", "whole", "ui"], joined.Levels.Select(l => l.Binder.Name));
        Assert.Empty(joined.BesideTheLevels);
    }

    [Theory]
    [InlineData("binder \"x\" driver=\"x\" level=\"page\" { performs \"Door.*\"; observes \"Door\"; }", "'page' is no level")]
    [InlineData("binder \"x\" driver=\"x\" level=\"ui\" { performs \"Door.*\"; observes \"Door\"; }\nbinder \"y\" driver=\"y\" level=\"ui\" { performs \"Door.*\"; observes \"Door\"; }", "level 'ui' has a binder already ('x')")]
    [InlineData("place \"refusal\" at=\"api\"", "nothing is placed at one")]
    public void What_contradicts_the_levels_is_an_error(string more, string problem) => Assert.Contains(problem, Assert.Single(Problems(() => Binders(Three + "\n" + more))));

    [Fact]
    public void Classes_and_api_are_asked_for_everything_and_the_ui_for_each_move_and_the_refusals()
    {
        List<string> Ids(string level) => [.. At(level).Obligations.Select(o => o.Obligation.Id)];
        var ui = Ids("ui");
        Assert.Contains("pair open d1: Shut -> Open, then shut d1: Open -> Shut", Ids("classes"));
        Assert.Contains("invariant one-door", Ids("classes"));
        Assert.Contains("param Door.open width=5", Ids("classes"));
        Assert.Equal(Ids("classes"), Ids("api"));
        Assert.Contains("transition open d1: Shut -> Open", ui);
        Assert.Contains("refusal Door.shut d1@Shut by owner (state)", ui);
        // Past its bound a value is refused, which a user sees. Another value that is accepted shows nothing new.
        Assert.Contains("param Door.open width=10", ui);
        Assert.DoesNotContain("param Door.open width=5", ui);
        Assert.DoesNotContain(ui, id => id.StartsWith("pair ") || id.StartsWith("invariant "));
    }

    [Fact]
    public async Task A_right_product_shows_all_a_level_can_reach_and_the_rest_has_its_reason()
    {
        foreach (var level in M.Levels)
        {
            var p = At(level);
            var (results, shown) = await Run(p);
            Assert.All(results, r => Assert.Equal(Outcome.Passed, r.Outcome));
            var report = LevelReport.Of(p, shown);
            Assert.Equal(LevelReport.Passed, report.Outcome);
            Assert.All(report.Rows, r => Assert.Equal(p.Binders[0].Binder.Name, r.Binder));
            var missing = report.Rows.Where(r => r.Status != PlaceReport.Checked).ToDictionary(r => r.What, r => r.Note);
            Assert.Equal("the model gives role 'guest' no route to it", missing["Door.open d1@Shut by guest (role)"]);
            if (level != "ui") Assert.Single(missing);
            else
            {
                Assert.Equal("the model gives it no surface on 'ui'", missing["bolt d1: Shut -> Bolted"]);
                Assert.Equal("no binder performs Door.unbolt", missing["unbolt d1: Bolted -> Shut"]);
            }
        }
    }

    [Fact]
    public async Task A_pair_whose_second_move_goes_wrong_is_not_checked()
    {
        var p = At("classes");
        var (_, shown) = await Run(p, f => f.RefuseAllowed.Add("unbolt"));
        const string pair = "bolt d1: Shut -> Bolted, then unbolt d1: Bolted -> Shut";
        Assert.Contains($"pair {pair}", shown.Failed);
        var report = LevelReport.Of(p, shown);
        Assert.Equal(LevelReport.Failed, report.Outcome);
        Assert.Equal("the product disagreed here", report.Rows.Single(r => r.What == pair).Note);
    }

    [Fact]
    public async Task What_the_driver_says_of_an_attempt_it_cannot_make_is_the_reason_in_the_report_and_in_the_file()
    {
        var p = At("ui");
        var (_, shown) = await Run(p, f => f.Unsupported.Add("shut:ann"));
        // Shut is allowed to anybody, so the step itself is one the binder claims to perform.
        Assert.DoesNotContain("transition shut d1: Open -> Shut", shown.Checked);
        var read = Assert.Single(Evidence.ReadAll(Evidence.OfLevels([("ui", new JsonObject { ["binder"] = shown.ToJson() })]).ToJsonString()));
        Assert.Equal("the driver answered unsupported: no surface", LevelReport.Of(p, read).Rows.Single(r => r.What == "Door.shut d1@Shut by owner (state)").Note);
    }

    [Fact]
    public void A_level_that_can_reach_nothing_does_not_pass()
    {
        var p = At("ui", Three.Replace("\"Door.open\" \"Door.shut\" \"Door.bolt\"", "\"Door.unbolt\""));
        var report = LevelReport.Of(p, Evidence.Of(p.Binders[0].Binder, "x", new Coverage()));
        Assert.Equal(LevelReport.Incomplete, report.Outcome);
        Assert.All(report.Rows, r => Assert.NotNull(r.Note));
    }

    [Fact]
    public void A_level_nobody_ran_is_incomplete_and_the_lowest_that_differs_is_named()
    {
        var none = LevelReport.Of(At("classes"), null);
        Assert.Equal((LevelReport.Incomplete, "nothing ran here"), (none.Outcome, none.Message));
        Assert.Null(LevelReport.FirstFailed([none]));
        var (right, wrong) = (none with { Outcome = LevelReport.Passed, Message = null }, none with { Level = "api", Outcome = LevelReport.Failed });
        var o = new StringWriter();
        LevelReport.WriteAll(o, [right, wrong, wrong with { Level = "ui" }]);
        Assert.Contains("the product first differs from the model at level api; it agrees at classes", o.ToString());
    }
}

/// <summary>The order sample at its three levels, through the command line and its real driver processes.</summary>
[Collection("console")]
public class LevelCliTests : IDisposable
{
    private static readonly string Order = Models.Sample("samples/order/order.kdl");
    private readonly string _dir = Directory.CreateTempSubdirectory("statewalk-levels-").FullName;
    private readonly string _binders;
    private readonly string _coverage;

    public LevelCliTests()
    {
        _binders = Write("binders.kdl", File.ReadAllText(Models.Sample("samples/order/binders.kdl")).Replace("samples/order/Order.Driver/bin/Debug/net10.0/Order.Driver.dll", Models.OrderDriver));
        _coverage = Path.Combine(_dir, "coverage.json");
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("ORDER_BUG", null);
        Directory.Delete(_dir, recursive: true);
    }

    private string Write(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static async Task<(int Exit, JsonNode Json)> Cli(params string[] args)
    {
        var (exit, text) = await CliTests.Cli([.. args, "--json"]);
        return (exit, JsonNode.Parse(text)!);
    }

    private Task<(int Exit, JsonNode Json)> RunAll(string? binders = null, params string[] more) => Cli(["run", Order, "--binders", binders ?? _binders, "--jobs", "2", "--no-confirm", "--coverage", _coverage, .. more]);

    private static string[] Outcomes(JsonNode report) => [.. report["levels"]!.AsArray().Select(l => $"{l!["level"]} {l["outcome"]}")];

    [Fact]
    public async Task One_model_runs_at_all_three_levels_and_each_says_what_ran_there()
    {
        var junit = Path.Combine(_dir, "junit.xml");
        var (exit, j) = await RunAll(null, "--junit", junit);
        Assert.Equal((0, null), (exit, j["firstFailedLevel"]));
        Assert.Equal(["classes pass", "api pass", "ui pass"], Outcomes(j));
        JsonNode Level(string name) => j["levels"]!.AsArray().Single(l => l!["level"]!.GetValue<string>() == name)!;
        foreach (var level in new[] { "classes", "api" })
            Assert.All(Level(level)["rows"]!.AsArray(), r => Assert.Equal("checked", r!["status"]!.GetValue<string>()));
        Assert.Contains(Level("api")["rows"]!.AsArray(), r => r!["kind"]!.GetValue<string>() == "pair");
        var ui = Level("ui")["rows"]!.AsArray();
        Assert.All(ui.Where(r => r!["kind"]!.GetValue<string>() == "transition"), r => Assert.Equal("checked", r!["status"]!.GetValue<string>()));
        Assert.Contains(ui, r => r!["obligation"]!.GetValue<string>() == "Order.cancel o1@Submitted by customer (state)" && r["status"]!.GetValue<string>() == "checked");
        Assert.All(ui.Where(r => r!["status"]!.GetValue<string>() != "checked"), r => Assert.StartsWith("the driver answered unsupported: the page shows a ", r!["note"]!.GetValue<string>()));
        Assert.Equal(["classes", "api", "ui"], j["scenarios"]!.AsArray().Select(s => s!["level"]!.GetValue<string>()).Distinct());
        Assert.Equal(["classes", "api", "ui"], XDocument.Load(junit).Descendants("property").Where(p => p.Attribute("name")!.Value == "level").Select(p => p.Attribute("value")!.Value));

        // The one file of the run is all that place needs.
        var (placed, table) = await Cli("place", Order, _coverage, "--binders", _binders);
        Assert.Equal(0, placed);
        Assert.Equal(Outcomes(j), Outcomes(table));
    }

    [Theory]
    [InlineData("cancel-submitted", "classes", "classes fail", "api fail", "ui fail")]
    [InlineData("no-revise-route", "api", "classes pass", "api fail", "ui fail")]
    [InlineData("stale-view", "api", "classes pass", "api fail", "ui fail")]
    [InlineData("stale-page", "ui", "classes pass", "api pass", "ui fail")]
    public async Task A_fault_in_one_level_is_reported_at_that_level(string bug, string level, params string[] outcomes)
    {
        Environment.SetEnvironmentVariable("ORDER_BUG", bug);
        var (exit, j) = await RunAll();
        Assert.Equal(1, exit);
        Assert.Equal(level, j["firstFailedLevel"]!.GetValue<string>());
        Assert.Equal(outcomes, Outcomes(j));
        var (placed, table) = await Cli("place", Order, _coverage, "--binders", _binders);
        Assert.Equal((1, level), (placed, table["firstFailedLevel"]!.GetValue<string>()));
        Assert.Equal(outcomes, Outcomes(table));
    }

    [Fact]
    public async Task A_level_that_was_not_run_fails_the_report()
    {
        Assert.Equal(0, (await Cli("run", Order, "--binders", _binders, "--binder", "ui", "--coverage", _coverage)).Exit);
        var (exit, j) = await Cli("place", Order, _coverage, "--binders", _binders);
        Assert.Equal(1, exit);
        Assert.Equal(["classes incomplete", "api incomplete", "ui pass"], Outcomes(j));
    }

    [Fact]
    public async Task A_level_whose_driver_does_not_start_is_an_error_there_and_the_others_still_run()
    {
        var (exit, j) = await RunAll(Write("broken.kdl", File.ReadAllText(_binders).Replace($"dotnet {Models.OrderDriver} api", "exit 9")));
        Assert.Equal(3, exit);
        Assert.Equal(["classes pass", "api error", "ui pass"], Outcomes(j));
        Assert.Contains(j["scenarios"]!.AsArray(), s => s!["level"]!.GetValue<string>() == "api" && s["outcome"]!.GetValue<string>() == "error");
    }

    [Fact]
    public async Task Named_scenarios_run_at_every_level_and_what_they_leave_out_is_no_gap()
    {
        var (exit, j) = await Cli("run", Order, Write("s.feature", "Scenario: submits\n  Navigate o1 to Submitted\n"), "--binders", _binders);
        Assert.Equal(0, exit);
        Assert.Equal(3, j["summary"]!["passed"]!.GetValue<int>());
        Assert.Contains(j["levels"]![0]!["rows"]!.AsArray(), r => r!["note"]?.GetValue<string>() == "no run did it");
    }

    [Fact]
    public async Task Gen_writes_and_serve_offers_the_scenarios_of_every_level()
    {
        Assert.Equal(0, (await CliTests.Cli("gen", Order, "--binders", _binders, "--out", _dir)).Exit);
        Assert.All(new[] { "classes", "api", "ui" }, l => Assert.True(File.Exists(Path.Combine(_dir, $"binder-{l}.feature"))));
        foreach (var level in new[] { "classes", "ui" })
            Assert.Equal(0, (await CliTests.Cli("serve", Order, "--binders", _binders, "--only", $"order@{level}/binder-{level}/submit o1: Draft -> Submitted")).Exit);
    }

    [Fact]
    public async Task Without_levels_a_binder_has_to_be_named()
    {
        var plain = Write("plain.kdl", Models.OrderWithoutLevels);
        Assert.Equal(2, (await Cli("run", plain, "--binders", _binders)).Exit);
        // With levels, a file that lacks one is refused before anything runs, whichever binder was asked for.
        var two = Write("two.kdl", File.ReadAllText(_binders).Replace("binder \"ui\"", "binder \"page\""));
        var (exit, j) = await Cli("run", Order, "--binders", two, "--binder", "api");
        Assert.Equal(2, exit);
        Assert.Contains("level 'ui'", Assert.Single(j["problems"]!.AsArray())!.GetValue<string>());
    }

    [Fact]
    public async Task Check_and_contract_name_the_levels()
    {
        var (_, check) = await Cli("check", Order, "--out", _dir);
        var (_, contract) = await Cli("contract", Order);
        Assert.All(new[] { check, contract }, j => Assert.Equal("""["classes","api","ui"]""", j["levels"]!.ToJsonString()));
        Assert.Contains("levels it has to run at: classes, api, ui", (await CliTests.Cli("check", Order, "--out", _dir)).Out);
    }
}
