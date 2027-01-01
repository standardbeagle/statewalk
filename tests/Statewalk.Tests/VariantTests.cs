using System.Text.Json.Nodes;
using Statewalk.Engine;
using Statewalk.Kdl;
using Statewalk.Model;

namespace Statewalk.Tests;

/// <summary>A variant is its model with edits, each of which must still fit; and it must break the rule it names.</summary>
[Collection("console")]
public class VariantTests : IDisposable
{
    private const string Door = """
        model "door"
        actor "ann" role="guest"

        machine "Door" {
            state "Open" initial=#true
            state "Shut"
            state "Locked" terminal=#true
            instance "d"
            action "shut" {
                move from="Open" to="Shut"
                roles "guest"
            }
            action "lock" {
                move from="Shut" to="Locked"
                roles "guest"
                requires "g is Out"
                effect instance="lamp" from="On" to="Off"
            }
        }
        machine "Guest" {
            state "In" initial=#true
            state "Out" terminal=#true
            instance "g"
            action "leave" {
                move from="In" to="Out"
                roles "guest"
                requires "d is Open"
            }
        }
        machine "Lamp" {
            state "On" initial=#true
            state "Off" terminal=#true
            instance "lamp"
        }
        invariant "nobody-locked-in" "not (d is Locked and g is In)"

        """;

    private readonly string _dir = Directory.CreateTempSubdirectory("statewalk-variant-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string With(string edits, string expect = "nobody-locked-in") => $"{Door}\nvariant \"v\" expect=\"{expect}\" {{\n{edits}\n}}\n";

    private static Model.Model Variant(string edits, string expect = "nobody-locked-in") => ModelLoader.Parse(With(edits, expect), "door.kdl", "v");

    private static string Problem(string edits, string expect = "nobody-locked-in") =>
        string.Join("\n", Assert.Throws<ModelException>(() => ModelLoader.Parse(With(edits, expect), "door.kdl")).Problems);

    private async Task<(int Exit, string Out)> Cli(params string[] args)
    {
        var (stdout, stderr) = (Console.Out, Console.Error);
        var o = new StringWriter();
        Console.SetOut(o);
        Console.SetError(o);
        try { return (await Program.Main(args), o.ToString()); }
        finally
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
        }
    }

    private string Write(string text)
    {
        var path = Path.Combine(_dir, "door.kdl");
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void Each_verb_changes_what_it_names()
    {
        Assert.Null(Variant("""remove "Door.lock" "requires" from="g is Out" """).Action("lock")!.RequiresText);
        Assert.Equal("g in (In, Out)", Variant("""change "Door.lock" "requires" from="g  is Out" to="g in (In, Out)" """).Action("lock")!.RequiresText);
        Assert.Equal("Locked", Variant("""change "Door.shut" "move" from="Open" to="Locked" """).Action("shut")!.Moves[0].To);
        Assert.Empty(Variant("""remove "Door.lock" "effect" instance="lamp" """).Action("lock")!.Effects);
        Assert.Equal("(d is Open) and (lamp is On)", Variant("""add "Guest.leave" { requires "lamp is On"; }""").Action("leave")!.RequiresText);
        Assert.False(Variant("""change "Door.Locked" { terminal #null; }""").Machine("Door").State("Locked").Terminal);
        Assert.True(Variant("""change "Door.shut" { environment #true; }""").Action("shut")!.Environment);
        Assert.Null(Variant("""remove "Guest.leave" """).Action("leave"));
        Assert.Equal("d is Open", Variant("""change "nobody-locked-in" from="not (d is Locked and g is In)" to="d is Open" """).Invariants[0].Text);
        Assert.Equal("door-v", Variant("""add { invariant "more" "d is Open"; }""").Name);
        Assert.Equal("empty", Variant("""add { fixture "empty"; }""").Fixture);
    }

    [Fact]
    public void Edits_run_in_order()
    {
        var m = Variant("""
            remove "Lamp"
            remove "Door.lock" "effect" instance="lamp"
            add "Door" { state "Ajar"; }
            change "Door.shut" "move" from="Open" to="Ajar"
            """);
        Assert.Equal(2, m.Machines.Count);
        Assert.Equal("Ajar", m.Action("shut")!.Moves[0].To);
    }

    [Theory]
    [InlineData("""remove "Door.latch" """, "door.kdl:38: variant 'v': remove: the model has no 'Door.latch'")]
    [InlineData("""change "Door.lock" "requires" from="g is Away" to="g is In" """, "the model now says \"g is Out\" in line 16, not \"g is Away\"")]
    [InlineData("""change "Door.lock" "requires" to="g is In" """, "change needs from=")]
    [InlineData("""change "Door.lock" "requires" from="g is Out" """, "change needs to=")]
    [InlineData("""change "Door.lock" "requires" from="g is Out" to="g is Out" """, "it changes nothing")]
    [InlineData("""change "Door.shut" "move" from="Shut" to="Locked" """, "action 'Door.shut' has no move from=\"Shut\"")]
    [InlineData("""remove "Door.shut" "requires" """, "action 'Door.shut' has no requires")]
    [InlineData("""add "Door" { state "lock"; }; remove "Door.lock" """, "'Door.lock' is more than one thing")]
    [InlineData("""remove "Door.lock" instance="lamp" """, "instance= has no meaning here")]
    [InlineData("""add "Door.Open" { effect instance="lamp" from="On" to="Off"; }""", "a state holds only supports and unsupported, not 'effect'")]
    [InlineData("""change "Door.lock" { enviroment #true; }""", "an action has no property 'enviroment' (it has creates, environment, follows, fault, fair, sends)")]
    [InlineData("""change "Door.Open" { terminal #false; }""", "it changes nothing")]
    [InlineData("""add "Door.lock" { effect instance="lamp" from="On" to="Off"; }""", "already has effect")]
    [InlineData("""add "Door.lock" { effect instance="lamp" from="On" to="On"; }""", "change it")]
    [InlineData("""add "Door.lock" { requires "g is Out"; }""", "already has requires")]
    [InlineData("""add "Door.lock" { roles "owner"; }; remove "Door.lock" "roles" "guest" ; add { model "other"; }""", "a variant adds no model")]
    [InlineData("""add "Door.lock" { roles "owner" "guest"; }; remove "Door.lock" "roles" "owner" """, "has no roles \"owner\" (it has roles \"guest\"; roles \"owner\" \"guest\")")]
    [InlineData("""drop "Door.lock" """, "unknown edit 'drop'")]
    [InlineData("""remove "Door.Open" """, "(in variant 'v')")]
    public void An_edit_that_does_not_fit_is_a_problem_even_when_the_variant_was_not_asked_for(string edit, string expected) =>
        Assert.Contains(expected, Problem(edit));

    [Fact]
    public void Kind_says_which_of_two_things_is_meant() =>
        Assert.Null(Variant("""add "Door" { state "lock"; }; remove "Door.lock" kind="action" """).Action("lock"));

    [Fact]
    public void Expect_is_needed_and_names_a_rule_of_the_variant()
    {
        Assert.Equal("no two, ever", Assert.Single(ModelLoader.Parse(With("""add { invariant "no two, ever" "d is Open"; }""", "no two, ever")).Variants[0].Expect));
        Assert.Contains("rename the rule", Problem("""add { invariant "deadlock" "d is Open"; }""", "deadlock"));
        Assert.Contains("it needs expect=", Problem("""remove "Guest.leave" """, ""));
        Assert.Contains("expect names 'no-such-rule'", Problem("""remove "Guest.leave" """, "no-such-rule"));
        Assert.Contains("has no variant 'w' (it has v)", Assert.Throws<ModelException>(() => ModelLoader.Parse(With("""remove "Guest.leave" """), "door.kdl", "w")).Message);
    }

    [Fact]
    public async Task Check_variants_holds_each_to_the_rule_it_names()
    {
        // The guard gone, somebody is locked in: the rule it names. With the guest unable to leave, nobody can lock: a deadlock, not that rule.
        var right = Write(With("""remove "Door.lock" "requires" """));
        var (exit, text) = await Cli("check", right, "--variants", "--out", _dir);
        Assert.True(exit == 1, text); // the model itself has a deadlock: shut with the guest inside
        Assert.Contains("variant v: breaks nobody-locked-in, as expected", text);

        var sound = Door.Replace("requires \"d is Open\"", "");
        var ok = await Cli("check", Write(With("""remove "Door.lock" "requires" """).Replace("requires \"d is Open\"", "")), "--variants", "--out", _dir, "--json");
        Assert.Equal(0, ok.Exit);
        var wrong = await Cli("check", Write(sound + "variant \"stays\" expect=\"nobody-locked-in\" {\n    remove \"Guest.leave\"\n}\n"), "--variants", "--out", _dir, "--json");
        Assert.Equal(1, wrong.Exit);
        var v = JsonNode.Parse(wrong.Out[wrong.Out.IndexOf("\n{", StringComparison.Ordinal)..])!["variants"]![0]!;
        Assert.False(v["ok"]!.GetValue<bool>());
        Assert.Equal("nobody-locked-in", v["missing"]![0]!.GetValue<string>());
        Assert.Equal("deadlock", v["alsoBreaks"]![0]!.GetValue<string>());
    }

    [Fact]
    public async Task Expand_prints_a_model_that_loads_by_itself_and_is_the_variant()
    {
        var path = Write(With("""change "Door.lock" "requires" from="g is Out" to="g in (In, Out)" """));
        var (exit, text) = await Cli("expand", path, "--variant", "v");
        Assert.Equal(0, exit);
        Assert.DoesNotContain("\nvariant ", text);
        var again = ModelLoader.Parse(text);
        var direct = ModelLoader.Load(path, "v");
        Assert.Equal("door-v", again.Name);
        Assert.Equal(StateSpace.Explore(direct).Edges.Select(e => e.ToString()), StateSpace.Explore(again).Edges.Select(e => e.ToString()));
        Assert.Equal(0, (await Cli("contract", path, "--variant", "v")).Exit);
        Assert.Equal(2, (await Cli("check", path, "--variant", "v", "--variants")).Exit);
    }

    [Theory]
    [InlineData("samples/order/order.kdl")]
    [InlineData("samples/timer/timer.kdl")]
    [InlineData("samples/sign-in/sign-in.kdl")]
    [InlineData("samples/runners/runners.kdl")]
    [InlineData("samples/weeks/weeks.kdl")]
    [InlineData("samples/poll/poll.kdl")]
    public void Written_nodes_read_back_the_same(string sample)
    {
        var nodes = KdlParser.Parse(File.ReadAllText(Models.Sample(sample)));
        var text = KdlWriter.Write(nodes);
        Assert.Equal(text, KdlWriter.Write(KdlParser.Parse(text)));
        Assert.Equal(nodes.Count, KdlParser.Parse(text).Count);
        var quoted = KdlWriter.Write([new KdlNode("a", ["q\"\\\n", 3L, null, true], new Dictionary<string, object?> { ["k"] = "#x" }, [], 1)]);
        Assert.Equal(new object?[] { "q\"\\\n", 3L, null, true }, KdlParser.Parse(quoted)[0].Args);
    }
}
