using System.Text.Json;
using System.Text.Json.Nodes;
using Statewalk.Driver;
using Statewalk.Engine;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;

namespace Statewalk.Tests;

/// <summary>The second reading of an observe, taken inside the product: compared with the public one, and never part of the verdict.</summary>
public class ProbeTests
{
    private const string Order = """
        model "order"
        actor "cara" role="customer"
        machine "Order" {
            state "Open" initial=#true
            state "Paid" terminal=#true observe-as="Closed"
            state "Dropped" terminal=#true observe-as="Closed"
            field "total" type="int" initial=0 tolerance=1 bound=100
            field "note" type="string" initial=""
            instance "o1"
            action "add" { move from="Open" to="Open" { add "total" "5" cap=100; }; roles "customer"; }
            action "pay" { move from="Open" to="Paid"; roles "customer"; }
            action "drop" { move from="Open" to="Dropped"; roles "customer"; }
        }
        """;

    private const string AddThenPay = "Scenario: one\n  Do add on o1 as cara\n  Do pay on o1 as cara\n";

    private static async Task<(ScenarioResult Result, Coverage Coverage, StateSpace Space)> Run(Func<ModelFake, Func<string, InsideReading?>>? inside, Action<ModelFake>? defect = null)
    {
        var model = Models.Load(Order);
        var fake = new ModelFake(model);
        defect?.Invoke(fake);
        fake.Inside = inside?.Invoke(fake);
        var coverage = new Coverage();
        var r = await new ScenarioRunner(model, fake, new RunOptions(), coverage).RunAsync(ScenarioParser.Parse(AddThenPay, "t.feature").Scenarios.Single());
        return (r, coverage, StateSpace.Explore(model));
    }

    private static Dictionary<string, JsonNode?> Fields(params (string Name, JsonNode? Value)[] fields) => fields.ToDictionary(f => f.Name, f => f.Value);

    private static int Performed(ModelFake f) => f.Requests.Count(q => q.Op == "perform");

    [Fact]
    public async Task Two_readings_that_agree_leave_no_finding_and_are_counted()
    {
        // The inside knows Paid where the page shows only Closed, and a total one off is within the field's tolerance.
        var (r, coverage, _) = await Run(f => _ => new InsideReading(Performed(f) == 2 ? "Paid" : "Open", Fields(("total", Performed(f) == 0 ? 1L : 6L))));
        Assert.Equal(Outcome.Passed, r.Outcome);
        Assert.Empty(r.Disagreements);
        Assert.Equal(3, coverage.InsideCompared["Order.state"]);
        Assert.Equal(3, coverage.InsideCompared["Order.total"]);
        Assert.Empty(coverage.InsideNotCompared);
    }

    [Fact]
    public async Task A_difference_is_a_finding_noted_once_and_the_scenario_still_passes()
    {
        var (r, _, _) = await Run(f => _ => new InsideReading("Open", Fields(("total", Performed(f) == 0 ? 0L : 9L))));
        Assert.Equal(Outcome.Passed, r.Outcome);
        Assert.Null(r.Failure);
        // The total differs after both steps, and is told of once.
        Assert.Equal(
            [new Disagreement("o1.total", "5", "9", "after add on o1 as cara"), new Disagreement("o1", "Closed", "Open", "after pay on o1 as cara")],
            r.Disagreements);
        Assert.Contains("probe-disagrees: o1.total shows 5, inside it is 9 (after add on o1 as cara)", Reports.Text(r));
        var junit = Reports.JUnit("order", [r]);
        Assert.Empty(junit.Descendants("failure"));
        Assert.Contains("probe-disagrees", junit.Descendants("system-out").Single().Value);
    }

    // The inside is right and the page is wrong: the verdict is the page's, and the finding tells where to look.
    [Fact]
    public async Task A_right_inside_does_not_save_a_wrong_public_reading()
    {
        var (r, _, _) = await Run(f => _ => new InsideReading(Fields: Fields(("total", Performed(f) == 0 ? 0L : 5L))), f => f.DoubleData.Add("add"));
        Assert.Equal(Outcome.Failed, r.Outcome);
        Assert.Equal("data-mismatch", r.Failure!.Kind);
        Assert.Equal(new Disagreement("o1.total", "10", "5", "after add on o1 as cara"), Assert.Single(r.Disagreements));
    }

    // Both readings are wrong alike: nothing differs between them, and the run fails as it does without a probe.
    [Fact]
    public async Task Readings_that_are_wrong_alike_fail_without_a_finding()
    {
        var (r, _, _) = await Run(f => _ => new InsideReading("Open", Fields(("total", Performed(f) == 0 ? 0L : 10L))), f => f.DoubleData.Add("add"));
        Assert.Equal(("data-mismatch", 0), (r.Failure!.Kind, r.Disagreements.Count));
    }

    [Fact]
    public async Task What_only_the_inside_has_is_counted_as_not_compared_and_a_value_of_the_wrong_kind_is_a_finding()
    {
        var (r, coverage, space) = await Run(_ => _ => new InsideReading(Fields: Fields(("note", "x"), ("totl", 5L), ("total", "many"))), f => f.HideFields.Add("note"));
        Assert.Equal(Outcome.Passed, r.Outcome);
        Assert.Contains(new Disagreement("o1.total", "0", "\"many\" (not a int)", "after reset"), r.Disagreements);
        Assert.Equal((3, 3), (coverage.InsideNotCompared["Order.note"], coverage.InsideNotCompared["Order.totl"]));
        Assert.False(coverage.InsideCompared.ContainsKey("Order.state"));
        Assert.Contains("read inside the product: Order.note compared 0, not compared 3, Order.total compared 3, not compared 0", coverage.Summary(space));
        Assert.Equal(3, coverage.ToJson(space)["probes"]!["Order.totl"]!["notCompared"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_driver_without_a_probe_reads_as_before()
    {
        var (r, coverage, space) = await Run(null);
        Assert.Equal((Outcome.Passed, 0), (r.Outcome, r.Disagreements.Count));
        Assert.DoesNotContain("inside", coverage.Summary(space));
        Assert.DoesNotContain("probe", JsonSerializer.Serialize(DriverHost.Ok("Open"), Protocol.Json));
        var sent = JsonSerializer.Serialize(DriverHost.Ok("Open") with { Probe = new InsideReading("Paid", Fields(("total", 5L))) }, Protocol.Json);
        Assert.Contains("""
            "probe":{"state":"Paid","fields":{"total":5}}
            """.Trim(), sent);
        Assert.Equal("Paid", JsonSerializer.Deserialize<Reply>(sent, Protocol.Json)!.Probe!.State);
    }

    // Whatever a probe holds, the public reading beside it is judged and the report is written.
    [Theory]
    [InlineData("""{"state":2}""")]
    [InlineData("\"Paid\"")]
    [InlineData("""{"fields":[]}""")]
    public async Task A_probe_of_the_wrong_shape_is_a_finding_and_costs_no_verdict(string probe)
    {
        var reply = JsonSerializer.Deserialize<Reply>("""{"id":1,"result":"ok","state":"Open","probe":PROBE}""".Replace("PROBE", probe), Protocol.Json)!;
        Assert.Equal("Open", reply.State);
        var (r, _, _) = await Run(_ => _ => reply.Probe);
        Assert.Equal(Outcome.Passed, r.Outcome);
        Assert.Equal(new Disagreement("o1", "Open", $"{probe} (not a probe)", "after reset"), r.Disagreements[0]);
    }

    [Fact]
    public async Task An_extreme_number_and_an_unprintable_text_inside_end_no_run()
    {
        var (r, _, _) = await Run(_ => _ => new InsideReading(Fields: Fields(("total", long.MinValue), ("note", "a\u0001\ud800b\ud83d\ude00"))));
        Assert.Equal(Outcome.Passed, r.Outcome);
        Assert.Contains(r.Disagreements, d => d.Inside == long.MinValue.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var written = new StringWriter();
        Reports.JUnit("order", [r]).Save(written);
        Assert.Contains("a\\u0001\\ud800b\ud83d\ude00", written.ToString());
    }

    // A variant that tells two states apart is wrong on purpose: the product's own model says that its readings agree.
    [Fact]
    public async Task Two_readings_are_held_against_the_product_s_model_when_the_one_that_is_run_is_a_variant()
    {
        var product = Models.Load(Order);
        var variant = Models.Load(Order.Replace("""state "Paid" terminal=#true observe-as="Closed" """.Trim(), """state "Paid" terminal=#true"""));
        var fake = new ModelFake(product);
        fake.Inside = _ => new InsideReading(Performed(fake) == 2 ? "Paid" : "Open");
        var r = await new ScenarioRunner(variant, fake, new RunOptions { Product = product, ConfirmRepro = false }, new Coverage()).RunAsync(ScenarioParser.Parse(AddThenPay, "t.feature").Scenarios.Single());
        Assert.Equal((Outcome.Failed, 0), (r.Outcome, r.Disagreements.Count));
    }

    [Fact]
    public void The_parts_of_a_run_add_up_their_inside_readings()
    {
        var coverage = new Coverage();
        coverage.Add(new Coverage { InsideCompared = { ["Order.state"] = 2 }, InsideNotCompared = { ["Order.x"] = 1 } });
        coverage.Add(new Coverage { InsideCompared = { ["Order.state"] = 3 } });
        Assert.Equal((5, 1), (coverage.InsideCompared["Order.state"], coverage.InsideNotCompared["Order.x"]));
    }
}
