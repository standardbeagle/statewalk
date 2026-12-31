using Statewalk.Driver;
using Statewalk.Engine;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;
using Statewalk.Spaces;
using Xunit.Abstractions;

namespace Statewalk.Tests;

public class ScoutTests(ITestOutputHelper output) : ShopSpaces
{
    /// <summary>The faults of the sample's driver that an order can show.</summary>
    private static readonly string[] Faults =
        ["oversell", "one-too-many", "last-piece-kept", "back-does-not-count", "cancel-keeps", "paid-cancel-keeps", "cancel-twice", "cancel-shipped", "pay-cancelled", "ship-unpacked"];

    private (Model.Model Driven, IReadOnlyList<ScoutedPath> Paths, SpaceDef Def) Scouted()
    {
        var file = Spaces();
        var def = file.Space("thorny-orders")!;
        var idea = file.Space(def.Scout!.Space)!.ModelPath;
        var driven = ModelLoader.Load(def.ModelPath);
        var scout = ModelCheck.Of(ModelLoader.Load(idea));
        var variants = scout.Model.Variants.Select(v => new VariantCheck(v, ModelCheck.Of(ModelLoader.Load(idea, v.Name)))).ToList();
        return (driven, Scout.Paths(scout, variants, def.Scout, driven, "scout"), def);
    }

    [Fact]
    public void Each_path_has_its_rank_and_its_reason_and_the_reasons_take_turns()
    {
        var (_, paths, _) = Scouted();
        Assert.Equal(Enumerable.Range(1, paths.Count), paths.Select(p => p.Rank));
        Assert.All(paths, p => Assert.NotEqual("", p.Why));
        Assert.Equal("variant", paths[0].Reason);
        Assert.Contains("nobody-looks", paths[0].Why);
        // Nothing of this scout looks like anything else, so that reason has no path.
        Assert.Equal(["contention", "rare", "rule", "variant"], paths.Select(p => p.Reason).Distinct().Order());
        Assert.True(paths.Take(4).Select(p => p.Reason).Distinct().Count() >= 3);
        Assert.All(paths, p => Assert.True(p.Scenario != null ^ p.Unmapped != null));
    }

    [Fact]
    public void States_that_look_the_same_and_differ_in_what_is_allowed_are_thorny()
    {
        var model = Models.Load("""
            model "save" kind="concept"
            actor "a" role="r"
            machine "Draft" {
                state "Clean" initial=#true
                state "Changed" observe-as="Clean"
                instance "d"
                action "type" { roles "r"; move from="Clean" to="Changed"; }
                action "save" { roles "r"; move from="Changed" to="Clean"; }
            }
            """);
        var paths = Scout.Paths(ModelCheck.Of(model), [], new ScoutDef("save", new Dictionary<string, IReadOnlyList<MappedDo>>(), new Dictionary<string, string>()), model, "x");
        var alike = paths.Where(p => p.Reason == "look-alike").ToList();
        Assert.Contains(alike, p => p.Steps.Count == 1 && p.Steps[0].StartsWith("save on d", StringComparison.Ordinal));
        // The same names in both models need no map.
        Assert.All(paths, p => Assert.Null(p.Unmapped));
    }

    [Fact]
    public async Task What_a_scouted_file_holds_run_takes_as_it_is()
    {
        if (NoPython) return;
        var s = await JudgeOne("thorny-orders");
        Assert.True(s.Ok, string.Join('\n', s.Problems.Append(s.Fault)));
        var file = ScenarioParser.Load(s.Files.Single(f => f.EndsWith("thorny-orders.scout.feature", StringComparison.Ordinal)));
        Assert.Equal(s.Scouted!.Where(p => p.Scenario != null).Select(p => p.Scenario!.Name), file.Scenarios.Select(x => x.Name));
        Assert.All(file.Scenarios, x => Assert.Empty(ScenarioParser.Validate(s.Model, x)));
        // Its share of the budget goes to walks, and what the scout does not know is named.
        Assert.True(s.Run!.Walks > 0);
        Assert.Equal(["Order.unpack"], s.NotScouted);
    }

    [Fact]
    public async Task The_budget_ends_a_run_between_scenarios_and_what_was_not_run_is_said()
    {
        if (NoPython) return;
        var s = await JudgeOne("thorny-orders", overrides: new SpaceOverrides(Requests: 400));
        Assert.InRange(s.Run!.Requests, 300, 800);
        Assert.NotEmpty(s.Run.NotRun);
        Assert.Contains(s.LeftOut, l => l.Contains("chosen scenarios were not run: the budget of requests ended the run"));
        Assert.True(s.Run.Walks > 0, "a share is kept for walks, however long the list is");
    }

    [Fact]
    public async Task A_path_that_does_not_map_is_reported_and_not_run()
    {
        if (NoPython) return;
        Change("spaces.kdl", "        step \"Buyer.give-back\" { do \"Order.cancel\"; }\n", "");
        var s = await JudgeOne("thorny-orders");
        Assert.Contains(s.LeftOut, l => l.StartsWith("scouted and not run", StringComparison.Ordinal) && l.Contains("orders has no Buyer.give-back for the scout's Buyer.give-back"));
        Assert.Contains("Order.cancel", s.NotScouted);
        Assert.Contains(s.Scouted!, p => p.Unmapped != null && p.Steps.Any(x => x.StartsWith("give-back", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_step_of_the_map_that_no_model_has_is_an_error_of_the_file()
    {
        Change("spaces.kdl", "do \"Order.cancel\"", "do \"Order.canccel\"");
        Assert.Contains("orders has no step Order.canccel", (await Assert.ThrowsAsync<ModelException>(() => JudgeOne("thorny-orders"))).Message);
    }

    [Fact]
    public async Task What_only_a_walk_shows_is_said_to_be_missing_from_the_scout()
    {
        if (NoPython) return;
        // The scout knows nothing of unpacking, so the walks have to find what is wrong there.
        Change("orders.kdl", "move from=\"Packed\" to=\"Paid\"", "move from=\"Packed\" to=\"Placed\"");
        var s = await JudgeOne("thorny-orders");
        Assert.Equal("walk", s.Run!.Failure!.From);
        Assert.Contains(s.Problems, p => p.Contains("The scout 'shelf-idea' does not know Order.unpack"));
    }

    /// <summary>
    /// The measurement of docs/design/state-spaces.md: how many requests until each fault that is put back shows, on the scouted paths with walks after them, and on walks alone.
    /// </summary>
    [Fact]
    public async Task Scouted_paths_find_what_goes_wrong_at_the_edge_sooner_than_walks()
    {
        if (NoPython) return;
        const int most = 6000;
        ulong[] seeds = [1, 2, 3, 4, 5];
        int[] budgets = [100, 200, 400, 800, 1600, 3200];
        var (driven, paths, def) = Scouted();
        var chosen = paths.Select(p => p.Scenario).OfType<Scenario>().ToList();

        async Task<int> Until(string? fault, IEnumerable<Scenario> scenarios)
        {
            await using var driver = ProcessDriver.Start(Driver(fault), TimeSpan.FromSeconds(30), TextWriter.Null);
            Assert.Equal("ok", (await driver.SendAsync(new Request { Op = "hello", Protocol = Protocol.Version, Model = driven.Name })).Result);
            var budget = new RunBudget(most, null);
            foreach (var s in scenarios)
            {
                if (budget.Spent() != null) break;
                var r = await new ScenarioRunner(driven, budget.On(driver), new RunOptions { ConfirmRepro = false, ShrinkLimit = 0, SearchLimit = 1 }, new Coverage()).RunAsync(s);
                if (r.Outcome == Outcome.Failed) return budget.Sent;
                Assert.Equal(Outcome.Passed, r.Outcome);
            }
            return int.MaxValue;
        }
        IEnumerable<Scenario> Walking(ulong seed)
        {
            var walks = new Walks(driven, seed, def.Steps);
            for (var k = 1; ; k++) yield return walks.Walk(k, "walk");
        }

        Assert.Equal(int.MaxValue, await Until(null, chosen));
        var found = await Task.WhenAll(from fault in Faults from seed in seeds select Task.Run(async () =>
            (Fault: fault, Scouted: await Until(fault, chosen.Concat(Walking(seed))), Walked: await Until(fault, Walking(seed)))));

        string Shown(IEnumerable<int> all) => string.Join(" ", all.Select(n => n == int.MaxValue ? "-" : n.ToString()));
        output.WriteLine($"{chosen.Count} scouted paths");
        foreach (var f in found.GroupBy(f => f.Fault)) output.WriteLine($"{f.Key}: scouted {Shown(f.Select(x => x.Scouted))}; walks {Shown(f.Select(x => x.Walked))}");
        foreach (var b in budgets) output.WriteLine($"{b} requests: scouted {found.Count(f => f.Scouted <= b)}, walks {found.Count(f => f.Walked <= b)} of {found.Length}");
        // Not at every budget and not for every fault, as the page says: for these, and with every seed.
        Assert.All(found.Where(f => f.Fault is "oversell" or "one-too-many" or "cancel-shipped"), f => Assert.True(f.Scouted < f.Walked, $"{f.Fault}: {f.Scouted} and {f.Walked}"));
    }
}
