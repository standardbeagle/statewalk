using System.Text.Json.Nodes;
using Statewalk.Driver;
using Statewalk.Engine;
using Statewalk.Gen;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;

namespace Statewalk.Tests;

[Collection("console")]
public sealed class CombinationTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("statewalk-combinations-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>A search from a lowest price, whose unit need not be given. Neither decides anything in the model.</summary>
    private const string Search = """
        model "search"
        actor "ann" role="buyer"

        machine "Search" {
            state "Empty" initial=#true
            state "Shown"
            instance "s1"

            action "find" {
                move from="Empty" to="Shown"
                roles "buyer"
                param "lowest" type="int" min=0 max=500 default=10 refusal="bad_price"
                param "unit" one-of="piece box none"
            }
        }
        """;

    /// <summary>What a parcel costs to send: by air only when it is light, and abroad never uninsured.</summary>
    private const string Parcel = """
        model "parcel"
        actor "ann" role="sender"

        machine "Parcel" {
            state "Packed" initial=#true
            state "Sent"
            instance "p1"

            action "send" {
                move from="Packed" to="Sent"
                roles "sender"
                requires "(param.way != air or param.weight != heavy) and (param.to != abroad or param.insured != no)"
                param "way" one-of="road air sea"
                param "weight" one-of="light heavy"
                param "to" one-of="home abroad"
                param "insured" one-of="yes no"
                param "copies" type="int" min=1 max=9 default=2 refusal="bad_copies"
                param "note" type="string" default="hello" max-length=30 refusal="long_note"
            }
        }
        """;

    /// <summary>The product as the model has it, except that it turns away an attempt with these values.</summary>
    private sealed class Faulty(Model.Model model, Func<IReadOnlyDictionary<string, string>, bool> fails) : IDriver
    {
        private readonly ModelFake _right = new(model);

        public Task<Reply> SendAsync(Request request, CancellationToken ct = default) =>
            request.Op == "perform" && fails(request.Args!) ? Task.FromResult(new Reply { Result = "refused", Code = "bug" }) : _right.SendAsync(request, ct);

        public ValueTask DisposeAsync() => _right.DisposeAsync();
    }

    private static async Task<List<ScenarioResult>> Run(Model.Model model, Generator.Generated file, IDriver driver)
    {
        var runner = new ScenarioRunner(model, driver, new RunOptions(), new Coverage());
        var results = new List<ScenarioResult>();
        foreach (var s in ScenarioParser.Parse(file.Text, file.FileName).Scenarios)
        {
            Assert.Empty(ScenarioParser.Validate(model, s));
            results.Add(await runner.RunAsync(s));
        }
        Assert.Equal(file.Scenarios, results.Count);
        return results;
    }

    private static Generator.Generated File(IReadOnlyList<Generator.Generated> files, string name) => files.Single(f => f.FileName == name);

    private static List<IReadOnlyDictionary<string, string>> Payloads(Generator.Generated file) =>
        [.. ScenarioParser.Parse(file.Text, file.FileName).Scenarios.Select(s => s.Steps.OfType<DoStep>().Last().Args)];

    [Fact]
    public async Task A_fault_that_needs_two_values_passes_params_and_fails_combinations()
    {
        var model = Models.Load(Search);
        var files = Generator.Generate(model);
        bool Fault(IReadOnlyDictionary<string, string> args) => args["lowest"] == "0" && args["unit"] == "none";
        Assert.All(await Run(model, File(files, "params.feature"), new Faulty(model, Fault)), r => Assert.Equal(Outcome.Passed, r.Outcome));
        var combined = await Run(model, File(files, "combinations.feature"), new Faulty(model, Fault));
        var failed = Assert.Single(combined, r => r.Outcome != Outcome.Passed);
        Assert.Equal("refused-allowed", failed.Failure!.Kind);
        Assert.Contains("lowest=0, unit=none", failed.Name);
        Assert.All(await Run(model, File(files, "combinations.feature"), new ModelFake(model)), r => Assert.Equal(Outcome.Passed, r.Outcome));
    }

    [Theory]
    [InlineData(Search)]
    [InlineData(Parcel)]
    public async Task Every_two_values_the_model_allows_are_together_and_one_at_most_is_outside(string text)
    {
        var model = Models.Load(text);
        var action = model.Actions.Single();
        var files = Generator.Generate(model);
        var file = File(files, "combinations.feature");
        Assert.All(await Run(model, file, new ModelFake(model)), r => Assert.True(r.Outcome == Outcome.Passed, Reports.Text(r)));

        int Outside(IReadOnlyDictionary<string, string> p) => action.Params.Count(x => !Params.InDomain(x, p[x.Name]));
        var payloads = Payloads(file);
        Assert.All(payloads, p => Assert.InRange(Outside(p), 0, 1));
        Assert.Contains(payloads, p => Outside(p) == 1);
        payloads.AddRange(Payloads(File(files, "params.feature")));

        // What is allowed is asked of the model by trying all with all, not of the code that chose.
        var all = action.Params.Aggregate((IEnumerable<Dictionary<string, string>>)[new()], (sofar, p) => sofar.SelectMany(d => Params.Variants(p).Select(v => new Dictionary<string, string>(d) { [p.Name] = v.Value })))
            .Where(p => Outside(p) <= 1).ToList();
        bool Allowed(Dictionary<string, string> p)
        {
            // With a value outside its domain, the others are to be allowed with one inside.
            var bad = action.Params.FirstOrDefault(x => !Params.InDomain(x, p[x.Name]));
            var inside = bad == null ? p : new Dictionary<string, string>(p) { [bad.Name] = bad.Default! };
            return Refusals.ReasonFor(model, model.Initial, new Step(action, model.Instances[0].Name, model.Actors[0].Name), inside) == null;
        }
        var allowed = all.Where(Allowed).ToList();
        HashSet<string> Together(IEnumerable<IReadOnlyDictionary<string, string>> ps) =>
            [.. ps.SelectMany(p => from a in p from b in p where string.CompareOrdinal(a.Key, b.Key) < 0
                // Two values inside their domains are shown together only by an attempt that is performed.
                where Outside(p) == 0 || !Params.InDomain(action.Params.Single(x => x.Name == a.Key), a.Value) || !Params.InDomain(action.Params.Single(x => x.Name == b.Key), b.Value)
                select $"{a.Key}={a.Value} {b.Key}={b.Value}")];
        Assert.Empty(Together(allowed).Except(Together(payloads)));

        var not = file.NotCombined!;
        Assert.Equal(0, not.PairsNotReached);
        Assert.Equal(all.Count - allowed.Count, not.AllowedNowhere);
        Assert.Equal(allowed.Count - payloads.Select(p => string.Join('|', action.Params.Select(x => p[x.Name]))).Distinct().Count(), not.LeftOut);
    }

    [Fact]
    public void The_same_seed_gives_the_same_files_and_only_combinations_depend_on_it()
    {
        var model = Models.Load(Parcel);
        var first = Generator.Generate(model, seed: 7);
        Assert.Equal(first.Select(f => f.Text), Generator.Generate(Models.Load(Parcel), seed: 7).Select(f => f.Text));
        var other = Generator.Generate(model, seed: 8);
        Assert.Equal(["combinations.feature"], first.Zip(other).Where(x => x.First.Text != x.Second.Text).Select(x => x.First.FileName));
    }

    [Fact]
    public async Task What_a_small_budget_leaves_out_is_counted()
    {
        var model = Path.Combine(_dir, "parcel.kdl");
        await System.IO.File.WriteAllTextAsync(model, Parcel);
        async Task<JsonNode> Gen(params string[] options)
        {
            var (exit, text) = await CliTests.Cli(["gen", model, "--out", Path.Combine(_dir, "out"), "--json", .. options]);
            Assert.True(exit == 0, text);
            return JsonNode.Parse(text[text.IndexOf('{')..])!["files"]!.AsArray().Single(f => f!["path"]!.GetValue<string>().EndsWith("combinations.feature", StringComparison.Ordinal))!;
        }
        static int N(JsonNode f, string name) => f[name]!.GetValue<int>();
        var (all, few) = (await Gen(), await Gen("--combinations", "3"));
        Assert.Equal(3, N(few, "scenarios"));
        Assert.Equal((200, 1, 0), (N(all, "combinations"), N(all, "seed"), N(all, "pairsNotReached")));
        Assert.True(N(few, "pairsNotReached") > 0);
        Assert.Equal(N(all, "combinationsLeftOut") + N(all, "scenarios"), N(few, "combinationsLeftOut") + 3);
        Assert.Equal(N(all, "combinationsAllowedNowhere"), N(few, "combinationsAllowedNowhere"));

        var (_, said) = await CliTests.Cli("gen", model, "--out", Path.Combine(_dir, "out"), "--combinations", "3");
        Assert.Contains($"but for {N(few, "pairsNotReached")} pairs of values that --combinations 3 did not reach; {N(few, "combinationsLeftOut")} more combinations are left out", said);
        Assert.Contains($"{N(few, "combinationsAllowedNowhere")} combinations are allowed in no state", said);
        foreach (var wrong in new string[][] { ["--combinations", "0"], ["--seed", "x"], ["--seed", "2", "--binders", "b.kdl", "--binder", "api"] })
            Assert.Equal(2, (await CliTests.Cli(["gen", model, "--out", Path.Combine(_dir, "out"), .. wrong])).Exit);
    }

    [Fact]
    public void Many_parameters_grow_the_number_of_scenarios_with_their_values_and_not_with_the_product()
    {
        var many = string.Join("\n", Enumerable.Range(1, 50).Select(i => $"param \"f{i}\" type=\"int\" min=0 max=9 default=5"));
        var file = File(Generator.Generate(Models.Load(Search.Replace("param \"unit\" one-of=\"piece box none\"", many))), "combinations.feature");
        Assert.Equal(0, file.NotCombined!.PairsNotReached);
        // The four pairs of a minimum and a maximum need four.
        Assert.InRange(file.Scenarios, 4, 40);
        // More than a long holds, which a count that wraps around would show as less than none.
        Assert.True(file.NotCombined.LeftOut > long.MaxValue);
    }

    [Theory]
    [InlineData("", "transitions pairs refusals")]
    [InlineData("param \"note\" type=\"string\" default=\"please\" max-length=9", "transitions pairs refusals params")]
    public void An_action_without_two_parameters_gives_the_files_it_gave(string param, string files)
    {
        var text = string.Join("\n", Search.Split('\n').Where(l => !l.Contains("param ")).Select(l => l.Contains("roles") ? $"{l}\n{param}" : l));
        Assert.Equal(files.Split(' ').Select(f => f + ".feature"), Generator.Generate(Models.Load(text)).Select(f => f.FileName));
    }
}
