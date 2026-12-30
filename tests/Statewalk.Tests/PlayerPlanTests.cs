using System.Text.Json;
using System.Text.Json.Nodes;
using Statewalk.Driver;
using Statewalk.Export;
using Statewalk.Gen;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;

namespace Statewalk.Tests;

/// <summary>The plan a player runs: what it expects after each step has to be what the runner expects, since the player has no engine to ask.</summary>
public class PlayerPlanTests
{
    public static TheoryData<string> Samples => new(
        "samples/order/order.kdl", "samples/runners/runners.kdl", "samples/sign-in/sign-in.kdl", "samples/timer/timer.kdl",
        "samples/weeks/weeks.kdl", "drivers/react-hooks/sample/use-search.kdl", "tests/Statewalk.Tests/models/kept-driver.kdl");

    private static Model.Model Sample(string path) => ModelLoader.Load(Models.Sample(path));

    private static JsonObject Written(Model.Model model) => new PlayerPlan(model, joined: true).Write([.. Generator.Generate(model).Select(g => ScenarioParser.Parse(g.Text, g.FileName))]);

    private static JsonObject Written(Model.Model model, string scenarios) => new PlayerPlan(model, joined: false).Write([ScenarioParser.Parse(scenarios, "own.feature")]);

    /// <summary>A product that shows, step by step, exactly what the plan says it has to show, and takes only the requests the plan has.</summary>
    private sealed class PlannedProduct(JsonObject plan, IReadOnlyList<JsonNode> steps) : IDriver
    {
        private int _at = -1;

        public Task<Reply> SendAsync(Request r, CancellationToken ct = default)
        {
            switch (r.Op)
            {
                case "reset":
                    _at = -1;
                    break;
                case "perform" or "advance":
                    var asked = JsonSerializer.SerializeToNode(r with { Expect = null }, Protocol.Json)!.AsObject();
                    asked.Remove("id");
                    var planned = plan["requests"]![(int)steps[++_at]["do"]!]!["request"]!;
                    Assert.True(JsonNode.DeepEquals(planned, asked), $"planned {planned.ToJsonString()}, sent {asked.ToJsonString()}");
                    return Task.FromResult(new Reply { Result = "done" });
                case "observe":
                    var instances = plan["instances"]!.AsArray();
                    var i = Enumerable.Range(0, instances.Count).First(k => (string?)instances[k]!["instance"] == r.Instance);
                    var look = plan["looks"]![(int)(_at < 0 ? plan["start"]! : steps[_at]["see"]!)]![i]!;
                    return Task.FromResult(new Reply { Result = "ok", State = (string?)look["state"], Fields = look["fields"]!.AsObject().ToDictionary(f => f.Key, f => f.Value?.DeepClone()) });
            }
            return Task.FromResult(new Reply { Result = "ok" });
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static async Task<Coverage> Play(Model.Model model, JsonObject plan, IReadOnlyList<(Scenario Scenario, IReadOnlyList<JsonNode> Steps)> runs)
    {
        var coverage = new Coverage();
        foreach (var (scenario, steps) in runs)
        {
            var runner = new ScenarioRunner(model, new PlannedProduct(plan, steps), new RunOptions { Clock = true }, coverage);
            var r = await runner.RunAsync(scenario);
            Assert.True(r.Outcome == Outcome.Passed, $"{r.Name}: {r.Failure?.Message} {string.Join(", ", r.Failure?.Mismatches.Select(m => $"{m.Instance}: the runner expects {m.Expected}, the plan {m.Observed}") ?? [])}");
        }
        return coverage;
    }

    /// <summary>The planned steps as a scenario of their own, for the runner.</summary>
    private static Scenario AsScenario(JsonObject plan, string name, IEnumerable<JsonNode> steps) =>
        new(name, "walk", 1, [.. steps.Select((s, i) =>
        {
            var r = plan["requests"]![(int)s["do"]!]!["request"]!;
            return new DoStep(i + 1, (string)plan["requests"]![(int)s["do"]!]!["text"]!, (string)r["action"]!, (string)r["instance"]!, (string)r["actor"]!, r["args"]?.AsObject().ToDictionary(a => a.Key, a => (string)a.Value!) ?? []);
        })]);

    private static List<JsonNode> StepsOf(JsonNode scenario) => [.. scenario["steps"]!.AsArray().Select(s => s!)];

    /// <summary>The steps from each mount to the next, when every scenario that can goes on from the one before it.</summary>
    private static List<List<JsonNode>> Walks(JsonObject plan)
    {
        var walks = new List<List<JsonNode>>();
        foreach (var s in plan["scenarios"]!.AsArray())
        {
            if (s!["join"] is not { } join) walks.Add(StepsOf(s));
            else walks[^1].AddRange([.. join["way"]!.AsArray().Select(x => x!), .. StepsOf(s).Skip((int)join["at"]!)]);
        }
        return walks;
    }

    [Theory, MemberData(nameof(Samples))]
    public async Task Every_expected_state_is_the_one_the_runner_expects(string path)
    {
        var model = Sample(path);
        var plan = Written(model);
        var scenarios = Generator.Generate(model).SelectMany(g => ScenarioParser.Parse(g.Text, g.FileName).Scenarios).ToLookup(s => s.Name);
        var planned = plan["scenarios"]!.AsArray();
        Assert.NotEmpty(planned);
        await Play(model, plan, [.. planned.Select(p => (scenarios[(string)p!["name"]!].FirstOrDefault() ?? AsScenario(plan, (string)p["name"]!, StepsOf(p)), (IReadOnlyList<JsonNode>)StepsOf(p)))]);
    }

    [Theory, MemberData(nameof(Samples))]
    public async Task Walks_see_what_the_runner_expects_and_cover_all_that_the_scenarios_do(string path)
    {
        var model = Sample(path);
        var plan = Written(model);
        var alone = await Play(model, plan, [.. plan["scenarios"]!.AsArray().Select(s => (AsScenario(plan, (string)s!["name"]!, StepsOf(s)), (IReadOnlyList<JsonNode>)StepsOf(s)))]);
        var walks = Walks(plan);
        var walked = await Play(model, plan, [.. walks.Select((w, i) => (AsScenario(plan, $"walk {i}", w), (IReadOnlyList<JsonNode>)w))]);
        Assert.Empty(alone.Transitions.Except(walked.Transitions));
        Assert.Empty(alone.Pairs.Except(walked.Pairs));
        Assert.Empty(alone.Params.Except(walked.Params));
    }

    [Theory, MemberData(nameof(Samples))]
    public void Every_generated_scenario_is_planned_or_listed_as_not_checked(string path)
    {
        var model = Sample(path);
        var plan = Written(model);
        var planned = plan["scenarios"]!.AsArray().Count;
        var left = plan["notChecked"]!.AsArray().Sum(n => (int?)n!["count"] ?? 0);
        Assert.Equal(Generator.Generate(model).Sum(g => g.Scenarios), planned + left);
        Assert.All(plan["notChecked"]!.AsArray(), n => Assert.False(string.IsNullOrWhiteSpace((string?)n!["why"])));
    }

    [Fact]
    public void A_walk_takes_several_scenarios_on_one_mount()
    {
        var plan = Written(Models.Load(Shelf));
        Assert.True(Walks(plan).Count < plan["scenarios"]!.AsArray().Count, $"{Walks(plan).Count} walks for {plan["scenarios"]!.AsArray().Count} scenarios");
    }

    [Fact]
    public void A_walk_tries_values_together_and_goes_on_until_look_alikes_differ()
    {
        var plan = Written(Models.Load(Queue));
        string Text(JsonNode step) => (string)plan["requests"]![(int)step["do"]!]!["text"]!;
        var walks = Walks(plan).Select(w => " -> " + string.Join(" -> ", w.Select(Text)) + " -> ").ToList();
        foreach (var scenario in plan["scenarios"]!.AsArray())
        {
            // Every step into Queued, which looks like Sent, with the steps on both sides of it.
            var steps = StepsOf(scenario!).Select(Text).ToList();
            for (var k = 0; k < steps.Count; k++)
                if (steps[k].StartsWith("send", StringComparison.Ordinal))
                    Assert.Contains(walks, w => w.Contains(" -> " + string.Join(" -> ", steps.Skip(k - 1).Take(3)) + " -> ", StringComparison.Ordinal));
        }
        Assert.Contains(walks, w => w.Contains("size=9, wrap=box", StringComparison.Ordinal));
    }

    [Fact]
    public void States_that_their_fields_tell_apart_cost_no_mounts()
    {
        // The page opens once per mount. Two scenarios show something of that step: the step itself, and typing right after it.
        var scenarios = Written(Models.Load(Note))["scenarios"]!.AsArray();
        Assert.Equal([0, 1], Enumerable.Range(0, scenarios.Count).Where(i => scenarios[i]!["join"] == null));
        Assert.True(scenarios.Count > 5);
    }

    [Fact]
    public void A_joined_scenario_names_earlier_ones_that_showed_what_it_skips()
    {
        var scenarios = Written(Models.Load(Shelf))["scenarios"]!.AsArray();
        for (var i = 0; i < scenarios.Count; i++)
            if (scenarios[i]!["join"] is { } join)
            {
                Assert.All(join["needs"]!.AsArray(), n => Assert.InRange((int)n!, 0, i - 1));
                if ((int)join["at"]! > 0) Assert.NotEmpty(join["needs"]!.AsArray());
            }
    }

    [Fact]
    public void A_scenario_somebody_wrote_is_played_whole()
    {
        const string text = "Scenario: a\n  Do open on s as pat\n  Do shut on s as pat\nScenario: b\n  Do open on s as pat\n  Do shut on s as pat\n";
        Assert.All(Written(Models.Load(Shelf), text)["scenarios"]!.AsArray(), s => Assert.Null(s!["join"]));
    }

    [Fact]
    public void What_only_a_run_can_know_is_open_and_listed()
    {
        var plan = Written(Models.Load(Shelf), "Scenario: a\n  Do open on s as pat\n  Do weigh on s as pat\n  Do shut on s as pat\n");
        JsonNode Look(int step) => plan["looks"]![(int)plan["scenarios"]![0]!["steps"]![step]!["see"]!]![0]!;
        Assert.Equal(["age"], Look(0)["open"]!.AsArray().Select(f => (string)f!));
        Assert.Equal(["weight", "age"], Look(1)["open"]!.AsArray().Select(f => (string)f!));
        Assert.Null(Look(1)["fields"]!["weight"]);
        Assert.Equal("1", Look(1)["fields"]!["opened"]!.ToJsonString());
        var listed = plan["notChecked"]!.AsArray().ToDictionary(n => (string)n!["what"]!, n => (string)n!["why"]!);
        Assert.Contains("driver reports", listed["Shelf.weight"]);
        Assert.Contains("within 2", listed["Shelf.age"]);
        Assert.Contains("the rule light", listed.Keys);
        Assert.Contains("refusals and roles", listed.Keys);
    }

    [Fact]
    public void A_refusal_and_a_wait_are_never_planned()
    {
        var plan = Written(Models.Load(Shelf), "Scenario: a\n  Do open on s as pat\nScenario: b\n  Do shut on s as pat\n  Expect refused\n");
        Assert.Equal(["a"], plan["scenarios"]!.AsArray().Select(s => (string)s!["name"]!));
        Assert.Contains(plan["notChecked"]!.AsArray(), n => n!["scenarios"] is JsonArray { Count: 1 } only && (string?)only[0] == "b");
    }

    [Fact]
    public async Task The_command_writes_the_plan_and_says_what_it_leaves_out()
    {
        var dir = Directory.CreateTempSubdirectory("swplan-").FullName;
        try
        {
            var file = Path.Combine(dir, "plan.json");
            var (exit, text) = await CliTests.Cli("plan", Models.Sample("samples/order/order.kdl"), "--out", file, "--json");
            Assert.Equal(0, exit);
            var said = JsonNode.Parse(text)!;
            var plan = JsonNode.Parse(File.ReadAllText(file))!;
            Assert.Equal(PlayerPlan.Schema, (string?)plan["schema"]);
            Assert.Equal((int)said["scenarios"]!, plan["scenarios"]!.AsArray().Count);
            Assert.True(JsonNode.DeepEquals(said["notChecked"], plan["notChecked"]));
            Assert.Contains(plan["notChecked"]!.AsArray(), n => ((string)n!["what"]!).StartsWith("the levels", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>The player reads what a binding shows by itself; drivers/react-hooks/test/values.test.ts holds it to the same table.</summary>
    [Fact]
    public void Values_are_read_as_the_table_the_player_is_tested_with_says()
    {
        var table = JsonNode.Parse(File.ReadAllText(Models.Sample("drivers/react-hooks/test/values.json")))!.AsArray();
        Assert.NotEmpty(table);
        foreach (var row in table)
        {
            var read = Values.ToJson(Values.FromJson((string)row![0]!, row[1]));
            Assert.True(row[2]?.ToJsonString() == read?.ToJsonString(), $"{row.ToJsonString()} was read as {read?.ToJsonString() ?? "null"}");
        }
    }

    /// <summary>A parcel is sent, and looks the same whether it left or waits: only what comes next tells.</summary>
    private const string Queue = """
        model "queue"
        actor "pat" role="person"
        machine "Parcel" {
            state "New" initial=#true terminal=#true
            state "Packed" terminal=#true
            state "Sent" terminal=#true
            state "Queued" observe-as="Sent" terminal=#true
            instance "p"
            action "pack" { move from="New" to="Packed"; roles "person"; }
            action "unpack" { move from="Packed" to="New"; roles "person"; }
            action "send" {
                move from="Packed" to="Queued"
                move from="New" to="Queued"
                roles "person"
                param "size" type="int" min=1 max=9 default=1
                param "wrap" one-of="none box" default="none"
            }
            action "leave" { move from="Queued" to="Sent"; roles "person"; }
            action "drop" { move from="Queued" to="New"; roles "person"; }
            action "back" { move from="Sent" to="New"; roles "person"; }
        }
        """;

    /// <summary>A note that is a view of its text: typed and saved look alike, and the field says which it is.</summary>
    private const string Note = """
        model "note"
        actor "pat" role="person"
        machine "Page" {
            state "None" unborn=#true
            state "Open" initial=#true terminal=#true
            instance "page" initial="None"
            action "mount" creates=#true { move from="None" to="Open"; roles "person"; }
        }
        machine "Note" {
            field "typed" type="bool" initial=#false
            state "Typed" when="typed" observe-as="Unmarked"
            state "Saved" when="not typed" observe-as="Unmarked" terminal=#true
            instance "n"
            action "type" { roles "person"; requires "page is Open and not typed" bound=#true; set "typed" #true; }
            action "save" { roles "person"; requires "page is Open and typed" bound=#true; set "typed" #false; }
        }
        """;

    /// <summary>A shelf that opens and shuts, whose weight the driver reports and whose age is compared within a tolerance.</summary>
    private const string Shelf = """
        model "shelf"
        actor "pat" role="person"
        machine "Shelf" {
            state "Shut" initial=#true terminal=#true
            state "Open"
            field "opened" type="int" initial=0
            field "weight" type="int" initial=0
            field "age" type="int" initial=0 tolerance=2
            instance "s"
            action "open" { move from="Shut" to="Open"; roles "person"; set "opened" 1; }
            action "shut" { move from="Open" to="Shut"; roles "person"; }
            action "turn" { move from="Open" to="Open"; roles "person"; }
            action "weigh" {
                move from="Open" to="Open"
                roles "person"
                report "grams" type="int" min=0 max=5 default=1
                set "weight" "reported.grams"
            }
            invariant "light" "weight <= 5"
        }
        """;
}
