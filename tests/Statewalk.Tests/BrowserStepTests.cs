using System.Text.Json.Nodes;
using Statewalk.Binders;
using Statewalk.Driver;
using Statewalk.Engine;
using Statewalk.Export;
using Statewalk.Gen;
using Statewalk.Kdl;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;

namespace Statewalk.Tests;

/// <summary>What a model says its screens support in a browser (docs/design/browser-steps.md), on samples/browser and its faults.</summary>
public class BrowserStepTests
{
    private const string BrowserFile = "browser.feature";

    private static Model.Model Sample(string name) => ModelLoader.Load(Models.Sample($"samples/browser/{name}.kdl"));

    private static bool NoPython => !OperatingSystem.IsLinux() || !TlcOwnershipTests.OnPath("python3");

    private static async Task<(IReadOnlyList<ScenarioResult> Results, Coverage Coverage)> Run(Model.Model model, IDriver driver, IEnumerable<Scenario> scenarios, bool refusals = false)
    {
        var coverage = new Coverage();
        var runner = new ScenarioRunner(model, driver, new RunOptions { Refusals = refusals }, coverage);
        var results = new List<ScenarioResult>();
        foreach (var s in scenarios) results.Add(await runner.RunAsync(s));
        return (results, coverage);
    }

    private static IEnumerable<Scenario> ScenariosOf(IEnumerable<Generator.Generated> files) => files.SelectMany(f => ScenarioParser.Parse(f.Text, f.FileName).Scenarios);

    private static async Task<IReadOnlyList<ScenarioResult>> RunSample(string name, string? fault, IEnumerable<Scenario> scenarios)
    {
        await using var driver = ProcessDriver.Start($"python3 {Models.Sample($"samples/browser/{name}_driver.py").Replace('\\', '/')} {fault}", TimeSpan.FromSeconds(30), TextWriter.Null);
        return (await Run(Sample(name), driver, scenarios, refusals: true)).Results;
    }

    /// <summary>One scenario with these lines.</summary>
    private static Scenario Lines(params string[] lines) => ScenarioParser.Parse($"Feature: f\n\nScenario: s\n{string.Concat(lines.Select(l => $"  {l}\n"))}", "f.feature").Scenarios.Single();

    [Theory]
    [InlineData("shop")]
    [InlineData("list")]
    public async Task The_correct_app_passes_all_that_is_generated(string name)
    {
        if (NoPython) return;
        Assert.All(await RunSample(name, null, ScenariosOf(Generator.Generate(Sample(name), browserPairs: true))), r => Assert.True(r.Outcome == Outcome.Passed, $"{r.Name}: {r.Failure?.Message}"));
    }

    [Theory]
    [InlineData("shop", "double", "Order.place-twice")]
    [InlineData("shop", "back", "Order.place-again-after-back")]
    [InlineData("shop", "draft", "Order.reload in Addressed")]
    [InlineData("shop", "tab", "Order.second-tab in InCart")]
    [InlineData("list", "filter", "List.reload in Shown")]
    [InlineData("list", "filter", "List.back in Shown")]
    [InlineData("list", "position", "List.reload in Shown")]
    [InlineData("list", "position", "List.back in Shown")]
    public async Task A_fault_that_only_a_browser_step_shows_is_found(string name, string fault, string by)
    {
        if (NoPython) return;
        var files = Generator.Generate(Sample(name));
        Assert.All(await RunSample(name, fault, ScenariosOf(files.Where(f => f.FileName != BrowserFile))), r => Assert.Equal(Outcome.Passed, r.Outcome));
        var found = (await RunSample(name, fault, ScenariosOf(files.Where(f => f.FileName == BrowserFile)))).Single(r => r.Name == by);
        Assert.Equal(Outcome.Failed, found.Outcome);
        Assert.Contains(by.Split(' ')[0].Split('.')[1], found.Failure!.ShortestPath[^1]);
    }

    [Fact]
    public void Each_step_is_written_once_for_what_declares_it()
    {
        var file = Generator.Generate(Sample("shop")).Single(f => f.FileName == BrowserFile);
        var names = ScenariosOf([file]).Select(s => s.Name).ToList();
        Assert.Equal(11, file.Scenarios);
        Assert.Equal(names.Distinct(), names);
        Assert.Equal(["Order.reload in InCart", "Order.reload in Addressed", "Order.reload in Ordered", "Order.second-tab in InCart", "Order.second-tab in Addressed"], names.Where(n => n.Contains("reload") || n.Contains("second-tab")));
        // The model says why `add` is not pressed twice.
        Assert.DoesNotContain(names, n => n.StartsWith("Order.add", StringComparison.Ordinal));
    }

    [Fact]
    public void The_way_to_a_step_changes_every_field_it_keeps()
    {
        var reload = Generator.Generate(Sample("list")).Single(f => f.FileName == BrowserFile).Text.Split("Scenario: ").Single(s => s.StartsWith("List.reload", StringComparison.Ordinal));
        Assert.Contains("Do filter on list as reader with by=open", reload);
        Assert.Contains("Do next on list", reload);
    }

    [Fact]
    public async Task A_state_that_states_nothing_gets_no_scenario_and_is_listed_by_check()
    {
        var steps = ScenariosOf(Generator.Generate(Sample("list"), browserPairs: true)).SelectMany(s => s.Steps.Zip(s.Steps.Skip(1))).ToList();
        Assert.Contains(steps, x => x is (ExpectStateStep { State: "Shown" }, DoStep d) && BrowserSteps.OfStates.Contains(d.Action));
        Assert.DoesNotContain(steps, x => x is (ExpectStateStep { State: "Open" }, DoStep d) && BrowserSteps.OfStates.Contains(d.Action));

        var folder = Directory.CreateTempSubdirectory("statewalk-browser-").FullName;
        try
        {
            var (exit, said) = await CliTests.Cli("check", Models.Sample("samples/browser/list.kdl"), "--out", folder, "--json");
            var browser = JsonNode.Parse(said)!["browser"]!;
            Assert.Equal(0, exit);
            Assert.Equal(["List.Open"], browser["silentStates"]!.AsArray().Select(n => n!.GetValue<string>()));
            Assert.Empty(browser["silentActions"]!.AsArray());
            Assert.Contains("List.Open", (await CliTests.Cli("check", Models.Sample("samples/browser/list.kdl"), "--out", folder)).Out);

            // "Not supported" is an answer, and a model that says nothing of a browser is not asked.
            Assert.Empty(JsonNode.Parse((await CliTests.Cli("check", Models.Sample("samples/browser/shop.kdl"), "--out", folder, "--json")).Out)!["browser"]!["silentStates"]!.AsArray());
            Assert.Null(JsonNode.Parse((await CliTests.Cli("check", Models.Sample("samples/post/post.kdl"), "--out", folder, "--json")).Out)!["browser"]);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("shop")]
    [InlineData("list")]
    public void What_expand_prints_is_a_model_that_says_the_same(string name)
    {
        var file = Models.Sample($"samples/browser/{name}.kdl");
        var printed = KdlWriter.Write(ModelLoader.Expand(file, null));
        Assert.Contains("action \"reload\" browser=\"reload\"", printed);
        Assert.Equal(printed, KdlWriter.Write(ModelLoader.ExpandText(printed, file, null)));
        Assert.Equal(FilesOf(ModelLoader.Load(file)), FilesOf(ModelLoader.Parse(printed, file)));
    }

    private static IEnumerable<(string, string)> FilesOf(Model.Model model) => Generator.Generate(model, browserPairs: true).Select(f => (f.FileName, f.Text));

    /// <summary>The sample without a word of a browser.</summary>
    private static string WithoutLayer(string name)
    {
        static KdlNode Bare(KdlNode n) => n with { Props = n.Props.Where(p => p.Key != "sends").ToDictionary(p => p.Key, p => p.Value), Children = [.. n.Children.Where(c => c.Name is not ("supports" or "unsupported")).Select(Bare)] };
        return KdlWriter.Write(KdlParser.Parse(File.ReadAllText(Models.Sample($"samples/browser/{name}.kdl")), $"{name}.kdl").Select(Bare));
    }

    [Theory]
    [InlineData("shop")]
    [InlineData("list")]
    public void All_else_that_is_written_is_as_without_a_layer(string name)
    {
        var (with, without) = (Sample(name), ModelLoader.Parse(WithoutLayer(name), $"{name}.kdl"));
        var bare = Generator.Generate(without);
        Assert.DoesNotContain(bare, f => f.FileName == BrowserFile);
        Assert.Equal(bare.Select(f => (f.FileName, f.Text)), Generator.Generate(with).Where(f => f.FileName != BrowserFile).Select(f => (f.FileName, f.Text)));
        Assert.Equal(TlaExport.Files(without), TlaExport.Files(with));
        Assert.Equal(StateSpace.Explore(without).Edges.Count, StateSpace.Explore(with).Edges.Count);
        Assert.Equal(KdlWriter.Write(ModelLoader.ExpandText(WithoutLayer(name), "m.kdl", null)), WithoutLayer(name));
    }

    /// <summary>A page with a dialog and a field that a reload may lose, and a field that decides.</summary>
    private const string Page = """
        model "page"
        actor "ann" role="r"
        machine "Form" {
            state "Blank" initial=#true
            state "Typed" { supports "reload" keeps="draft"; }
            instance "form"
            field "draft" type="int" initial=0 bound=3
            field "hint" type="int" initial=0 bound=3
            action "type" sends=#false { roles "r"; move from="Blank" to="Typed"; move from="Typed" to="Typed"; set "draft" 1; set "hint" 1; }
        }
        machine "Dialog" {
            state "Closed" initial=#true
            state "Open"
            instance "dialog"
            action "open" { roles "r"; move from="Closed" to="Open"; }
            action "confirm" { roles "r"; move from="Open" to="Closed"; }
        }
        """;

    private static async Task<ScenarioResult> OnPage(Action<ModelFake> fault, params string[] lines)
    {
        var model = ModelLoader.Parse(Page, "page.kdl");
        var fake = new ModelFake(model);
        fault(fake);
        return (await Run(model, fake, [Lines(lines)], refusals: true)).Results.Single();
    }

    [Fact]
    public async Task A_field_that_is_not_named_may_be_lost_and_one_that_is_may_not()
    {
        string[] lines = ["Do type on form as ann", "Do reload on form as ann", "Expect form is Typed", "Do open on dialog as ann", "Expect dialog is Open"];
        var lost = await OnPage(f => (f.OverrideAfter, f.OverrideData["form.hint"]) = ("reload", 0L), lines);
        Assert.True(lost.Outcome == Outcome.Passed, lost.Failure?.Message);
        var forgot = await OnPage(f => (f.OverrideAfter, f.OverrideData["form.draft"]) = ("reload", 0L), lines);
        Assert.Equal(("data-mismatch", "form.draft"), (forgot.Failure!.Kind, forgot.Failure.Mismatches.Single().Instance));
        Assert.Contains("keeps draft", forgot.Failure.Message);
    }

    /// <summary>A product whose reload closes the dialog, which the model does not say it may not.</summary>
    private sealed class ClosesDialog(Model.Model model) : IDriver
    {
        private readonly ModelFake _fake = new(model);

        public async Task<Reply> SendAsync(Request r, CancellationToken ct = default)
        {
            var reply = await _fake.SendAsync(r, ct);
            if (r.Action == "reload") await _fake.SendAsync(new Request { Op = "perform", Machine = "Dialog", Action = "confirm", Instance = "dialog", Actor = "ann", Role = "r", Args = [] }, ct);
            return reply;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData("Do open on dialog as ann", Outcome.Error)] // the model itself has no such step there, so the scenario is wrong
    [InlineData("Do confirm on dialog as ann", Outcome.NotChecked)]
    [InlineData("Expect dialog is Open", Outcome.Failed)]
    [InlineData("Do type on form as ann", Outcome.Passed)]
    public async Task After_a_step_of_a_state_the_run_goes_on_from_what_it_sees(string next, Outcome outcome)
    {
        var model = ModelLoader.Parse(Page, "page.kdl");
        var result = (await Run(model, new ClosesDialog(model), [Lines("Do type on form as ann", "Do open on dialog as ann", "Do reload on form as ann", next)])).Results.Single();
        Assert.Equal(outcome, result.Outcome);
        if (outcome is Outcome.NotChecked or Outcome.Failed) Assert.Contains("dialog is Closed, not Open", result.Failure!.Message);
    }

    [Fact]
    public void Sending_again_comes_right_after_the_action()
    {
        var model = Sample("shop");
        string[] way = ["Do add on order as buyer", "Do address on order as buyer with street=mill-lane", "Do place on order as buyer"];
        Assert.Empty(ScenarioParser.Validate(model, Lines([.. way, "Do place-again-after-back on order as buyer"])));
        Assert.Contains("right after place", Assert.Single(ScenarioParser.Validate(model, Lines([.. way, "Do reload on order as buyer", "Do place-again-after-back on order as buyer"]))));
    }

    [Fact]
    public void Nobody_refuses_a_browser_step()
    {
        Assert.Contains("nobody refuses", Assert.Single(ScenarioParser.Validate(Sample("shop"), Lines("Do reload on order as buyer", "Expect refused"))));
        Assert.Contains("does not declare reload", Assert.Single(ScenarioParser.Validate(Sample("shop"), Lines("Do reload on order as buyer"))));
    }

    [Theory]
    [InlineData("supports \"refresh\"", "", "'refresh' is no step a state can support")]
    [InlineData("supports \"reload\" keeps=\"nothing\"", "", "keeps 'nothing', which is no field")]
    [InlineData("supports \"reload\"; unsupported \"reload\"", "", "'reload' is named twice")]
    [InlineData("supports", "", "takes the names of the steps")]
    [InlineData("supports \"reload\" keep=\"n\"", "", "unknown property 'keep'")]
    [InlineData("suports \"reload\"; supports \"back\"", "", "unknown node 'suports'")]
    [InlineData("", "sends=#true { unsupported \"twice\"; move from=\"A\" to=\"B\"; }", "unless there is a reason")]
    [InlineData("", "sends=#true { unsupported \"reload\" reason=\"x\"; move from=\"A\" to=\"B\"; }", "'reload' is no step of an action that sends")]
    [InlineData("", "sends=#false { unsupported \"twice\" reason=\"x\"; move from=\"A\" to=\"B\"; }", "only an action that sends")]
    [InlineData("", "sends=#true environment=#true { move from=\"A\" to=\"B\"; }", "nobody presses it")]
    [InlineData("", "sends=\"yes\" { move from=\"A\" to=\"B\"; }", "#true or #false")]
    [InlineData("supports \"reload\"", "{ move from=\"A\" to=\"B\"; }; action \"reload\" { move from=\"B\" to=\"A\"; }", "has an action of that name")]
    public void A_declaration_that_says_nothing_sensible_is_an_error(string state, string action, string problem)
    {
        var text = $$"""
            model "m"
            actor "a" role="r"
            machine "M" {
                state "A" initial=#true { {{state}}; }
                state "B"
                instance "i"
                field "n" type="int" initial=0 bound=2
                action "go" {{(action == "" ? "{ move from=\"A\" to=\"B\"; }" : action)}}
            }
            """.Replace("{ ; }", "");
        Assert.Contains(problem, Assert.Throws<ModelException>(() => ModelLoader.Parse(text, "m.kdl")).Message);
    }

    [Fact]
    public void A_browser_step_is_no_way_out_of_a_deadlock()
    {
        var model = ModelLoader.Parse("""
            model "m"
            actor "a" role="r"
            machine "M" {
                state "A" initial=#true
                state "B" { supports "reload"; }
                instance "i"
                action "go" sends=#true { move from="A" to="B"; }
            }
            """, "m.kdl");
        Assert.Contains(ModelCheck.Of(model).Violations, v => v.Kind == "deadlock");
    }

    [Fact]
    public void A_variant_can_change_what_a_state_supports()
    {
        var text = File.ReadAllText(Models.Sample("samples/browser/list.kdl")) + """

            variant "second-tabs" expect="deadlock" { add "List.Open" { supports "second-tab" keeps="filter"; }; }
            """;
        var model = ModelLoader.Parse(text, "list.kdl", "second-tabs");
        Assert.Contains(model.BrowserSteps, a => a.Name == "second-tab" && a.Moves.Single() is { From: "Open", Keeps: ["filter"] });
    }

    [Fact]
    public void Only_a_binder_at_the_page_performs_them()
    {
        var model = Sample("shop");
        var placement = new Placement(model, BinderFile.Parse("""
            binder "api" level="api" driver="a" { performs "Order.*"; observes "Order"; }
            binder "ui" level="ui" driver="u" { performs "Order.*"; observes "Order"; }
            """, "binders.kdl", model));
        int Steps(string binder) => placement.For(placement.Binder(binder)).Count(o => o.Kind == ObligationKind.Browser);
        Assert.Equal((11, 0), (Steps("ui"), Steps("api")));
        Assert.DoesNotContain("reload", Generator.ForBinder(placement, placement.Binder("api")).Text);
        Assert.Contains("Do reload on order", Generator.ForBinder(placement, placement.Binder("ui")).Text);
    }

    [Fact]
    public void A_plan_for_a_component_leaves_them_out_and_says_so()
    {
        var model = Sample("shop");
        var files = Generator.Generate(model).Select(g => ScenarioParser.Parse(g.Text, g.FileName)).ToList();
        var left = new PlayerPlan(model, joined: true).Write(files, null)["notChecked"]!.AsArray();
        Assert.Equal(11, left.Single(n => n!["why"]!.GetValue<string>().Contains("needs a browser"))!["count"]!.GetValue<int>());
    }
}
