using System.Text.Json.Nodes;
using Statewalk.Contract;
using Statewalk.Engine;
using Statewalk.Export;
using Statewalk.Model;
using Statewalk.Tlc;

namespace Statewalk.Tests;

/// <summary>An eventually without within= on ways that are fair: fair="weak" and fair="strong", in the search and in TLC.</summary>
[Collection("console")]
public sealed class FairnessTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("statewalk-fairness-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>Somebody asks again and again while a lease waits to run out. {0}: what the expiry declares, {1}: its guard.</summary>
    private static string Lease(string fair = "", string requires = "", string rule = "lease is Free", string more = "") => $$"""
        model "leases"
        actor "app" role="holder"
        machine "Lease" {
            state "Held" initial=#true
            state "Free"
            instance "lease"
            action "expire" {{fair}} { move from="Held" to="Free"; {{requires}} }
        }
        machine "Worker" {
            state "Idle" initial=#true
            state "Asking"
            instance "w1"
            action "ask" { move from="Idle" to="Asking"; }
            action "give-up" { move from="Asking" to="Idle"; }
            {{more}}
        }
        eventually "is-released" "{{rule}}"

        """;

    private const string WhenIdle = "requires \"w1 is Idle\"";

    /// <summary>What each says of the one rule: a model, and how its way ends where it breaks. The second word of a key says what decides.</summary>
    public static TheoryData<string, string, string?> Cases => new()
    {
        { "nobody is owed a turn", Lease(), "it comes back to" },
        { "weak is enough while it stays possible", Lease("fair=\"weak\""), null },
        { "weak is too little for what is possible now and then", Lease("fair=\"weak\"", WhenIdle), "it comes back to" },
        { "strong is enough for that", Lease("fair=\"strong\"", WhenIdle), null },
        { "strong is no help to what is never possible", Lease("fair=\"strong\"", "requires \"w1 is Idle and w1 is Asking\""), "it comes back to" },
        // A way may keep away from where a strongly fair step is possible.
        { "strong is no help where a way around it goes on", Lease("fair=\"strong\"", "requires \"w1 is Gone\"", more: "state \"Gone\"; action \"go\" { move from=\"Asking\" to=\"Gone\"; }; action \"return\" { move from=\"Gone\" to=\"Idle\"; }"), "it comes back to" },
        { "a turn that leads there makes the other possible", Lease("fair=\"strong\"", "requires \"w1 is Gone\"", more: "state \"Gone\"; action \"go\" fair=\"strong\" { move from=\"Asking\" to=\"Gone\"; }; action \"return\" { move from=\"Gone\" to=\"Idle\"; }"), null },
        { "nothing is left to go on", Lease(rule: "w1 is Gone", more: "state \"Gone\"; action \"stop\" fair=\"strong\" { move from=\"Idle\" to=\"Over\"; }; state \"Over\"").Replace("action \"expire\"", "action \"expire\" fair=\"weak\""), "nothing goes on from there" },
        // A fault may happen for ever, and is not owed a turn: the rule speaks of the time when it has stopped.
        { "a fault that undoes it stops in the end", Lease("fair=\"weak\"", more: "action \"steal\" fault=#true { move from=\"Idle\" to=\"Asking\"; effect instance=\"lease\" from=\"Free\" to=\"Held\"; }"), null },
        { "only a fault leads out", Lease("fault=#true").Replace("action \"give-up\" { move from=\"Asking\" to=\"Idle\"; }", ""), "nothing goes on from there" },
        { "a step that changes nothing is none", Lease("fair=\"weak\"", WhenIdle, more: "action \"wait\" fair=\"weak\" { move from=\"Idle\" to=\"Idle\"; }"), "it comes back to" },
    };

    private static Overdue? Check(string text)
    {
        var m = Models.Load(text);
        return Eventually.Check(StateSpace.Explore(m), Assert.Single(m.Eventually));
    }

    private static bool NoTlc => !OperatingSystem.IsLinux() || !TlcOwnershipTests.OnPath("docker");

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Check_and_TLC_judge_a_rule_without_a_bound_alike(string says, string text, string? why)
    {
        var broken = Check(text);
        if (why == null) Assert.True(broken == null, $"{says}: {broken?.Why}");
        else Assert.True(broken?.Why.StartsWith(why, StringComparison.Ordinal), $"{says}: {broken?.Why}");
        if (NoTlc) return;
        var tlc = await TlcRunner.RunAsync(Models.Load(text), _dir);
        Assert.True(tlc.Completed && tlc.NotJudged.Count == 0, tlc.Output);
        Assert.Equal(why == null ? [] : ["Ev_is_released"], tlc.Findings.Where(f => f.Kind == "eventually").Select(f => f.Rule));
        Assert.All(tlc.Findings.Where(f => f.Kind == "eventually"), f => Assert.Equal(why!.StartsWith("nothing", StringComparison.Ordinal), f.BackTo == 0));
    }

    [Fact]
    public void The_way_that_breaks_it_gives_every_declared_turn()
    {
        var text = Lease("fair=\"strong\"", "requires \"w1 is Gone\"", rule: "lease is Free and w1 is Gone", more: "state \"Gone\"; action \"go\" { move from=\"Asking\" to=\"Gone\"; }; action \"return\" { move from=\"Gone\" to=\"Idle\"; }; action \"look\" fair=\"strong\" { move from=\"Idle\" to=\"Looking\"; }; state \"Looking\"; action \"looked\" { move from=\"Looking\" to=\"Idle\"; }");
        var way = Check(text)!;
        // The shortest circle is ask and give-up, and it passes over the look that is possible each time.
        Assert.Equal(["ask on w1", "give-up on w1", "look on w1", "looked on w1"], way.Way.Select(s => s.ToString()));
        Assert.EndsWith(", and is fair", way.Why);
    }

    /// <summary>The bound counts the longest way, whoever takes it, so fairness does not shorten it.</summary>
    [Fact]
    public void A_bound_ignores_fairness() =>
        Assert.StartsWith("it comes back to", Check(Lease("fair=\"strong\"").Replace("\"lease is Free\"", "\"lease is Free\" within=5"))!.Why);

    [Fact]
    public void A_machine_declares_it_for_its_actions_and_an_action_has_the_last_word()
    {
        var m = Models.Load(Lease(more: "action \"call\" fair=\"strong\" { move from=\"Idle\" to=\"Asking\"; }; action \"crash\" fault=#true { move from=\"Asking\" to=\"Idle\"; }").Replace("machine \"Worker\"", "machine \"Worker\" fair=\"weak\""));
        Assert.Equal([Fairness.None, Fairness.Weak, Fairness.Weak, Fairness.Strong, Fairness.None], m.Actions.Select(a => a.Fair));
    }

    [Theory]
    [InlineData("action \"ask\"", "action \"ask\" fair=\"often\"", "fair= is \"weak\"")]
    [InlineData("action \"ask\"", "action \"ask\" fair=#true", "fair= is \"weak\"")]
    [InlineData("action \"ask\"", "action \"ask\" fault=#true fair=\"weak\"", "a fault is never owed a turn")]
    [InlineData("machine \"Worker\"", "machine \"Worker\" fair=\"never\"", "machine 'Worker': fair= is \"weak\"")]
    [InlineData("machine \"Worker\"", "machine \"Lock\" fair=\"weak\" { state \"Open\" initial=#true; instance \"l\"; }\nmachine \"Worker\"", "machine 'Lock': fair= has no meaning")]
    [InlineData("machine \"Worker\"", "record \"Note\" fair=\"weak\" { field \"n\" type=\"int\"; }\nmachine \"Worker\"", "record 'Note': fair= has no meaning")]
    [InlineData("action \"ask\" {", "action \"ask\" follows=#true fair=\"weak\" { requires \"lease is Free\";", "fair= has no meaning")]
    public void One_that_means_nothing_is_refused_at_load(string from, string to, string problem) =>
        Assert.Contains(problem, Assert.Throws<ModelException>(() => Models.Load(Lease().Replace(from, to))).Message);

    [Fact]
    public async Task Check_says_what_the_result_relies_on()
    {
        var file = Path.Combine(_dir, "leases.kdl");
        File.WriteAllText(file, Lease("fair=\"weak\"") + "variant \"impatient\" expect=\"is-released\" { change \"Lease.expire\" { fair #null; }; }");
        var (exit, text) = await CliTests.Cli("check", file, "--variants", "--out", _dir);
        Assert.True(exit == 0, text);
        Assert.Contains("assumed for is-released: something goes on as long as it can; weak fairness of Lease.expire", text);
        Assert.Contains("variant impatient: assumed for is-released: something goes on as long as it can; no fairness", text);

        var (_, json) = await CliTests.Cli("check", file, "--variants", "--out", _dir, "--json");
        var report = JsonNode.Parse(json)!;
        Assert.Equal("""{"eventually":["is-released"],"strong":[],"weak":["Lease.expire"]}""", report["assumed"]!.ToJsonString());
        Assert.Empty(report["variants"]![0]!["assumed"]!["weak"]!.AsArray());

        // Nothing relies on it where every rule has a bound, and the report stays as it was.
        File.WriteAllText(file, Lease("fair=\"weak\"").Replace("\"lease is Free\"", "\"lease is Free or w1 in (Idle, Asking)\" within=5"));
        (_, json) = await CliTests.Cli("check", file, "--out", _dir, "--json");
        Assert.False(JsonNode.Parse(json)!.AsObject().ContainsKey("assumed"));
        Assert.Contains(JsonNode.Parse(json)!["warnings"]!.AsArray(), w => w!.GetValue<string>().StartsWith("fair= changes nothing", StringComparison.Ordinal));
    }

    [Fact]
    public void The_contract_says_it_too()
    {
        var m = Models.Load(Lease("fair=\"strong\""));
        Assert.Contains("expire [strong fairness]", ContractView.Text(m));
        Assert.Contains("is-released: lease is Free, with no bound", ContractView.Text(m));
        Assert.Contains("assumed for is-released: something goes on as long as it can; strong fairness of Lease.expire", ContractView.Text(m));
        var json = ContractView.Json(m);
        Assert.Null(json["eventually"]![0]!["within"]);
        Assert.Equal("strong", json["machines"]![0]!["actions"]![0]!["fair"]!.GetValue<string>());
        Assert.False(json["machines"]![1]!["actions"]![0]!.AsObject().ContainsKey("fair"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("field \"word\" one-of=\"a b\"")]
    public void The_module_has_the_fairness_and_the_rule(string decides)
    {
        var m = Models.Load(Lease("fair=\"strong\"", more: $"{decides}; action \"crash\" fault=#true {{ move from=\"Asking\" to=\"Idle\"; }}").Replace("action \"ask\"", "action \"ask\" fair=\"weak\""));
        Assert.Equal(decides != "", m.Decides);
        var tla = TlaExport.Module(m);
        Assert.Contains("Spec == Init /\\ [][Next]_vars\n    /\\ WF_vars(Goes)\n    /\\ SF_vars(expire_lease)\n    /\\ WF_vars(ask_w1)\n", tla);
        Assert.DoesNotContain("crash_w1", tla.Split("Goes ==")[1]);
        Assert.Contains("Ev_is_released == <>[][Goes]_vars => []<>(", tla);
        var cfg = TlaExport.Config(m);
        Assert.Contains("SPECIFICATION Spec\n", cfg);
        Assert.Contains("PROPERTY Ev_is_released\n", cfg);
        Assert.DoesNotContain("INIT", cfg);
        // A rule with a bound is no temporal property: TLC counts no steps.
        Assert.DoesNotContain("PROPERTY", TlaExport.Config(Models.Load(Lease().Replace("\"lease is Free\"", "\"lease is Free\" within=5"))));
    }

    /// <summary>A step that only counts something up is no way on for check. The module with the data would take it for one, so the rule has one without.</summary>
    [Fact]
    public async Task Data_that_decides_nothing_is_left_out_of_what_comes_true_in_the_end()
    {
        var text = Lease("fair=\"weak\"", WhenIdle, more: "field \"looks\" type=\"int\" bound=3; action \"look\" { move from=\"Idle\" to=\"Idle\"; add \"looks\" 1; }; invariant \"few\" \"looks <= 4\"");
        text = text.Replace("action \"ask\" { move from=\"Idle\" to=\"Asking\"; }", "");
        var m = Models.Load(text);
        Assert.False(m.Decides);
        Assert.Null(Check(text));
        Assert.Equal(["leases.tla", "leases.cfg", "leases_control.tla", "leases_control.cfg"], TlaExport.Files(m).Select(f => f.Name));
        Assert.DoesNotContain("PROPERTY", TlaExport.Config(m));
        if (NoTlc) return;
        var tlc = await TlcRunner.RunAsync(m, _dir);
        Assert.True(tlc.Completed && tlc.NotJudged.Count == 0 && tlc.Findings.Count == 0, TlcRunner.Report(tlc));
        var circle = await TlcRunner.RunAsync(Models.Load(text.Replace("fair=\"weak\"", "").Replace("action \"look\"", "action \"ask\" { move from=\"Idle\" to=\"Asking\"; }; action \"look\"")), _dir);
        Assert.Equal(["Ev_is_released"], circle.Findings.Select(f => f.Rule));
    }

    /// <summary>TLC stops at the first thing that breaks. Each rule without a bound still gets its own answer.</summary>
    [Fact]
    public async Task Every_rule_that_breaks_is_named()
    {
        if (NoTlc) return;
        var two = await TlcRunner.RunAsync(Models.Load(Lease() + "eventually \"is-let-go\" \"lease is Free and w1 is Idle\""), _dir);
        Assert.Equal(["Ev_is_released", "Ev_is_let_go"], two.Findings.Select(f => f.Rule));
        Assert.Empty(two.NotJudged);

        var m = Models.Load(Lease() + "eventually \"comes-to-rest\" \"w1 is Idle\"\neventually \"is-let-go\" \"lease is Free or w1 is Asking and w1 is Idle\"\ninvariant \"is-held\" \"lease is Held\"");
        var expected = ModelCheck.Of(m).Violations.Select(v => v.Rule).ToList();
        Assert.Equal(["is-held", "is-released", "is-let-go"], expected);
        var tlc = await TlcRunner.RunAsync(m, _dir);
        Assert.Equal(["Inv_is_held", "Ev_is_released", "Ev_is_let_go"], tlc.Findings.Select(f => f.Rule));
        Assert.Empty(tlc.NotJudged);
    }

    private const string Trace = """
        Error: The following behavior constitutes a counter-example:

        State 1: <Initial predicate>
        /\ st_lease = "Held"
        /\ st_w1 = "Idle"

        State 2: <ask_w1 line 6, col 9 to line 6, col 33 of module leases>
        /\ st_lease = "Held"
        /\ st_w1 = "Asking"


        """;

    [Theory]
    [InlineData("Error: Temporal property Ev_is_released was violated.", "Back to state 1: <give_up_w1 line 9, col 5 to line 10, col 30 of module leases>", "Ev_is_released", 1)]
    [InlineData("Error: Temporal properties Ev_is_released and Ev_rest were violated.", "State 3: Stuttering", "", 0)]
    [InlineData("Error: Temporal properties were violated.", "State 3: Stuttering", "", 0)]
    public void A_temporal_trace_is_read_with_how_it_goes_on(string error, string end, string rule, int backTo)
    {
        var r = TlcRunner.Parse($"{error}\n\n{Trace.ReplaceLineEndings("\n")}{end}\n\nFinished checking temporal properties in 00s\n8 states generated, 4 distinct states found, 0 states left on queue.\n", 13);
        var f = Assert.Single(r.Findings);
        Assert.Equal(("eventually", rule, (int?)backTo), (f.Kind, f.Rule, f.BackTo));
        Assert.Equal(["Initial", "ask_w1"], f.Trace.Select(s => s.Action));
        Assert.Equal("Asking", f.Trace[1].Values["st_w1"]);
        Assert.Equal((true, 4L), (r.Completed, r.DistinctStates));
        Assert.Contains(backTo == 0 ? "nothing happens any more" : "back to 1, for ever", TlcRunner.Report(r));
    }
}
