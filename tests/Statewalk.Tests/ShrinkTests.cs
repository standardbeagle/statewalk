using System.Text.Json.Nodes;
using Statewalk.Driver;
using Statewalk.Engine;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;

namespace Statewalk.Tests;

[Collection("console")]
public sealed class ShrinkTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("statewalk-shrink-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>A cart whose lines hold up to 100 of an article.</summary>
    private const string Cart = """
        model "cart"
        actor "cara" role="customer"
        actor "max" role="manager"

        machine "Cart" {
            state "None" unborn=#true
            state "Open" initial=#true
            state "Held"
            state "Paid"
            field "items" type="int"
            field "note" type="string"
            instance "c1" initial="None"
            instance "c2" initial="None"

            action "open" creates=#true {
                move from="None" to="Open"
                roles "customer"
            }
            action "put" {
                move from="Open" to="Open"
                roles "customer"
                param "quantity" type="int" min=1 max=100 default=1 refusal="bad_quantity"
                param "wrap" type="choice" default="plain" { choice "plain"; choice "paper"; choice "ribbon"; choice "box"; }
                param "note" type="string" default="" max-length=40
                set "items" "param.quantity"
                set "note" "param.note"
            }
            action "hold" {
                move from="Open" to="Held"
                roles "customer"
            }
            action "resume" {
                move from="Held" to="Open"
                roles "customer"
            }
            action "pay" {
                move from="Open" to="Paid"
                roles "customer"
            }
        }
        """;

    private const string LongCart = """
        Scenario: a busy afternoon
          Do open on c2 as cara
          Do put on c2 as cara with quantity=12, wrap=box, note=for the office
          Do open on c1 as cara
          Do pay on c1 as max
          Expect refused
          Do hold on c1 as cara
          Do put on c1 as cara
          Expect refused
          Do resume on c1 as cara
          Do put on c1 as cara with quantity=7, wrap=paper
          Do pay on c2 as cara
          Do put on c1 as cara with quantity=93, wrap=ribbon, note=leave it at the door
          Do pay on c1 as cara
        """;

    /// <summary>An account for which the product, not the model, works out what is owed. It says so after each purchase.</summary>
    private const string Account = """
        model "account"
        actor "cara" role="customer"

        machine "Account" {
            state "Closed" initial=#true
            state "Open"
            field "owed" type="int"
            instance "a1"
            instance "a2"

            action "open" {
                move from="Closed" to="Open"
                roles "customer"
            }
            action "buy" {
                move from="Open" to="Open"
                roles "customer"
                param "amount" type="int" min=1 max=300 default=10
                param "way" type="choice" default="pickup" { choice "post"; choice "pickup"; choice "courier"; choice "drone"; }
                param "gift" type="bool" default="false"
                report "owed" type="int" min=0 max=500 default=0
                set "owed" "reported.owed"
            }
            action "settle" {
                move from="Open" to="Open"
                roles "customer"
                set "owed" "0"
            }
            invariant "credit" "owed <= 500"
        }
        """;

    private static Model.Model Load(string text) => ModelLoader.Parse(text, "m.kdl");

    /// <summary>A driver with something put before it: the answer is <paramref name="instead"/>'s unless that is null.</summary>
    private sealed class Before(IDriver inner, Func<Request, Reply?> instead) : IDriver
    {
        public List<Request> Sent { get; } = [];
        public int Resets => Sent.Count(r => r.Op == "reset");

        public Task<Reply> SendAsync(Request r, CancellationToken ct = default)
        {
            Sent.Add(r);
            return instead(r) is { } reply ? Task.FromResult(reply) : inner.SendAsync(r, ct);
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    /// <summary>A shop that takes no more than 50 of an article, where the model has 100.</summary>
    private static Before Fifty(Model.Model model, Func<Request, Reply?>? first = null) => new(new ModelFake(model), r =>
        first?.Invoke(r) ?? (r.Action == "put" && int.Parse(r.Args!["quantity"]) is > 50 and <= 100 ? new Reply { Result = "refused", Code = "too_many", Message = "at most 50" } : null));

    /// <summary>A shop that adds up what is owed and never looks at the credit limit.</summary>
    private sealed class Accounts : IDriver
    {
        private readonly Dictionary<string, long> _owed = [];

        public Task<Reply> SendAsync(Request r, CancellationToken ct = default)
        {
            var reply = new Reply { Result = r.Op == "perform" ? "done" : "ok" };
            switch (r.Op, r.Action)
            {
                case ("reset", _):
                    _owed.Clear();
                    break;
                case ("observe", _):
                    reply = reply with { State = _owed.ContainsKey(r.Instance!) ? "Open" : "Closed", Fields = new() { ["owed"] = _owed.GetValueOrDefault(r.Instance!) } };
                    break;
                case (_, "open" or "settle"):
                    _owed[r.Instance!] = 0;
                    break;
                case (_, "buy"):
                    _owed[r.Instance!] += long.Parse(r.Args!["amount"]);
                    reply = reply with { Fields = new() { ["owed"] = _owed[r.Instance!] } };
                    break;
            }
            return Task.FromResult(reply);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static async Task<ScenarioResult> Run(Model.Model model, IDriver driver, string scenario, int limit = RunOptions.DefaultShrinkLimit, bool refusals = false, Coverage? coverage = null)
    {
        var s = ScenarioParser.Parse(scenario, "t.feature").Scenarios.Single();
        Assert.Empty(ScenarioParser.Validate(model, s));
        var r = await new ScenarioRunner(model, driver, new RunOptions { ShrinkLimit = limit, Refusals = refusals }, coverage ?? new Coverage()).RunAsync(s);
        Assert.True(r.Outcome == Outcome.Failed, Reports.Text(r));
        return r;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_fault_at_a_bound_is_left_with_the_first_value_past_it(bool refusals)
    {
        var model = Load(Cart);
        var f = (await Run(model, Fifty(model), LongCart, refusals: refusals)).Failure!;
        Assert.Equal("refused-allowed", f.Kind);
        Assert.Equal(["open on c1 as cara", "put on c1 as cara with quantity=51"], f.ShortestPath);
        Assert.True(f.Shrunk!.Minimal);
        Assert.Equal("reproduced by replaying this path", f.Reproduced);
        Assert.Equal(["quantity=51", "wrap=plain", "note="], f.Shrunk.Path[1].Args.Select(a => $"{a.Key}={a.Value}"));
        // What the run itself did and saw stays as it was.
        Assert.Equal(7, f.Path.Count);
    }

    [Fact]
    public async Task A_broken_invariant_is_left_with_the_steps_that_add_up_to_it()
    {
        var f = (await Run(Load(Account), new Accounts(), """
            Scenario: a month of buying
              Do open on a2 as cara
              Do buy on a2 as cara with amount=211, way=post
              Do open on a1 as cara
              Do buy on a1 as cara with amount=300, gift=true
              Do settle on a1 as cara
              Do buy on a1 as cara with amount=290, way=drone, gift=true
              Do buy on a2 as cara with amount=33
              Do buy on a1 as cara with amount=20
              Do buy on a1 as cara with amount=280, way=courier, gift=true
              Do settle on a1 as cara
            """)).Failure!;
        Assert.Equal("invariant", f.Kind);
        // 501 is the first sum past the credit of 500, and neither purchase can be smaller alone.
        Assert.Equal(["open on a1 as cara", "buy on a1 as cara with amount=221", "buy on a1 as cara with amount=280"], f.ShortestPath);
        Assert.True(f.Shrunk!.Minimal);
    }

    [Fact]
    public async Task Another_failure_met_on_the_way_is_not_taken_for_the_first()
    {
        // Without a note the product refuses too, and for another reason: following that one would end at a put with nothing unusual.
        var model = Load(Cart);
        var driver = Fifty(model, r => r is { Action: "put" } && r.Args!["note"] == "" && r.Args["quantity"] != "1" ? new Reply { Result = "refused", Code = "note_missing" } : null);
        var f = (await Run(model, driver, """
            Scenario: x
              Do open on c1 as cara
              Do put on c1 as cara with quantity=93, wrap=box, note=door
            """)).Failure!;
        Assert.Contains("too_many", f.Message);
        var last = f.Shrunk!.Path[^1];
        Assert.Equal(("51", "plain", 1), (last.Args["quantity"], last.Args["wrap"], last.Args["note"].Length));
        Assert.True(f.Shrunk.Minimal);
    }

    [Fact]
    public async Task A_path_on_which_fewer_fields_differ_is_another_failure()
    {
        // The product counts one too many and loses the note. Without a note only the count differs.
        var product = Load(Cart.Replace("\"param.quantity\"", "\"param.quantity + 1\"").Replace("\"param.note\"", "\"''\""));
        var f = (await Run(Load(Cart), new ModelFake(product), """
            Scenario: x
              Do open on c1 as cara
              Do put on c1 as cara with quantity=93, note=door
            """)).Failure!;
        Assert.Equal(["c1.items", "c1.note"], f.Mismatches.Select(m => m.Instance));
        Assert.Equal(["open on c1 as cara", "put on c1 as cara with note=d"], f.ShortestPath);
    }

    /// <summary>The scenario reaches a paid cart by a long way, and the product then lets it be held.</summary>
    private const string Forbidden = """
        Scenario: x
          Do open on c2 as cara
          Do open on c1 as cara
          Do hold on c1 as cara
          Do resume on c1 as cara
          Do put on c1 as cara with quantity=200
          Expect refused
          Do put on c1 as cara with quantity=20
          Do pay on c1 as cara
          Do hold on c1 as cara
          Expect refused
        """;

    [Fact]
    public async Task What_the_model_does_not_allow_is_never_sent()
    {
        var model = Load(Cart);
        var fake = new ModelFake(model);
        fake.AcceptForbidden.Add("hold");
        var driver = new Before(fake, _ => null);
        var f = (await Run(model, driver, Forbidden)).Failure!;
        Assert.Equal("accepted-forbidden", f.Kind);
        Assert.Equal(["open on c1 as cara", "pay on c1 as cara", "hold on c1 as cara (expect refused)"], f.ShortestPath);
        Assert.True(driver.Resets > 2);
        var world = model.Initial;
        foreach (var r in driver.Sent)
        {
            if (r.Op == "reset") world = model.Initial;
            if (r.Op != "perform") continue;
            var step = new Step(model.MachineOf(r.Instance!).Actions.First(a => a.Name == r.Action), r.Instance!, r.Actor);
            var why = Refusals.ReasonFor(model, world, step, r.Args);
            // The two attempts the scenario itself makes, as it makes them: a count out of range, and a hold of a cart that is there and not open.
            if (why == null) world = Semantics.Apply(model, world, step.Action, step.Instance)!;
            else Assert.True(why == "param" && r.Action == "put" || why == "state" && r.Action == "hold" && world[0] != "None", $"{step} was sent, which the model forbids ({why})");
        }
    }

    [Fact]
    public async Task A_value_outside_its_domain_stays_outside_it()
    {
        var model = Load(Cart);
        var fake = new ModelFake(model);
        fake.AcceptForbidden.Add("put");
        var f = (await Run(model, fake, "Scenario: x\n  Do open on c1 as cara\n  Do put on c1 as cara with quantity=250, wrap=box\n  Expect refused bad_quantity\n")).Failure!;
        Assert.Equal(["open on c1 as cara", "put on c1 as cara with quantity=101 (expect refused bad_quantity)"], f.ShortestPath);
    }

    [Fact]
    public async Task An_attempt_that_was_refused_stays_when_the_failure_needs_it()
    {
        var model = Load(Cart);
        var fake = new ModelFake(model) { OverrideAfter = "pay" };
        fake.OverrideData["c1.items"] = 5L;
        // The refusal looks clean on another cart, and the harm shows once this one is there.
        var f = (await Run(model, fake, """
            Scenario: x
              Do open on c2 as cara
              Do hold on c2 as cara
              Do pay on c2 as cara
              Expect refused
              Do resume on c2 as cara
              Do open on c1 as cara
            """)).Failure!;
        Assert.Equal(["open on c2 as cara", "hold on c2 as cara", "pay on c2 as cara (expect refused)", "open on c1 as cara"], f.ShortestPath);
        Assert.Equal(Expected.Refused, f.Shrunk!.Path[^2].Expect);
        Assert.True(f.Shrunk.Minimal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task A_search_the_limit_ends_does_not_call_its_result_the_smallest(int limit)
    {
        var model = Load(Cart);
        var driver = Fifty(model);
        var r = await Run(model, driver, LongCart, limit);
        Assert.Equal((limit, false), (r.Failure!.Shrunk!.Attempts, r.Failure.Shrunk.Minimal));
        Assert.Equal(limit + 1, driver.Resets);
        Assert.EndsWith($"it may not be the smallest: the limit of {limit} attempts ended the search", r.Failure.Reproduced);
        var text = Reports.Text(r);
        Assert.Contains("shortened path: reset", text);
        Assert.DoesNotContain("smallest path", text);
    }

    [Fact]
    public async Task A_search_the_driver_ends_does_not_call_its_result_the_smallest()
    {
        var model = Load(Cart);
        var resets = 0;
        var driver = Fifty(model, r => r.Op == "reset" && ++resets > 3 ? Reply.Fault("the driver exited with code 1") : null);
        var f = (await Run(model, driver, LongCart)).Failure!;
        Assert.False(f.Shrunk!.Minimal);
        Assert.Contains("the driver failed during the search", f.Reproduced);
        Assert.Equal(4, driver.Resets);
    }

    [Fact]
    public async Task A_failure_that_does_not_come_back_is_reported_so_and_not_shrunk()
    {
        var model = Load(Cart);
        Before driver = null!;
        driver = new Before(new ModelFake(model), r => r.Action == "put" && driver.Resets == 1 && r.Args!["quantity"] == "93" ? new Reply { Result = "refused", Code = "busy" } : null);
        var f = (await Run(model, driver, LongCart)).Failure!;
        Assert.Null(f.Shrunk);
        Assert.StartsWith("not reproduced", f.Reproduced);
        Assert.Equal(2, driver.Resets);
        Assert.Equal("put on c1 as cara with quantity=93, wrap=ribbon, note=leave it at the door", f.ShortestPath[^1]);
    }

    [Fact]
    public async Task The_same_run_gives_the_same_path_by_the_same_attempts_and_counts_for_no_coverage()
    {
        var model = Load(Cart);
        async Task<(string, string)> Once(int limit)
        {
            var (driver, coverage) = (Fifty(model), new Coverage());
            var r = await Run(model, driver, LongCart, limit, coverage: coverage);
            return (string.Join('\n', driver.Sent.Select(s => $"{s.Op} {s.Action} {s.Instance} {string.Join(',', s.Args ?? [])}")) + r.Failure!.Reproduced, coverage.Json(StateSpace.Explore(model)));
        }
        var first = await Once(100);
        Assert.Equal(first, await Once(100));
        Assert.Equal(first.Item2, (await Once(0)).Item2);
    }

    [Theory]
    [InlineData("ab'cd", "", "'")]
    [InlineData("O'Brien", "Ann", "A'n")]
    [InlineData("'", "Ann", "'nn")]
    [InlineData("so 😀' then", "", "'")]
    public async Task A_text_is_moved_a_character_at_a_time_towards_its_default(string text, string standard, string smallest)
    {
        var model = Load(Cart.Replace("param \"note\" type=\"string\" default=\"\"", $"param \"note\" type=\"string\" default=\"{standard}\""));
        var driver = new Before(new ModelFake(model), r => r.Action == "put" && r.Args!["note"].Contains('\'') ? new Reply { Result = "refused", Code = "sql" } : null);
        var f = (await Run(model, driver, $"Scenario: x\n  Do open on c1 as cara\n  Do put on c1 as cara with note={text}\n")).Failure!;
        Assert.Equal(smallest, f.Shrunk!.Path[^1].Args["note"]);
        Assert.True(f.Shrunk.Minimal);
    }

    [Fact]
    public async Task The_command_line_gives_the_small_path_as_fields_and_takes_a_limit()
    {
        // The model lets a submitted order be cancelled, and the sample does not.
        var model = Path.Combine(_dir, "order.kdl");
        File.WriteAllText(model, Models.OrderWithoutLevels.Replace("""        move from="Draft" to="Cancelled" """.TrimEnd(), """        move from="Draft" to="Cancelled"; move from="Submitted" to="Cancelled" """.TrimEnd()));
        var scenarios = Path.Combine(_dir, "s.feature");
        File.WriteAllText(scenarios, "Scenario: x\n  Do draft on o2 as cara\n  Do draft on o1 as cara\n  Do submit on o1 as cara with note=urgent\n  Do cancel on o1 as cara\n");
        string[] run = ["run", model, scenarios, "--driver", $"dotnet {Models.OrderDriver}", "--json"];
        async Task<JsonNode> Failure(params string[] more)
        {
            var (exit, text) = await CliTests.Cli([.. run, .. more]);
            Assert.True(exit == 1, text);
            return JsonNode.Parse(text)!["scenarios"]![0]!["failure"]!;
        }
        var f = await Failure();
        Assert.Equal(["draft on o1 as cara", "submit on o1 as cara", "cancel on o1 as cara"], f["shortestPath"]!.AsArray().Select(s => s!.GetValue<string>()));
        var shrunk = f["shrunk"]!;
        Assert.True(shrunk["minimal"]!.GetValue<bool>());
        Assert.True(shrunk["attempts"]!.GetValue<int>() > 1);
        Assert.Equal("""{"machine":"Order","action":"submit","instance":"o1","actor":"cara","args":{"note":"please"},"expect":"done","code":null}""", shrunk["path"]![1]!.ToJsonString());
        Assert.False((await Failure("--shrink-limit", "1"))["shrunk"]!["minimal"]!.GetValue<bool>());
        Assert.Null((await Failure("--shrink-limit", "0"))["shrunk"]);
        Assert.Null((await Failure("--no-confirm"))["shrunk"]);
        Assert.Equal(2, (await CliTests.Cli([.. run, "--shrink-limit", "-1"])).Exit);
    }
}
