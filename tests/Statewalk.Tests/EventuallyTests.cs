using System.Text.Json.Nodes;
using Statewalk.Binders;
using Statewalk.Contract;
using Statewalk.Engine;
using Statewalk.Model;
using Statewalk.Runner;

namespace Statewalk.Tests;

/// <summary>What comes true again once no fault happens any more: eventually "name" "expression" within=N, or without a bound on every fair way.</summary>
[Collection("console")]
public sealed class EventuallyTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("statewalk-eventually-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private const string Leases = """
        model "leases"
        actor "app" role="holder"

        machine "Lease" {
            state "Free" initial=#true
            state "Held"
            instance "lease"
            action "expire" { move from="Held" to="Free"; }
        }
        machine "Worker" {
            state "Idle" initial=#true
            state "Working"
            instance "w1"
            action "claim" {
                move from="Idle" to="Working"
                requires "lease is Free"
                effect instance="lease" from="Free" to="Held"
            }
            action "renew" { move from="Working" to="Working"; }
            action "finish" {
                move from="Working" to="Idle"
                effect instance="lease" from="Held" to="Free"
            }
            action "crash" fault=#true { move from="Working" to="Idle"; }
        }
        eventually "is-released" "lease is Free" within=1

        """;

    private const string NoExpiry = """variant "no-expiry" expect="is-released" { remove "Lease.expire"; }""";

    private static Overdue? Check(string text)
    {
        var m = Models.Load(text);
        return Eventually.Check(StateSpace.Explore(m), Assert.Single(m.Eventually));
    }

    private static string With(string rule) => Leases.Replace("eventually \"is-released\" \"lease is Free\" within=1", rule);

    [Fact]
    public void Every_way_on_gets_there_and_a_step_that_changes_nothing_is_none() => Assert.Null(Check(Leases));

    [Fact]
    public void The_longest_way_counts_not_the_shortest()
    {
        Assert.Null(Check(With("eventually \"rest\" \"lease is Free and w1 is Idle\" within=2")));
        var late = Check(With("eventually \"rest\" \"lease is Free and w1 is Idle\" within=1"))!;
        Assert.Equal("claim on w1", Assert.Single(late.Path).ToString());
        Assert.Equal(["expire on lease", "finish on w1"], late.Way.Select(s => s.ToString()));
        Assert.Equal("it takes 2 steps", late.Why);
    }

    [Fact]
    public void A_world_only_a_fault_leads_out_of_has_no_way_on()
    {
        var stuck = Check(Leases.Replace("action \"expire\"", "action \"expire\" fault=#true"))!;
        Assert.Equal(["claim on w1", "crash on w1"], stuck.Path.Select(s => s.ToString()));
        Assert.Empty(stuck.Way);
        Assert.Equal("nothing goes on from there", stuck.Why);
    }

    [Fact]
    public void A_circle_that_can_go_on_without_it_is_reported_since_no_fairness_is_assumed()
    {
        var circle = Check(Leases.Replace("state \"Working\"", "state \"Working\"\n state \"Asking\"")
            .Replace("action \"renew\"", "action \"ask\" { move from=\"Idle\" to=\"Asking\"; }\n action \"give-up\" { move from=\"Asking\" to=\"Idle\"; }\n action \"renew\""))!;
        Assert.Equal(["claim on w1", "crash on w1"], circle.Path.Select(s => s.ToString()));
        Assert.Equal(["ask on w1", "give-up on w1"], circle.Way.Select(s => s.ToString()));
        Assert.StartsWith("it comes back to ", circle.Why);
    }

    [Fact]
    public void Where_the_model_has_no_more_instances_it_is_the_model_that_ends()
    {
        const string jobs = """
            model "jobs"
            actor "a" role="r"
            machine "Job" {
                state "None" initial=#true unborn=#true
                state "Here"
                instance "j1"
                action "new" creates=#true { move from="None" to="Here"; }
            }
            eventually "room" "count(Job, None) >= 1" within=1
            """;
        Assert.Null(Check(jobs));
        Assert.Equal("nothing goes on from there", Check(jobs.Replace("creates=#true", ""))!.Why);
    }

    [Theory]
    [InlineData("eventually \"e\" \"lease is Free\" within=0", "within=N is the most steps")]
    [InlineData("eventually \"e\" \"lease is Free\" within=#null", "within=N is the most steps")]
    [InlineData("eventually \"e\" within=2", "an eventually needs a name and an expression")]
    [InlineData("eventually \"e\" \"lease is Free\" within=2 bound=#true", "unknown property 'bound'")]
    [InlineData("eventually \"e\" \"lease is Gone\" within=2", "eventually 'e'")]
    [InlineData("eventually \"e\" \"lease.n == 1\" within=2", "eventually 'e'")]
    [InlineData("eventually \"e\" \"lease is Free\" within=2\ninvariant \"e\" \"lease is Free\"", "'e'")]
    public void One_that_says_nothing_is_refused_at_load(string rule, string problem) =>
        Assert.Contains(problem, Assert.Throws<ModelException>(() => Models.Load(With(rule))).Message);

    [Fact]
    public void A_fault_is_not_what_follows() =>
        Assert.Contains("fault=#true has no meaning", Assert.Throws<ModelException>(() => Models.Load(Leases.Replace("fault=#true { move from=\"Working\"", "fault=#true follows=#true { requires \"lease is Held\"; move from=\"Working\""))).Message);

    private async Task<(int Exit, string Out)> Cli(params string[] args)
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

    private string File(string text)
    {
        var path = Path.Combine(_dir, "leases.kdl");
        System.IO.File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public async Task Check_prints_the_way_and_holds_a_variant_to_it()
    {
        var right = File(Leases + NoExpiry);
        var (exit, text) = await Cli("check", right, "--variants", "--out", _dir);
        Assert.True(exit == 0, text);
        Assert.Contains("0 invariants, 1 eventually", text);
        Assert.Contains("variant no-expiry: breaks is-released, as expected", text);
        Assert.Contains("and on without it: nothing goes on from there", text);

        var (wrong, json) = await Cli("check", File(With("eventually \"rest\" \"lease is Free and w1 is Idle\" within=1")), "--out", _dir, "--json");
        Assert.Equal(1, wrong);
        var v = Assert.Single(JsonNode.Parse(json)!["violations"]!.AsArray())!;
        Assert.Equal(("eventually", "rest", "it takes 2 steps"), (v["kind"]!.GetValue<string>(), v["rule"]!.GetValue<string>(), v["why"]!.GetValue<string>()));
        Assert.Equal(2, v["way"]!.AsArray().Count);

        // A variant that changes only how long it may take is one too.
        Assert.Equal(0, (await Cli("check", File(With("eventually \"rest\" \"lease is Free and w1 is Idle\" within=2") + "variant \"hurry\" expect=\"rest\" { change \"rest\" { within 1; }; }"), "--variants", "--out", _dir)).Exit);
        // One that does not break it fails.
        Assert.Equal(1, (await Cli("check", File(Leases + "variant \"v\" expect=\"is-released\" { remove \"Worker.renew\"; }"), "--variants", "--out", _dir)).Exit);
    }

    [Fact]
    public async Task A_driver_is_tested_with_the_variant_that_breaks_it()
    {
        var model = Models.Load(Leases + NoExpiry);
        var test = new VariantTest(model, null, null, name => ModelLoader.Parse(Leases + NoExpiry, "test.kdl", name));
        var c = Assert.Single(test.Cases);
        Assert.Equal(Outcome.Passed, (await test.RunAsync(c, new ModelFake(model), new RunOptions())).Outcome);
    }

    [Fact]
    public void The_contract_says_it_only_where_there_is_one()
    {
        var m = Models.Load(Leases);
        Assert.Contains("is-released: lease is Free, in at most 1 step", ContractView.Text(m));
        Assert.Contains("[fault]", ContractView.Text(m));
        Assert.Equal(1, ContractView.Json(m)["eventually"]![0]!["within"]!.GetValue<long>());
        Assert.False(ContractView.Json(Models.Load(With(""))).ContainsKey("eventually"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("instance \"d2\"")]
    public void A_creation_that_is_a_fault_makes_no_capacity(string more) => Assert.Equal("nothing goes on from there", Check($$"""
        model "dup"
        actor "a" role="r"
        machine "Lock" { state "Free" initial=#true; state "Held"; instance "lock"; }
        machine "Dup" {
            state "None" initial=#true unborn=#true
            state "Here"
            instance "d1"
            {{more}}
            action "arrive" creates=#true fault=#true {
                move from="None" to="Here"
                effect instance="lock" from="Free" to="Held"
            }
        }
        eventually "is-released" "lock is Free" within=1
        """)!.Why);

    [Fact]
    public async Task A_binder_is_tested_by_its_own_path_to_where_it_breaks()
    {
        // The shortest path of the whole variant is the admin's, whom this binder does not perform.
        var text = Leases.Replace("machine \"Worker\"", """
            machine "Admin" {
                state "Off" initial=#true
                state "On"
                instance "a1"
                action "take" { move from="Off" to="On"; requires "lease is Free"; effect instance="lease" from="Free" to="Held"; }
                action "drop" { move from="On" to="Off"; effect instance="lease" from="Held" to="Free"; }
                action "admin-crash" fault=#true { move from="On" to="Off"; }
            }
            machine "Worker"
            """) + NoExpiry;
        var model = Models.Load(text);
        var binder = BinderFile.Parse("""binder "db" driver="d" { performs "Worker.*" "Lease.*"; observes "Worker" "Lease" "Admin"; }""", "binders.kdl", model).Binders[0];
        var test = new VariantTest(model, binder, null, name => ModelLoader.Parse(text, "test.kdl", name));
        var c = Assert.Single(test.Cases);
        Assert.Equal("expire on lease as app", c.At);
        Assert.Equal(Outcome.Passed, (await test.RunAsync(c, new ModelFake(model), new RunOptions { Binder = binder })).Outcome);
    }
}
