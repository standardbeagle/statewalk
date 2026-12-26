using System.Text.Json.Nodes;
using Statewalk.Engine;
using Statewalk.Model;
using Statewalk.Traces;

namespace Statewalk.Tests;

/// <summary>Whether an execution somebody else drove is a path of the model: with overlapping events, steps nobody saw and ids of the product's own.</summary>
public class ExplainTests
{
    private const string Door = """
        model "door"
        actor "ann" role="guard"
        actor "eve" role="guest"

        machine "Door" {
            state "Shut" initial=#true
            state "Open"
            state "Locked" terminal=#true observe-as="Closed for good"
            instance "a"
            instance "b"
            action "open" {
                move from="Shut" to="Open"
                roles "guard"
                requires "count(Door, Open) < 1"
                refusal "busy" from="Shut" reason="guard"
                refusal "not_you" reason="role"
            }
            action "shut" { move from="Open" to="Shut"; roles "guard" "guest"; }
            action "lock" { move from="Shut" to="Locked"; roles "guard"; }
        }
        invariant "one-open" "count(Door, Open) <= 1"
        """;

    private const string All = """{"sees": ["Door.*", "Door"]}""";

    private static TraceResult Explain(string model, int unseen, params string[] lines)
    {
        var m = Models.Load(model);
        return new Explainer(m, unseen).Explain(Assert.Single(TraceFile.Parse(m, string.Join('\n', lines), "t.jsonl")));
    }

    private static TraceResult DoorTrace(params string[] lines) => Explain(Door, 5, lines);

    private static string Problem(string model, params string[] lines) =>
        Assert.Throws<TraceException>(() => TraceFile.Parse(Models.Load(model), string.Join('\n', lines), "t.jsonl")).Message;

    [Fact]
    public void Lines_without_times_happened_in_their_order()
    {
        var r = DoorTrace(All,
            """{"action": "open", "id": "d-7", "actor": "ann"}""",
            """{"state": "Open", "id": "d-7"}""",
            """{"action": "shut", "id": "d-7", "actor": "somebody", "role": "guest"}""",
            """{"state": "Shut", "id": "d-7"}""");
        Assert.Equal("explained", r.Outcome);
        Assert.Equal([2, 3, 4, 5], Assert.Single(r.Groups).Path.Select(s => s.Line!.Value));

        r = DoorTrace(All, """{"action": "shut", "id": "d-7"}""", """{"action": "open", "id": "d-7"}""");
        Assert.Equal("not explained", r.Outcome);
        var next = Assert.Single(Assert.Single(r.Groups).Next);
        Assert.Equal(2, next.Line);
        Assert.Contains("forbids it (state)", next.Why);
    }

    [Fact]
    public void Only_an_event_that_ended_before_another_began_is_before_it()
    {
        string[] Trace(int shutBegins) => [All,
            """{"action": "shut", "id": "x", "begin": BEGIN, "end": 30}""".Replace("BEGIN", $"{shutBegins}"),
            """{"action": "open", "id": "x", "begin": 10, "end": 20}""",
            """{"action": "open", "id": "y", "begin": 12, "end": 40}"""];
        // open x, shut x, open y is one order of the three.
        var r = DoorTrace(Trace(20));
        Assert.Equal("explained", r.Outcome);
        Assert.Equal([3, 2, 4], r.Groups[0].Path.Select(s => s.Line!.Value));
        // Shutting ended before anything was opened.
        Assert.Equal("not explained", DoorTrace(All, """{"action": "shut", "id": "x", "begin": 1, "end": 9}""", Trace(20)[2]).Outcome);
        // One clock tick for both says nothing about which came first.
        Assert.Equal("explained", DoorTrace(All, """{"action": "shut", "id": "x", "at": 5}""", """{"action": "open", "id": "x", "at": 5}""").Outcome);
    }

    [Fact]
    public void A_step_the_trace_does_not_see_may_have_happened_up_to_the_limit()
    {
        string[] trace = ["""{"sees": ["Door.lock", "Door"]}""", """{"state": "Open", "id": "x"}""", """{"action": "lock", "id": "x"}""", """{"state": "Closed for good", "id": "x"}"""];
        var r = Explain(Door, 1, trace);
        Assert.Equal("explained", r.Outcome);
        Assert.Equal(["open on a", "shut on x"], r.Groups[0].Path.Where(s => s.Line == null).Select(s => s.Text));
        Assert.Equal("not explained", Explain(Door, 0, trace).Outcome);
        // The same with opening seen: nobody opened it.
        Assert.Equal("not explained", DoorTrace([All, .. trace[1..]]).Outcome);
    }

    [Fact]
    public void An_action_whose_reply_was_lost_may_have_happened_late_or_never()
    {
        const string lost = """{"action": "open", "id": "x", "begin": 1, "outcome": "unknown"}""";
        Assert.Equal("explained", DoorTrace(All, lost, """{"state": "Shut", "id": "x", "at": 50}""").Outcome);
        Assert.Equal("explained", DoorTrace(All, lost, """{"state": "Shut", "id": "x", "at": 50}""", """{"state": "Open", "id": "x", "at": 60}""").Outcome);
        Assert.Equal("not explained", DoorTrace(All, """{"action": "open", "id": "x", "begin": 55, "outcome": "unknown"}""", """{"state": "Open", "id": "x", "at": 50}""").Outcome);
    }

    [Fact]
    public void A_refusal_is_explained_where_the_model_refuses_with_that_code()
    {
        const string open = """{"action": "open", "id": "x", "actor": "ann"}""";
        Assert.Equal("explained", DoorTrace(All, open, """{"action": "open", "id": "y", "actor": "ann", "outcome": "refused", "code": "busy"}""").Outcome);
        Assert.Equal("explained", DoorTrace(All, """{"action": "open", "id": "y", "actor": "eve", "outcome": "refused", "code": "not_you"}""").Outcome);
        var wrong = DoorTrace(All, open, """{"action": "open", "id": "y", "actor": "ann", "outcome": "refused", "code": "not_you"}""");
        Assert.Equal("not explained", wrong.Outcome);
        Assert.Contains("the model's code is busy", wrong.Groups[0].Next[0].Why);
        var allowed = DoorTrace(All, """{"action": "open", "id": "y", "actor": "ann", "outcome": "refused"}""");
        Assert.Equal("not explained", allowed.Outcome);
        Assert.Contains("where the model allows it", allowed.Groups[0].Next[0].Why);
    }

    [Fact]
    public void A_guard_that_is_the_models_own_bound_explains_no_refusal()
    {
        var bound = Door.Replace("requires \"count(Door, Open) < 1\"", "requires \"count(Door, Open) < 1\" bound=#true");
        string[] trace = [All, """{"action": "open", "id": "x"}""", """{"action": "open", "id": "y", "role": "guard", "outcome": "refused"}"""];
        Assert.Equal("explained", DoorTrace(trace).Outcome);
        Assert.Equal("not explained", Explain(bound, 5, trace).Outcome);
    }

    [Fact]
    public void What_was_seen_at_one_moment_can_break_a_rule_whatever_came_before()
    {
        var r = DoorTrace(All, """{"states": [{"id": "x", "state": "Open"}, {"id": "y", "state": "Open"}], "at": 3}""");
        Assert.Equal("broken", r.Outcome);
        Assert.Equal(("one-open", 2), (r.Broken[0].Rule, r.Broken[0].Line));
        // Seen one after the other, they need not have been open together: no path has it, and no rule is shown to be broken.
        r = DoorTrace("""{"sees": ["Door"]}""", """{"state": "Open", "id": "x", "at": 3}""", """{"state": "Open", "id": "y", "at": 4}""");
        Assert.Equal("explained", r.Outcome);
        Assert.Empty(r.Broken);
    }

    [Fact]
    public void A_rule_about_a_field_is_broken_by_the_field_that_was_seen()
    {
        const string model = """
            model "till"
            actor "ann" role="clerk"
            machine "Till" {
                state "Ready" initial=#true
                field "cash" type="int" initial=0 bound=20
                field "drift" type="int" initial=0 bound=20 tolerance=2
                instance "t"
                action "sell" { move from="Ready" to="Ready"; param "sum" type="int" min=1 max=9 default=5; add "cash" "param.sum"; }
                invariant "never-short" "cash >= 0"
                invariant "no-drift" "drift <= 5"
            }
            """;
        const string sees = """{"sees": ["Till.*", "Till"]}""";
        Assert.Equal("explained", Explain(model, 5, sees, """{"action": "sell", "args": {"sum": 7}}""", """{"state": "Ready", "fields": {"cash": 7}}""").Outcome);
        Assert.Equal("not explained", Explain(model, 5, sees, """{"action": "sell", "args": {"sum": 7}}""", """{"state": "Ready", "fields": {"cash": 5}}""").Outcome);
        // The sum is not in the trace, so any cash fits; once it was seen it is known.
        string[] untold = [sees, """{"action": "sell"}""", """{"state": "Ready", "fields": {"cash": 8}}"""];
        Assert.Equal("explained", Explain(model, 5, untold).Outcome);
        Assert.Equal("not explained", Explain(model, 5, [.. untold, """{"state": "Ready", "fields": {"cash": 9}}"""]).Outcome);
        Assert.Equal("never-short", Assert.Single(Explain(model, 5, sees, """{"state": "Ready", "fields": {"cash": -1}}""").Broken).Rule);
        // Off by its tolerance, it could still be within the rule.
        Assert.Empty(Explain(model, 5, sees, """{"state": "Ready", "fields": {"drift": 6}}""").Broken);
    }

    [Fact]
    public void A_field_that_holds_an_id_is_read_as_the_instance_that_id_is()
    {
        const string model = """
            model "lock"
            actor "sys" role="process"
            machine "Lock" { state "Free" initial=#true; state "Held"; field "holder" type="string" initial=""; instance "lock"; }
            machine "P" {
                state "Idle" initial=#true
                state "In"
                instance "p1"
                instance "p2"
                action "take" { move from="Idle" to="In"; requires "lock is Free"; effect instance="lock" from="Free" to="Held"; set "lock.holder" "$instance"; }
            }
            invariant "held-by-one" "count(P, In) <= 1"
            invariant "held-by-somebody" "lock is Held => lock.holder == 'p1' or lock.holder == 'p2'"
            """;
        const string sees = """{"sees": ["P.*", "Lock"]}""";
        string Held(string by) => """{"state": "Held", "machine": "Lock", "id": "lock", "fields": {"holder": "BY"}}""".Replace("BY", by);
        const string took = """{"action": "take", "id": "pid-41"}""";
        Assert.Equal("explained", Explain(model, 5, sees, took, Held("pid-41")).Outcome);
        Assert.Equal("not explained", Explain(model, 5, sees, took, Held("pid-99")).Outcome);
        Assert.Equal("explained", Explain(model, 5, """{"sees": ["Lock"]}""", Held("pid-41"), """{"state": "Held", "machine": "Lock", "id": "lock"}""").Outcome);
        // An id no event names is somebody the model has; no name at all is nobody.
        Assert.Equal("held-by-somebody", Assert.Single(Explain(model, 5, """{"sees": ["Lock"]}""", Held("")).Broken).Rule);
    }

    [Fact]
    public void More_ids_than_instances_are_judged_group_by_group_and_counting_rules_are_not()
    {
        var lines = new List<string> { All };
        foreach (var id in new[] { "p", "q", "r" })
            lines.AddRange([$$"""{"action": "open", "id": "{{id}}"}""", $$"""{"action": "shut", "id": "{{id}}"}"""]);
        lines.Add("""{"states": [{"id": "p", "state": "Open"}, {"id": "q", "state": "Open"}]}""");
        var r = DoorTrace([.. lines]);
        Assert.Equal([["p", "q"], ["r"]], r.Groups.Select(g => g.Ids.ToArray()));
        Assert.Equal(["one-open"], r.NotJudged);
        Assert.Empty(r.Broken);
        Assert.False(r.Groups[0].Explained);
        Assert.True(r.Groups[1].Explained);
        Assert.Equal("not judged", r.Outcome);
        Assert.Contains("open of Door depends on other instances of Door", r.Unfit);
        var nameless = DoorTrace([.. lines, """{"action": "open"}"""]);
        Assert.Equal("not judged", nameless.Outcome);
        Assert.Contains("which one it means", nameless.Unfit);
    }

    /// <summary>The desk counts every ticket, so the tickets left out of a group are in what it shows.</summary>
    private const string Desk = """
        model "desk"
        actor "ann" role="clerk"
        machine "Desk" {
            state "Up" initial=#true
            field "open" type="int" initial=0 bound=3
            instance "desk"
        }
        machine "Ticket" {
            state "None" unborn=#true
            state "Open"
            state "Done" terminal=#true
            instance "t1" initial="None"
            instance "t2" initial="None"
            action "take" creates=#true { move from="None" to="Open"; add "desk.open" "1"; }
            action "finish" { move from="Open" to="Done"; add "desk.open" "-1"; }
        }
        """;

    [Fact]
    public void Ids_that_share_something_are_not_called_unexplained_for_lack_of_each_other()
    {
        static string[] Trace(params string[] ids) => ["""{"sees": ["Ticket.*", "Ticket", "Desk"]}""", .. ids.Select(id => $$"""{"action": "take", "id": "{{id}}"}"""),
            $$$"""{"state": "Up", "machine": "Desk", "fields": {"open": {{{ids.Length}}}}}"""];
        Assert.Equal("explained", Explain(Desk, 5, Trace("a", "b")).Outcome);
        var r = Explain(Desk, 5, Trace("a", "b", "c"));
        Assert.Equal("not judged", r.Outcome);
        Assert.Contains("Ticket has more ids than the model has instances", r.Unfit);
        Assert.Contains("take of Ticket changes Desk", r.Unfit);
        Assert.Equal("explained", Explain(Desk.Replace("instance \"t2\" initial=\"None\"", "instance \"t2\" initial=\"None\"; instance \"t3\" initial=\"None\""), 5, Trace("a", "b", "c")).Outcome);
    }

    [Fact]
    public void Independent_ids_are_judged_however_many_there_are()
    {
        var r = Explain(Pair.Replace("invariant \"main-on\" \"main is On\"", ""), 5, """{"sees": ["M.*", "M"]}""",
            """{"state": "Off", "machine": "M", "id": "x"}""", """{"state": "On", "machine": "M", "id": "y"}""", """{"state": "On", "machine": "M", "id": "z"}""");
        Assert.Equal("not explained", r.Outcome);
        Assert.Null(r.Unfit);
    }

    private const string Pair = """
        model "pair"
        actor "sys" role="process"
        machine "M" {
            state "Off" initial=#true
            state "On"
            instance "main" initial="On"
            instance "spare" initial="On"
            action "off" { move from="On" to="Off"; }
        }
        machine "N" { state "Up" initial=#true; instance "n"; }
        invariant "main-on" "main is On"
        """;

    [Fact]
    public void A_rule_about_one_instance_is_not_judged_when_its_id_may_be_in_another_group()
    {
        var r = Explain(Pair, 5, """{"sees": ["M"]}""",
            """{"states": [{"machine": "M", "id": "x", "state": "Off"}, {"machine": "M", "id": "y", "state": "Off"}, {"machine": "M", "id": "z", "state": "On"}]}""");
        Assert.Empty(r.Broken);
        Assert.Equal(["main-on"], r.NotJudged);
        // With two of them, one is main.
        r = Explain(Pair, 5, """{"sees": ["M"]}""", """{"states": [{"machine": "M", "id": "x", "state": "Off"}, {"machine": "M", "id": "y", "state": "Off"}]}""");
        Assert.Equal("main-on", Assert.Single(r.Broken).Rule);
    }

    [Fact]
    public void A_state_without_an_id_may_be_of_an_instance_the_trace_names()
    {
        var spare = Pair.Replace("\"main-on\" \"main is On\"", "\"spare-on\" \"spare is On\"");
        var r = Explain(spare, 5, """{"sees": ["M.*", "M"]}""", """{"action": "off", "id": "main"}""", """{"state": "Off", "machine": "M"}""");
        Assert.Equal("explained", r.Outcome);
    }

    [Fact]
    public void A_trace_that_two_machines_are_too_small_for_is_not_judged()
    {
        var r = Explain(Pair, 5, """{"sees": ["M", "N"]}""", """{"states": [{"machine": "M", "id": 1, "state": "On"}, {"machine": "M", "id": 2, "state": "On"}, {"machine": "M", "id": 3, "state": "On"}]}""",
            """{"states": [{"machine": "N", "id": 1, "state": "Up"}, {"machine": "N", "id": 2, "state": "Up"}]}""");
        Assert.Equal("not judged", r.Outcome);
        Assert.Contains("M (3 ids, 2 instances) and N (2 ids, 1 instances)", r.Unfit);
    }

    [Fact]
    public void An_ordinary_text_that_equals_an_id_is_no_id()
    {
        const string model = """
            model "prio"
            actor "ann" role="clerk"
            machine "Order" {
                state "Draft" initial=#true
                field "priority" type="string" initial="1"
                instance "o1"
                action "rank" { move from="Draft" to="Draft"; param "to" type="string" default="2"; set "priority" "param.to"; }
                invariant "one-or-two" "priority == '1' or priority == '2'"
            }
            """;
        const string seen = """{"state": "Draft", "id": 1, "fields": {"priority": "1"}}""";
        Assert.Equal("explained", Explain(model, 5, """{"sees": ["Order.*", "Order"]}""", seen, """{"action": "rank", "id": 1}""", seen, seen).Outcome);
    }

    [Fact]
    public void An_instances_name_is_followed_through_copies_literals_and_texts_made_of_it()
    {
        const string model = """
            model "lock"
            actor "sys" role="process"
            machine "Lock" {
                state "Free" initial=#true
                state "Held"
                field "holder" type="string" initial=""
                field "prev" type="string" initial=""
                field "turn" type="string" initial="p2"
                field "label" type="string" initial=""
                instance "lock"
                invariant "prev-known" "prev == '' or prev == 'p1' or prev == 'p2'"
                invariant "label-known" "label == '' or label == 'by p1' or label == 'by p2'"
            }
            machine "P" {
                state "Idle" initial=#true
                state "In"
                instance "p1"
                instance "p2"
                action "take" { move from="Idle" to="In"; requires "lock is Free"; effect instance="lock" from="Free" to="Held"; set "lock.holder" "$instance"; set "lock.label" "'by ' + $instance"; }
                action "release" { move from="In" to="Idle"; effect instance="lock" from="Held" to="Free"; set "lock.prev" "lock.holder"; }
            }
            """;
        string Lock(string prev, string turn) => """{"state": "Free", "machine": "Lock", "id": "lock", "fields": {"prev": "PREV", "turn": "TURN", "label": "by pid-41"}}""".Replace("PREV", prev).Replace("TURN", turn);
        string[] taken = ["""{"sees": ["P.*", "Lock"]}""", """{"action": "take", "id": "pid-41"}""", """{"action": "release", "id": "pid-41"}"""];
        Assert.Equal("explained", Explain(model, 5, [.. taken, Lock("pid-41", "pid-42")]).Outcome);
        Assert.Equal("not explained", Explain(model, 5, [.. taken, Lock("pid-42", "pid-42")]).Outcome);
        // It was the turn of p2, so whoever is said to have it is p2.
        Assert.Equal("not explained", Explain(model, 5, [.. taken, Lock("pid-41", "pid-42"), Lock("pid-41", "pid-43")]).Outcome);
        Assert.Empty(Explain(model, 5, """{"sees": ["Lock"]}""", Lock("pid-41", "pid-41")).Broken);
    }

    [Fact]
    public void A_refusal_that_leaves_out_who_or_what_is_explained_by_any_that_fits()
    {
        Assert.Equal("explained", DoorTrace(All, """{"action": "open", "id": "y", "outcome": "refused", "code": "not_you"}""").Outcome);
        Assert.Equal("not explained", DoorTrace(All, """{"action": "open", "id": "y", "outcome": "refused", "code": "busy"}""").Outcome);
        const string sees = """{"sees": ["Entry.*", "Entry"]}""";
        const string edit = """{"action": "edit", "id": 7, "role": "owner", "outcome": "refused", "code": "invalid_duration"ARGS}""";
        string[] trace = [sees, """{"action": "track", "id": 7}"""];
        Assert.Equal("explained", Explain(Timer.Text, 5, [.. trace, edit.Replace("ARGS", "")]).Outcome);
        Assert.Equal("explained", Explain(Timer.Text, 5, [.. trace, edit.Replace("ARGS", """, "args": {"duration": 9999}""")]).Outcome);
        Assert.Equal("not explained", Explain(Timer.Text, 5, [.. trace, edit.Replace("ARGS", """, "args": {"duration": 30}""")]).Outcome);
    }

    [Fact]
    public void A_counting_rule_is_judged_over_many_instances()
    {
        var many = Door.Replace("instance \"a\"", string.Join('\n', Enumerable.Range(0, 12).Select(i => $"instance \"d{i}\"")));
        var r = Explain(many, 5, All, """{"states": [{"id": "x", "state": "Open"}, {"id": "y", "state": "Open"}]}""");
        Assert.Empty(r.NotJudged);
        Assert.Equal("one-open", Assert.Single(r.Broken).Rule);
    }

    [Fact]
    public void A_first_reading_within_a_tolerance_does_not_fix_the_value()
    {
        const string sees = """{"sees": ["Entry.*", "Entry"]}""";
        string Minutes(int n) => $$"""{"state": "Stopped", "id": 7, "fields": {"minutes": {{n}} } }""";
        // The timer's minutes may be off by one, and how long it was is not in the trace: 9 fits both readings.
        Assert.Equal("explained", Explain(Timer.Text, 5, sees, """{"action": "track", "id": 7}""", Minutes(8), Minutes(10)).Outcome);
        Assert.Equal("not explained", Explain(Timer.Text, 5, sees, """{"action": "track", "id": 7, "args": {"duration": 8}}""", Minutes(10)).Outcome);
    }

    [Fact]
    public void A_long_trace_is_explained_within_the_limit()
    {
        var lines = Enumerable.Range(0, 2_000).SelectMany(_ => new[] { """{"action": "open", "id": "x"}""", """{"action": "shut", "id": "x"}""" });
        var r = DoorTrace([All, .. lines]);
        Assert.Equal("explained", r.Outcome);
        Assert.Equal(4_000, r.Groups[0].Path.Count);
    }

    [Fact]
    public void An_id_that_is_an_instances_name_is_that_instance()
    {
        const string two = """
            model "two"
            actor "sys" role="process"
            machine "M" {
                state "Off" initial=#true
                state "On"
                instance "main" initial="On"
                instance "spare"
                action "off" { move from="On" to="Off"; }
            }
            """;
        const string sees = """{"sees": ["M.*", "M"]}""";
        Assert.Equal("explained", Explain(two, 5, sees, """{"action": "off", "id": "x"}""").Outcome);
        Assert.Equal("not explained", Explain(two, 5, sees, """{"action": "off", "id": "spare"}""").Outcome);
        // x cannot be main: the trace names main itself.
        Assert.Equal("not explained", Explain(two, 5, sees, """{"state": "On", "id": "main"}""", """{"action": "off", "id": "x"}""").Outcome);
    }

    [Fact]
    public void A_state_the_model_does_not_know_is_not_explained_and_an_empty_trace_explains_nothing()
    {
        var r = DoorTrace(All, """{"state": "Ajar", "id": "x"}""");
        Assert.Equal("not explained", r.Outcome);
        Assert.Equal("the model has no state Ajar of Door", r.Groups[0].Next[0].Why);
        Assert.Equal("empty", DoorTrace(All).Outcome);
    }

    [Fact]
    public void A_search_that_reaches_its_limit_says_so()
    {
        var m = Models.Load(Door);
        var t = TraceFile.Parse(m, """
            {"sees": ["Door"]}
            {"state": "Open", "id": "x"}
            """, "t.jsonl")[0];
        var g = Assert.Single(new Explainer(m, 5, 1).Explain(t).Groups);
        Assert.True(g is { Explained: false, GaveUp: true });
    }

    [Theory]
    [InlineData("""{"action": "open"}""", "the first line says what the trace sees")]
    [InlineData("""{"sees": ["Dor"]}""", "names no action")]
    [InlineData(All + "\n" + """{"action": "opn"}""", "no action 'opn'")]
    [InlineData(All + "\n" + """{"action": "open", "ID": "x"}""", "unknown property 'ID'")]
    [InlineData(All + "\n" + """{"action": "open", "actor": "joe"}""", "give the 'role'")]
    [InlineData(All + "\n" + """{"action": "open", "outcome": "ok"}""", "not done, refused or unknown")]
    [InlineData(All + "\n" + """{"action": "open", "begin": 3}""", "has an 'end'")]
    [InlineData(All + "\n" + """{"action": "open", "begin": 3, "end": 2}""", "ends before it begins")]
    [InlineData(All + "\n" + """{"action": "open", "at": 3}""" + "\n" + """{"action": "shut"}""", "or none does")]
    [InlineData("""{"sees": ["Door"]}""" + "\n" + """{"action": "open"}""", "'sees' leaves out")]
    [InlineData("""{"sees": ["Door.*"]}""" + "\n" + """{"state": "Open"}""", "'sees' leaves out")]
    [InlineData(All + "\n" + "{\"action\": ", "t.jsonl:2")]
    [InlineData(All + "\n" + """{"states": [{"id": "x", "state": "Open"}, {"state": "Open"}]}""", "each needs its id")]
    [InlineData("", "no trace in it")]
    public void A_line_that_cannot_be_read_is_an_error_with_its_place(string text, string says) => Assert.Contains(says, Problem(Door, text));

    [Fact]
    public void A_file_holds_as_many_traces_as_it_has_lines_with_sees()
    {
        var traces = TraceFile.Parse(Models.Load(Door), """
            {"sees": ["Door.*"], "name": "opens"}
            {"action": "open", "note": "the first"}
            {"sees": ["Door"]}
            {"state": "Shut", "at": 1}
            """, "dir/t.jsonl");
        Assert.Equal([("opens", 1), ("t.jsonl:3", 1)], traces.Select(t => (t.Name, t.Events.Count)));
    }

    /// <summary>
    /// Random walks of the model, told as a product would: under ids of its own, in overlapping intervals and in any order of lines, with
    /// some actions left out, replies lost, ids and roles not told, and several instances seen at one moment. Each has an explanation, the
    /// walk itself, so each must be explained, and as the model keeps its rules, none may be called broken.
    /// </summary>
    [Theory]
    [InlineData(Models.Invitation)]
    [InlineData(Timer.Text)]
    [InlineData(Door)]
    public void Every_walk_of_the_model_is_explained(string text)
    {
        var m = Models.Load(text);
        for (var seed = 0; seed < 150; seed++)
        {
            var random = new Random(seed);
            var hidden = m.Actions.Where(_ => random.Next(4) == 0).ToHashSet();
            // Numbers for ids are the same in every machine.
            Func<string, string> id = seed % 2 == 0 ? i => "id-" + i : i => $"{m.MachineOf(i).Instances.ToList().FindIndex(x => x.Name == i) + 1}";
            var (events, _, _) = Walk(m, random, 7, id, hidden, overlap: true);
            var lines = events.OrderBy(_ => random.Next()).Select(e => e.ToJsonString());
            var trace = Assert.Single(TraceFile.Parse(m, string.Join('\n', lines.Prepend(Sees(m, hidden))), "t.jsonl"));
            var r = new Explainer(m, 7).Explain(trace);
            Assert.True(r.Outcome is "explained" or "empty", $"seed {seed}: {r.Outcome}\n{string.Join('\n', trace.Events)}");
        }
    }

    /// <summary>Two walks in one trace have more ids than there are instances. Whatever cannot be told then, no rule is broken.</summary>
    [Theory]
    [InlineData(Models.Invitation)]
    [InlineData(Timer.Text)]
    [InlineData(Door)]
    public void Nothing_is_called_broken_in_two_walks_at_once(string text)
    {
        var m = Models.Load(text);
        for (var seed = 0; seed < 60; seed++)
        {
            var random = new Random(seed);
            var events = Walk(m, random, 5, i => "one-" + i, [], overlap: true, ids: true).Events.Concat(Walk(m, random, 5, i => "two-" + i, [], overlap: true, ids: true).Events);
            var trace = Assert.Single(TraceFile.Parse(m, string.Join('\n', events.Select(e => e.ToJsonString()).Prepend(Sees(m, []))), "t.jsonl"));
            Assert.Empty(new Explainer(m, 3, 2_000).Explain(trace).Broken);
        }
    }

    /// <summary>The other side: a walk that is seen whole and in order, and then a step the model forbids there, is never explained.</summary>
    [Theory]
    [InlineData(Models.Invitation)]
    [InlineData(Timer.Text)]
    [InlineData(Door)]
    public void No_walk_with_a_forbidden_step_is_explained(string text)
    {
        var m = Models.Load(text);
        var tried = 0;
        for (var seed = 0; seed < 100; seed++)
        {
            var random = new Random(seed);
            var (events, world, _) = Walk(m, random, 5, i => i, [], overlap: false);
            foreach (var probe in Refusals.In(m, world))
            {
                var o = new JsonObject { ["action"] = probe.Step.Action.Name, ["machine"] = probe.Step.Action.Machine, ["id"] = probe.Step.Instance, ["role"] = probe.Role, ["at"] = 1_000 };
                var trace = TraceFile.Parse(m, string.Join('\n', events.Append(o).Select(e => e.ToJsonString()).Prepend(Sees(m, []))), "t.jsonl")[0];
                var g = Assert.Single(new Explainer(m).Explain(trace).Groups);
                Assert.False(g.Explained, $"seed {seed}: {probe.Key}");
                Assert.Equal(events.Count, g.Path.Count);
                Assert.Equal(events.Count + 2, Assert.Single(g.Next).Line);
                tried++;
            }
        }
        Assert.True(tried > 100, $"only {tried} forbidden steps");
    }

    private static string Sees(Model.Model m, HashSet<ActionDef> hidden) => new JsonObject
    {
        ["sees"] = new JsonArray([.. m.Actions.Where(a => !hidden.Contains(a)).Select(a => (JsonNode?)$"{a.Machine}.{a.Name}"), .. m.Machines.Select(x => (JsonNode?)x.Name)]),
    }.ToJsonString();

    private static (List<JsonObject> Events, World World, DataValues Data) Walk(Model.Model m, Random random, int steps, Func<string, string> id, HashSet<ActionDef> hidden, bool overlap, bool ids = false)
    {
        // What a product may leave out; never where the test needs to know which instance it is.
        bool Leaves() => overlap && !ids && random.Next(5) == 0;
        var (world, data) = (m.Initial, m.InitialData);
        var events = new List<JsonObject>();
        void Tell(int at, JsonObject o)
        {
            if (overlap) (o["begin"], o["end"]) = (at - random.Next(25), at + random.Next(25));
            else o["at"] = at;
            events.Add(o);
        }
        for (var k = 0; k < steps; k++)
        {
            var enabled = Semantics.EnabledSteps(m, world).ToList();
            if (enabled.Count == 0) break;
            var step = enabled[random.Next(enabled.Count)];
            var a = step.Action;
            var typed = Params.Typed(a, null);
            data = DataSemantics.Apply(m, world, data, a, step.Instance, typed, null);
            world = Semantics.Apply(m, world, a, step.Instance)!;
            if (!hidden.Contains(a))
            {
                var told = new JsonObject
                {
                    ["action"] = a.Name, ["machine"] = a.Machine, ["id"] = id(step.Instance), ["role"] = Semantics.ActorsFor(m, a).First().Role,
                    ["args"] = new JsonObject(typed.Select(kv => KeyValuePair.Create(kv.Key, Values.ToJson(kv.Value)))),
                };
                foreach (var part in new[] { "id", "role", "args" })
                    if (Leaves()) told.Remove(part);
                Tell(k * 30 + 100, told);
                if (Leaves())
                {
                    told.Remove("end");
                    told["outcome"] = "unknown";
                }
            }
            JsonObject Seen(int i)
            {
                var (inst, machine) = (m.Instances[i], m.MachineOf(m.Instances[i].Name));
                return new JsonObject
                {
                    ["state"] = machine.State(world[i]).ObserveAs, ["machine"] = machine.Name, ["id"] = id(inst.Name),
                    // $instance puts the model's name into the data; the product has its own id there.
                    ["fields"] = new JsonObject(machine.Fields.Select(f => (f.Name, Value: data[m.SlotOf(inst.Name, f.Name)])).Where(f => f.Value is not Unknown)
                        .Select(f => KeyValuePair.Create(f.Name, Values.ToJson(f.Value is string s && m.IndexOf(s) >= 0 ? id(s) : f.Value)))),
                };
            }
            var there = Enumerable.Range(0, m.Instances.Count).Where(i => !m.MachineOf(m.Instances[i].Name).State(world[i]).Unborn).ToList();
            if (there.Count > 0 && random.Next(3) == 0) Tell(k * 30 + 110, new JsonObject { ["states"] = new JsonArray([.. there.Select(i => (JsonNode?)Seen(i))]) });
            else if (there.Count > 0)
            {
                var one = Seen(there[random.Next(there.Count)]);
                if (Leaves()) one.Remove("id");
                Tell(k * 30 + 110, one);
            }
            if (Refusals.In(m, world).Where(p => !hidden.Contains(p.Step.Action)).ToList() is { Count: > 0 } probes && random.Next(2) == 0)
            {
                var p = probes[random.Next(probes.Count)];
                var tried = new JsonObject
                {
                    ["action"] = p.Step.Action.Name, ["machine"] = p.Step.Action.Machine, ["id"] = id(p.Step.Instance), ["role"] = p.Role,
                    ["outcome"] = "refused", ["code"] = p.ExpectedCode(),
                };
                if (Leaves()) tried.Remove("role");
                Tell(k * 30 + 120, tried);
            }
        }
        return (events, world, data);
    }
}
