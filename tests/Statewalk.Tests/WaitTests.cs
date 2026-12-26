using Statewalk.Binders;
using Statewalk.Engine;
using Statewalk.Gen;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;
using Statewalk.Traces;

namespace Statewalk.Tests;

/// <summary>A guard the product keeps by waiting (waits=#true): never asked for a refusal, and checked as a wait.</summary>
public class WaitTests
{
    private const string Locks = """
        model "locks"
        actor "app" role="writer"
        actor "eve" role="reader"

        machine "Row" {
            state "Free" initial=#true
            state "Locked"
            instance "row"
        }
        machine "Tx" {
            state "Open" initial=#true
            state "Wrote"
            state "Done" terminal=#true
            instance "t1"
            instance "t2"
            action "write" {
                move from="Open" to="Wrote"
                roles "writer"
                requires "row is Free" waits=#true
                effect instance="row" from="Free" to="Locked"
            }
            action "commit" {
                move from="Wrote" to="Done"
                roles "writer"
                effect instance="row" from="Locked" to="Free"
            }
        }
        invariant "one-writer" "count(Tx, Wrote) <= 1"

        """;

    private const string Wait = """
        Scenario: t2 waits
          Do write on t1 as app
          Do write on t2 as app
          Expect waiting
        """;

    private static readonly Model.Model M = Models.Load(Locks);

    private static async Task<(IReadOnlyList<ScenarioResult> Results, Coverage Coverage, ModelFake Fake)> Run(string scenarios, Action<ModelFake>? defect = null, bool refusals = false)
    {
        var fake = new ModelFake(M);
        defect?.Invoke(fake);
        var coverage = new Coverage();
        var runner = new ScenarioRunner(M, fake, new RunOptions { Refusals = refusals }, coverage);
        var results = new List<ScenarioResult>();
        foreach (var s in ScenarioParser.Parse(scenarios).Scenarios) results.Add(await runner.RunAsync(s));
        return (results, coverage, fake);
    }

    private static string Problems(string text) => Assert.ThrowsAny<Exception>(() => Models.Load(text)).Message;

    [Fact]
    public void A_wait_is_generated_as_a_scenario_of_its_own_and_never_as_a_refusal()
    {
        var files = Generator.Generate(M).ToDictionary(f => f.FileName);
        Assert.Equal(2, files["waits.feature"].Scenarios);
        Assert.Contains("Tx.write t2 waits when", files["waits.feature"].Text);
        var refusals = files["refusals.feature"].Text;
        Assert.DoesNotContain("forbidden: guard", refusals);
        Assert.DoesNotContain("forbidden: wait", refusals);
        // What is refused whether or not the row is free is still asked.
        Assert.Contains("Do write on t1 as eve   # forbidden: role", refusals);
        Assert.Contains("forbidden: state", refusals);
        Assert.All(files.Values.SelectMany(f => ScenarioParser.Parse(f.Text).Scenarios), s => Assert.Empty(ScenarioParser.Validate(M, s)));
        Assert.DoesNotContain(Generator.Generate(Models.Load(Models.Invitation)), f => f.FileName == "waits.feature");
    }

    [Fact]
    public async Task A_product_that_waits_passes_and_all_waits_are_covered()
    {
        var (results, coverage, _) = await Run(string.Join("\n", Generator.Generate(M).Select(f => f.Text)), refusals: true);
        Assert.All(results, r => Assert.Equal(Outcome.Passed, r.Outcome));
        var space = StateSpace.Explore(M);
        Assert.Contains(", waits 2/2", coverage.Summary(space));
        Assert.Equal("covered", coverage.ToJson(space)["items"]!["waits"]![0]!["status"]!.GetValue<string>());
        Assert.Empty(coverage.Disagreed);
    }

    [Fact]
    public async Task A_product_that_answers_instead_of_waiting_fails()
    {
        var (refused, coverage, _) = await Run(Wait, f => f.RefuseInsteadOfWaiting.Add("write"));
        var failure = Assert.Single(refused).Failure!;
        Assert.Equal("did-not-wait", failure.Kind);
        Assert.Equal("write on t2 as app (expect waiting)", failure.ShortestPath[^1]);
        Assert.Empty(coverage.Waits);
        Assert.Contains("wait Tx.write t2@Open by writer (wait)", coverage.Disagreed);

        var (done, _, _) = await Run(Wait, f => f.AcceptForbidden.Add("write"));
        Assert.Equal("did-not-wait", Assert.Single(done).Failure!.Kind);
    }

    [Fact]
    public async Task A_wait_that_changes_something_fails()
    {
        var (results, coverage, _) = await Run(Wait, f => f.DirtyRefusalOn.Add("row"));
        Assert.Equal("wait-changed-state", Assert.Single(results).Failure!.Kind);
        Assert.Empty(coverage.Waits);
    }

    [Theory]
    [InlineData("Do commit on t1 as app", "", "which the model lets through")]
    [InlineData("Do commit on t2 as app", "Expect refused", "which the model has it refuse")]
    public async Task A_product_that_waits_where_it_must_answer_fails(string step, string expect, string why)
    {
        var (results, _, _) = await Run($"Scenario: s\n Do write on t1 as app\n {step}\n {expect}", f => f.AlwaysWaits.Add("commit"));
        var failure = Assert.Single(results).Failure!;
        Assert.Equal((Outcome.Failed, "waited"), (results[0].Outcome, failure.Kind));
        Assert.Contains(why, failure.Message);
    }

    [Fact]
    public async Task A_wait_the_driver_cannot_attempt_is_not_checked()
    {
        var (results, coverage, _) = await Run("Scenario: s\n Do write on t1 as app\n Do write on t2 as app\n Expect waiting", f => f.Unsupported.Add("write:app"));
        Assert.Equal(Outcome.NotChecked, Assert.Single(results).Outcome);
        Assert.Empty(coverage.Waits);

        // Only the second write cannot be asked: the scenario stands, its wait does not count.
        var fake = new ModelFake(M);
        var c = new Coverage();
        var r = await new ScenarioRunner(M, new NoWaits(fake), new RunOptions(), c).RunAsync(ScenarioParser.Parse(Wait).Scenarios[0]);
        Assert.Equal((Outcome.Passed, 1), (r.Outcome, r.NotChecked!.Count));
        Assert.Empty(c.Waits);
        Assert.Contains("1 waits the driver cannot attempt", c.Summary(StateSpace.Explore(M)));
    }

    /// <summary>A driver that cannot tell whether the product holds a call.</summary>
    private sealed class NoWaits(ModelFake inner) : Driver.IDriver
    {
        public async Task<Driver.Reply> SendAsync(Driver.Request r, CancellationToken ct = default)
        {
            var reply = await inner.SendAsync(r, ct);
            return reply.Is("waiting") ? new Driver.Reply { Result = "unsupported", Message = "cannot see a wait" } : reply;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData("Do write on t1 as app\n Do write on t2 as app", "follow it with 'Expect waiting'")]
    [InlineData("Do write on t1 as app\n Do write on t2 as app\n Expect refused", "follow it with 'Expect waiting'")]
    [InlineData("Do write on t1 as app\n Expect waiting", "does not let write on t1 as app wait here")]
    [InlineData("Do write on t1 as app\n Do write on t2 as eve\n Expect waiting", "does not let write on t2 as eve wait here")]
    [InlineData("Do write on t1 as app\n Do write on t2 as app\n Expect waiting\n Do commit on t1 as app", "nothing can follow 'Expect waiting'")]
    [InlineData("Expect waiting", "must follow a 'Do' line")]
    public void A_scenario_that_is_wrong_about_a_wait_is_refused(string steps, string problem) =>
        Assert.Contains(problem, Assert.Single(ScenarioParser.Validate(M, ScenarioParser.Parse($"Scenario: s\n {steps}").Scenarios[0])));

    [Fact]
    public void A_guard_that_cannot_be_a_wait_is_refused_at_load()
    {
        const string Guard = "requires \"row is Free\" waits=#true";
        Assert.Contains("not both", Problems(Locks.Replace(Guard, Guard + " bound=#true")));
        Assert.Contains("all waits=#true or none", Problems(Locks.Replace(Guard, Guard + "\n requires \"t1 is Open\"")));
        Assert.Contains("nobody waits", Problems(Locks.Replace("action \"write\" {", "action \"write\" environment=#true {")));
        Assert.Contains("refuses nothing", Problems(Locks.Replace(Guard, Guard + "\n refusal \"locked\" reason=\"guard\"")));
    }

    [Fact]
    public void Everybody_waiting_for_another_is_a_deadlock()
    {
        var stuck = Models.Load(Locks.Replace("move from=\"Wrote\" to=\"Done\"", "move from=\"Wrote\" to=\"Done\"\n requires \"t1 is Done\" waits=#true"));
        Assert.Contains(StateSpace.Explore(stuck).Violations, v => v.Kind == "deadlock");
        Assert.Empty(StateSpace.Explore(M).Violations);
    }

    [Fact]
    public async Task A_wait_is_an_obligation_of_the_binder_that_gets_to_it()
    {
        const string id = "wait Tx.write t2@Open by writer (wait)";
        Placement Place(string binders) => new(M, BinderFile.Parse(binders, "binders.kdl", M));
        var p = Place("""binder "db" driver="d" { performs "Tx.*"; observes "Tx" "Row"; }""");
        var b = p.Binder("db");
        Assert.Equal(b, p.Obligations.Single(o => o.Obligation.Id == id).At);
        async Task<PlaceRow> Row(Driver.IDriver driver)
        {
            var coverage = new Coverage();
            var runner = new ScenarioRunner(b.Model, driver, new RunOptions { Binder = b.Binder }, coverage);
            foreach (var s in ScenarioParser.Parse(Generator.ForBinder(p, b).Text).Scenarios) await runner.RunAsync(s);
            return PlaceReport.Rows(p, new Dictionary<string, Evidence> { ["db"] = Evidence.Of(b.Binder, "x", coverage) }).Single(r => $"{r.Kind} {r.What}" == id);
        }
        Assert.Equal(PlaceReport.Checked, (await Row(new ModelFake(M))).Status);
        Assert.Equal("the driver answered unsupported", (await Row(new NoWaits(new ModelFake(M)))).Note);
        var refusing = new ModelFake(M);
        refusing.RefuseInsteadOfWaiting.Add("write");
        Assert.Equal("the product disagreed here", (await Row(refusing)).Note);

        var blind = Place("""binder "db" driver="d" { performs "Tx.*"; observes "Tx"; }""").Obligations.Single(o => o.Obligation.Id == id);
        Assert.Equal((null, "no binder performs Tx.write and observes Row, Tx"), (blind.At, blind.Why));
    }

    [Fact]
    public async Task A_driver_sees_the_variant_without_the_wait()
    {
        const string variant = """variant "no-lock" expect="one-writer" { remove "Tx.write" "requires"; }""";
        var model = Models.Load(Locks + variant);
        var test = new VariantTest(model, null, null, name => ModelLoader.Parse(Locks + variant, "test.kdl", name));
        var r = await test.RunAsync(Assert.Single(test.Cases), new ModelFake(model), new RunOptions());
        Assert.Equal(Outcome.Passed, r.Outcome);
        Assert.Contains("the product waits at write on t2 as app", r.Performed[^1]);
    }

    [Fact]
    public void A_refusal_in_a_trace_is_not_explained_by_a_wait()
    {
        string Outcome(string outcome)
        {
            var lines = $$"""
                {"sees": ["Tx.*"]}
                {"action": "write", "id": "t1", "actor": "app"}
                {"action": "write", "id": "t2", "actor": "app", "outcome": "{{outcome}}"}
                """;
            return new Explainer(M, 0).Explain(Assert.Single(TraceFile.Parse(M, lines, "t.jsonl"))).Outcome;
        }
        Assert.Equal("not explained", Outcome("refused"));
        Assert.Equal("not explained", Outcome("done"));
    }
}
