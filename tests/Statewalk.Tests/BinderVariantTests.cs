using System.Text.Json.Nodes;
using Statewalk.Binders;
using Statewalk.Driver;
using Statewalk.Model;
using Statewalk.Runner;

namespace Statewalk.Tests;

/// <summary>A driver is tested with a model that is wrong on purpose: it must tell each variant from the product.</summary>
public class BinderVariantTests
{
    private const string Desk = """
        model "desk"
        actor "ann" role="clerk"
        actor "eve" role="guest"
        actor "sky" role="weather"

        machine "Desk" {
            state "Free" initial=#true
            state "Busy"
            instance "desk"
        }
        machine "Job" {
            state "New" initial=#true
            state "Open"
            state "Done" terminal=#true
            field "spent" type="int" initial=0 bound=20
            instance "a"
            instance "b"
            action "open" {
                move from="New" to="Open"
                roles "clerk"
                requires "desk is Free"
                effect instance="desk" from="Free" to="Busy"
            }
            action "work" {
                move from="Open" to="Open" {
                    add "spent" "param.hours" cap=10
                }
                roles "clerk"
                param "hours" type="int" min=1 max=4 default=1
            }
            action "close" {
                move from="Open" to="Done"
                roles "clerk"
                effect instance="desk" from="Busy" to="Free"
            }
            action "storm" environment=#true {
                move from="Open" to="Done"
                roles "weather"
                requires "desk is Busy"
                effect instance="desk" from="Busy" to="Free"
            }
            invariant "within-limit" "spent <= 10"
        }
        invariant "one-open" "count(Job, Open) <= 1"
        invariant "open-is-busy" "count(Job, Open) == 1 => desk is Busy"

        """;

    private const string NoGuard = """variant "no-guard" expect="one-open" { remove "Job.open" "requires"; }""";
    private const string NoEffect = """variant "desk-stays-free" expect="open-is-busy" { remove "Job.open" "effect"; }""";
    private const string NoCap = """variant "no-cap" expect="within-limit" { remove "Job.work" "move" from="Open"; add "Job.work" { move from="Open" to="Open" { add "spent" "param.hours" cap=12; }; }; }""";

    private static async Task<ScenarioResult> Test(string variant, IDriver? driver = null, BinderDef? binder = null, Func<string, string>? edit = null, string[]? ready = null)
    {
        var text = (edit?.Invoke(Desk) ?? Desk) + variant;
        var model = Models.Load(text);
        var test = new VariantTest(model, binder, null, name => ModelLoader.Parse(text, "test.kdl", name));
        return await test.RunAsync(Assert.Single(test.Cases), driver ?? new ModelFake(model), new RunOptions { Ready = ready });
    }

    private static Model.Model Right => Models.Load(Desk);

    /// <summary>Never looks at the product: it says of every step what the request says is expected of it.</summary>
    private sealed class Parrot(Model.Model model) : IDriver
    {
        private readonly Dictionary<string, string> _says = [];

        public Task<Reply> SendAsync(Request r, CancellationToken ct = default)
        {
            switch (r.Op)
            {
                case "reset":
                    foreach (var i in model.Instances) _says[i.Name] = i.Initial;
                    break;
                case "observe":
                    return Task.FromResult(new Reply { Result = "ok", State = _says[r.Instance!] });
                case "perform":
                    foreach (var c in r.Expect ?? []) _says[c.Instance] = c.To;
                    return Task.FromResult(new Reply { Result = r.Expect == null ? "refused" : "done" });
            }
            return Task.FromResult(new Reply { Result = "ok" });
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData(NoGuard, "the product refused open on b as ann")]
    [InlineData(NoEffect, "the observed state differs from the model after open on a as ann")]
    public async Task A_driver_that_looks_at_the_product_sees_each_variant(string variant, string seen)
    {
        var r = await Test(variant);
        Assert.Equal(Outcome.Passed, r.Outcome);
        Assert.Contains(seen, r.Performed[^1]);
    }

    [Theory]
    [InlineData(NoGuard, "open on b as ann")]
    [InlineData(NoEffect, "open on a as ann")]
    public async Task A_driver_that_repeats_what_is_expected_is_blind(string variant, string at)
    {
        var r = await Test(variant, new Parrot(Right));
        Assert.Equal((Outcome.Failed, "blind", at), (r.Outcome, r.Failure!.Kind, r.Failure.AtStep));
    }

    /// <summary>Repeats what is expected as its public reading, beside an inside reading of the real product.</summary>
    private sealed class ParrotWithProbe(Model.Model model) : IDriver
    {
        private readonly Parrot _says = new(model);
        private readonly ModelFake _product = new(model);

        public async Task<Reply> SendAsync(Request r, CancellationToken ct = default)
        {
            var real = await _product.SendAsync(r, ct);
            var said = await _says.SendAsync(r, ct);
            return r.Op == "observe" ? said with { Probe = new InsideReading(real.State) } : said;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    // The probe sees what differs, and the driver is blind all the same: only the public reading decides.
    [Fact]
    public async Task A_probe_does_not_make_a_blind_driver_see()
    {
        var r = await Test(NoEffect, new ParrotWithProbe(Right));
        Assert.Equal((Outcome.Failed, "blind"), (r.Outcome, r.Failure!.Kind));
        Assert.Equal(new Disagreement("desk", "Free", "Busy", "after open on a as ann"), Assert.Single(r.Disagreements));
    }

    [Fact]
    public async Task Data_past_its_limit_is_seen_by_a_driver_that_reads_the_field_and_by_no_other()
    {
        var seen = await Test(NoCap);
        Assert.Equal(Outcome.Passed, seen.Outcome);
        Assert.Contains("the observed data differs", seen.Performed[^1]);
        var fake = new ModelFake(Right);
        fake.HideFields.Add("spent");
        var blind = await Test(NoCap, fake);
        Assert.Equal((Outcome.Failed, "blind"), (blind.Outcome, blind.Failure!.Kind));
    }

    [Fact]
    public async Task Data_that_hangs_on_what_the_product_reports_may_hide_the_difference_and_is_then_not_checked()
    {
        string Reported(string t) => t.Replace("param \"hours\" type=\"int\" min=1", "report \"hours\" type=\"int\" min=1").Replace("param.hours", "reported.hours");
        ModelFake Fake(long hours) => new(Models.Load(Reported(Desk))) { Report = { ["hours"] = hours } };
        var variant = Reported(NoCap);
        var hidden = await Test(variant, Fake(1), edit: Reported);
        Assert.Equal((Outcome.NotChecked, true), (hidden.Outcome, hidden.Failure!.Message.Contains("what the product reports")));
        Assert.Equal(Outcome.Passed, (await Test(variant, Fake(4), edit: Reported)).Outcome);
    }

    [Theory]
    [InlineData("")]
    [InlineData("remove \"Job.within-limit\"; remove \"Job.spent\"; ")]
    public async Task A_refusal_code_is_nothing_seen_of_the_product_and_an_action_put_back_brings_no_data(string fields)
    {
        // The step out is sent with nothing expected, and the driver answers refused with no code.
        string Coded(string t) => t.Replace("param \"hours\"", "refusal \"no-work\"\n param \"hours\"")
            .Replace("move from=\"Open\" to=\"Open\" {\n                    add \"spent\" \"param.hours\" cap=10\n                }", "move from=\"Open\" to=\"Open\"\n                add \"spent\" \"param.hours\" cap=10");
        Assert.Contains("no-work", Coded(Desk));
        var r = await Test($$"""variant "stuck" expect="deadlock" { remove "Job.work"; remove "Job.close"; remove "Job.storm"; {{fields}} }""", new Parrot(Right), edit: Coded);
        Assert.Equal((Outcome.Failed, "blind"), (r.Outcome, r.Failure!.Kind));
    }

    [Theory]
    // The runner goes on from what it observed: 1, so the variant's second step is 3, within one of the product's 2.
    [InlineData("add \"spent\" \"1\" cap=10", "add \"spent\" \"2\" cap=12", 1, Outcome.NotChecked)]
    // The model does not know what the product will report; this one reports the variant's own 9, which breaks no rule yet.
    [InlineData("set \"spent\" \"reported.hours\"", "add \"spent\" \"9\" cap=12", 0, Outcome.NotChecked)]
    [InlineData("set \"spent\" \"1\"", "set \"spent\" \"11\"", 1, Outcome.Passed)]
    public async Task What_a_right_product_may_hide_does_not_make_the_driver_blind(string right, string wrong, int tolerance, Outcome outcome)
    {
        string Edit(string t) => t.Replace("add \"spent\" \"param.hours\" cap=10", right).Replace("initial=0 bound=20", $"initial=0 bound=20 tolerance={tolerance}")
            .Replace("param \"hours\" type=\"int\" min=1 max=4", "report \"hours\" type=\"int\" min=1 max=9");
        var variant = $$"""variant "v" expect="within-limit" { remove "Job.work" "move" from="Open"; add "Job.work" { move from="Open" to="Open" { {{wrong}}; }; }; }""";
        var r = await Test(variant, new ModelFake(Models.Load(Edit(Desk))) { Report = { ["hours"] = 9 } }, edit: Edit);
        Assert.True(outcome == r.Outcome, $"{r.Outcome}: {r.Failure?.Message}");
    }

    [Fact]
    public async Task A_product_that_is_wrong_itself_says_nothing_of_the_driver()
    {
        var fake = new ModelFake(Right);
        fake.AcceptForbidden.Add("open");
        var r = await Test(NoGuard, fake);
        Assert.Equal((Outcome.Failed, "accepted-forbidden"), (r.Outcome, r.Failure!.Kind));
        Assert.StartsWith("the path does not even run as the model has it", r.Failure.Message);
        // The variant is not tried on it: what came of that would prove nothing.
        Assert.Equal(1, fake.Resets);
    }

    [Fact]
    public async Task An_attempt_the_driver_has_no_way_to_make_is_not_checked()
    {
        var fake = new Buttonless(new ModelFake(Right));
        var r = await Test(NoGuard, fake, new BinderDef("page", "p", null, ["Job.*"], ["Job", "Desk"]));
        Assert.Equal((Outcome.NotChecked, "not-testable"), (r.Outcome, r.Failure!.Kind));
    }

    private sealed class Buttonless(IDriver inner) : IDriver
    {
        public Task<Reply> SendAsync(Request r, CancellationToken ct = default) =>
            r is { Op: "perform", Instance: "b" } ? Task.FromResult(new Reply { Result = "unsupported", Message = "no button" }) : inner.SendAsync(r, ct);

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    [Theory]
    [InlineData("""remove "Job.work"; remove "Job.close"; remove "Job.storm";""")]
    [InlineData("""add "Job.work" { requires "desk is Free"; }; add "Job.close" { requires "desk is Free"; }; remove "Job.storm";""")]
    public async Task Where_a_variant_is_stuck_the_way_out_the_product_takes_is_the_difference(string edits)
    {
        var variant = $$"""variant "stuck" expect="deadlock" { {{edits}} }""";
        var r = await Test(variant);
        Assert.Equal(Outcome.Passed, r.Outcome);
        Assert.Contains("the product performed work on a as ann, which the model forbids", r.Performed[^1]);
        var blind = await Test(variant, new Refuser(new ModelFake(Right)));
        Assert.Equal((Outcome.Failed, "blind"), (blind.Outcome, blind.Failure!.Kind));
    }

    /// <summary>Says refused to a step nobody expects anything of, whatever the product does.</summary>
    private sealed class Refuser(IDriver inner) : IDriver
    {
        public Task<Reply> SendAsync(Request r, CancellationToken ct = default) =>
            r is { Op: "perform", Expect: null } ? Task.FromResult(new Reply { Result = "refused" }) : inner.SendAsync(r, ct);

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    [Theory]
    [InlineData("""variant "v" expect="one-open" { add "Job" { action "force" { move from="New" to="Open"; roles "clerk"; }; }; }""", "the variant adds it")]
    [InlineData("""variant "v" expect="one-open" { add "Desk" { instance "desk2"; }; remove "Job.open" "requires"; }""", "other instances")]
    [InlineData("""variant "v" expect="open-is-busy" { change "open-is-busy" from="count(Job, Open) == 1 => desk is Busy" to="desk is Busy"; }""", "nothing that the model does not")]
    [InlineData("""variant "v" expect="open-is-busy" { change "Desk.Free" { initial #null; }; change "Desk.Busy" { initial #true; }; change "open-is-busy" from="count(Job, Open) == 1 => desk is Busy" to="desk is Free"; }""", "differs from the start")]
    [InlineData("""variant "v" expect="within-limit" { remove "Job.work" "param" "hours"; remove "Job.work" "move" from="Open"; add "Job.work" { move from="Open" to="Open" { add "spent" "4" cap=12; }; }; }""", "other parameters")]
    [InlineData("""variant "v" expect="within-limit" { remove "Job.work" "param" "hours"; add "Job.work" { param "hours" type="int" min=1 max=12 default=1; }; remove "Job.work" "move" from="Open"; add "Job.work" { move from="Open" to="Open" { add "spent" "param.hours" cap=12; }; }; }""", "names no refusal for a value of 'hours'")]
    public async Task What_the_product_cannot_be_asked_is_not_checked_and_says_why(string variant, string why)
    {
        var fake = new ModelFake(Right);
        var r = await Test(variant, fake);
        Assert.Equal((Outcome.NotChecked, "not-testable"), (r.Outcome, r.Failure!.Kind));
        Assert.Contains(why, r.Failure.Message);
        Assert.Empty(fake.Requests);
    }

    [Fact]
    public async Task A_guard_that_is_the_models_own_bound_is_nothing_the_product_refuses()
    {
        var r = await Test(NoGuard, edit: t => t.Replace("requires \"desk is Free\"", "requires \"desk is Free\" bound=#true"));
        Assert.Contains("only by its own bound", r.Failure!.Message);
    }

    private static string Vanishing(string t) => t
        .Replace("state \"Done\" terminal=#true", "state \"Done\" terminal=#true\n state \"Lost\" terminal=#true")
        .Replace("action \"storm\"", "action \"vanish\" environment=#true {\n move from=\"New\" to=\"Lost\"\n roles \"weather\"\n requires \"desk is Busy\"\n }\n action \"storm\"")
        + "invariant \"lost-only-while-busy\" \"a is Lost => not (b is New)\"\n";

    private const string VanishesAnyTime = """variant "v" expect="lost-only-while-busy" { remove "Job.vanish" "requires"; }""";
    private const string Bursts = """variant "v" expect="one-open" { add "Job" { action "burst" environment=#true { move from="New" to="Open"; roles "weather"; }; }; }""";

    [Theory]
    [InlineData(VanishesAnyTime, "Job.vanish on a")]
    [InlineData(Bursts, "Job.burst on b")]
    public async Task A_step_of_the_products_own_that_only_the_variant_has_is_seen_by_a_driver_that_would_report_it(string variant, string step)
    {
        var action = step.Split(' ')[0];
        ReadyTests.Telling Says(params ReadyStep[] ready) => new(new ModelFake(Models.Load(Vanishing(Desk))), _ => [.. ready]);
        var seen = await Test(variant, Says(), edit: Vanishing, ready: [action]);
        Assert.True(seen.Outcome == Outcome.Passed, seen.Failure?.Message);
        Assert.Equal($"seen: the product is not about to take {step}, which the variant has there", seen.Performed[^1]);

        // A driver that does not claim to report it has shown nothing by leaving it out.
        var unclaimed = await Test(variant, Says(), edit: Vanishing, ready: ["Job.storm"]);
        Assert.Equal((Outcome.NotChecked, true), (unclaimed.Outcome, unclaimed.Failure!.Message.Contains("(capability 'ready')")));

        // A product that is about to take it is wrong itself.
        var wrong = await Test(variant, Says(new ReadyStep("Job", action[4..], step[^1..])), edit: Vanishing, ready: [action]);
        Assert.Equal((Outcome.Failed, "extra-step"), (wrong.Outcome, wrong.Failure!.Kind));
    }

    [Fact]
    public async Task What_the_world_does_is_nothing_the_product_refuses()
    {
        var r = await Test(VanishesAnyTime, edit: Vanishing);
        Assert.Equal(Outcome.NotChecked, r.Outcome);
        Assert.Contains("the model forbids vanish on a as sky there, and what the world does cannot be refused", r.Failure!.Message);
    }

    [Theory]
    [InlineData("Job.open", "Job,Desk", NoCap, "nothing binder 'part' performs leads to where it breaks")]
    [InlineData("Job.open", "Job", NoEffect, "it shows only in Desk, which binder 'part' does not observe")]
    public async Task A_binder_is_asked_only_what_it_performs_and_observes(string performs, string observes, string variant, string why)
    {
        var r = await Test(variant, binder: new BinderDef("part", "p", null, performs.Split(','), observes.Split(',')));
        Assert.Equal(Outcome.NotChecked, r.Outcome);
        Assert.Contains(why, r.Failure!.Message);
    }

    [Fact]
    public async Task The_driver_is_asked_for_the_model_and_never_for_a_variant()
    {
        var fake = new ModelFake(Right);
        await Test(NoGuard, fake);
        Assert.Equal(["desk"], fake.Requests.Where(r => r.Model != null).Select(r => r.Model).Distinct());
    }
}

/// <summary>The same through the command line, against the sample's real driver process.</summary>
[Collection("console")]
public class BinderVariantCliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("statewalk-binder-variants-").FullName;
    private readonly string _model;
    private readonly string _driver;

    public BinderVariantCliTests()
    {
        _model = Path.Combine(_dir, "order.kdl");
        File.WriteAllText(_model, Models.OrderWithoutLevels + "\nvariant \"no-way-back\" expect=\"deadlock\" {\n    change \"Order.draft\" { creates #null; }\n    remove \"Order.revise\"\n    remove \"Order.cancel\" \"move\" from=\"Rejected\"\n}\n");
        _driver = "dotnet " + Path.Combine(Models.RepoRoot, "samples", "order", "Order.Driver", "bin", AppContext.BaseDirectory.Contains("Release") ? "Release" : "Debug", "net10.0", "Order.Driver.dll");
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static async Task<(int Exit, string Out)> Cli(params string[] args)
    {
        var (stdout, stderr) = (Console.Out, Console.Error);
        var o = new StringWriter();
        Console.SetOut(o);
        Console.SetError(new StringWriter());
        try { return (await Program.Main(args), o.ToString()); }
        finally
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
        }
    }

    [Fact]
    public async Task A_binder_and_a_plain_driver_are_tested_the_same_way()
    {
        var binders = Path.Combine(_dir, "binders.kdl");
        File.WriteAllText(binders, $"binder \"api\" driver=\"{_driver.Replace("\\", "\\\\")} api\" {{\n    performs \"Order.*\"\n    observes \"Order\"\n}}\n");
        foreach (var how in new string[][] { ["--binders", binders, "--binder", "api"], ["--driver", _driver + " api"] })
        {
            var (exit, text) = await Cli(["run", _model, "--variants", .. how, "--json"]);
            Assert.Equal(0, exit);
            var s = Assert.Single(JsonNode.Parse(text)!["scenarios"]!.AsArray())!;
            Assert.Equal(("variant no-way-back: deadlock", "pass"), (s["name"]!.GetValue<string>(), s["outcome"]!.GetValue<string>()));
        }
    }

    [Fact]
    public async Task A_model_without_variants_starts_no_driver_and_options_that_mean_nothing_here_are_refused()
    {
        var (exit, text) = await Cli("run", Models.Sample("samples/order/order.kdl"), "--variants", "--driver", "exit 9");
        Assert.Equal((0, true), (exit, text.Contains("declares no variants")));
        foreach (var bad in new string[][] { ["--variant", "no-way-back"], ["--coverage", "c.json"], ["--refusals"], ["--jobs", "2"], ["more.feature"] })
            Assert.Equal(2, (await Cli(["run", _model, "--variants", "--driver", "exit 9", .. bad])).Exit);
        Assert.Equal(2, (await Cli("run", _model, "--variants")).Exit);
    }
}
