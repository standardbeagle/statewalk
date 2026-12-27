using Statewalk.Engine;
using Statewalk.Model;
using Statewalk.Tlc;

namespace Statewalk.Tests;

/// <summary>
/// What an expression over data means at its edges: values of different sorts, a guard beside a state its action cannot leave, a reference that names the
/// acting record. Each was once read wrong without a word, or by check and TLC in two ways.
/// </summary>
public class MeaningTests
{
    private const string FlagAsWord = """
        model "bool-is-true"
        actor "ann" role="user"
        machine "Door" {
            state "Shut" initial=#true terminal=#true
            state "Wide" terminal=#true
            field "unlocked" type="bool"
            instance "d1"
            action "unlock" {
                case "not unlocked" { set "unlocked" #true; }
            }
            action "open" {
                requires "unlocked is true"
                move from="Shut" to="Wide"
            }
        }
        """;

    private const string NumberWords = """
        model "number-words"
        actor "ann" role="user"
        machine "Box" {
            state "Here" initial=#true terminal=#true
            field "size" one-of="1 2 3"
            instance "b1"
            action "grow" {
                case "size == '1'" { set "size" "'2'"; }
                case "size == '2'" { set "size" "'3'"; }
            }
            invariant "stays-small" "not (size in (2, 3))"
        }
        """;

    private const string FlagParam = """
        model "bool-param-field"
        actor "ann" role="user"
        machine "Job" {
            state "Here" initial=#true terminal=#true
            field "urgent" type="bool"
            instance "j1"
            action "flip" {
                param "now" type="bool" default="false"
                requires "now == urgent"
                set "urgent" "not now"
            }
        }
        """;

    private const string GuardOrNone = """
        model "guard-or-none"
        actor "ann" role="user"
        machine "Runner" {
            state "Up" initial=#true terminal=#true
            state "Down" terminal=#true
            instance "r1"
            action "dies" { move from="Up" to="Down"; }
            action "returns" { move from="Down" to="Up"; }
        }
        machine "Job" {
            state "Here" initial=#true terminal=#true
            field "runner" ref="Runner"
            instance "j1"
            action "place" {
                param "on" ref="Runner"
                requires "runner == none or runner is Down"
                move from="Here" to="Here"
                set "runner" "on"
            }
        }
        """;

    private const string GuardOutsideMoves = """
        model "guard-outside-moves"
        actor "ann" role="user"
        machine "Runner" {
            state "Up" initial=#true terminal=#true
            state "Down" terminal=#true
            instance "r1"
            action "dies" { move from="Up" to="Down"; }
            action "returns" { move from="Down" to="Up"; }
        }
        machine "Job" {
            state "Waiting" initial=#true terminal=#true
            state "Running" terminal=#true
            state "Done" terminal=#true
            field "runner" ref="Runner"
            instance "j1"
            action "start" {
                param "on" ref="Runner"
                move from="Waiting" to="Running"
                set "runner" "on"
            }
            action "ends" {
                requires "runner is Up"
                move from="Running" to="Done"
                set "runner" "none"
            }
        }
        """;

    private const string FlagFromState = """
        model "flag-from-state"
        actor "ann" role="user"
        machine "Door" {
            state "Shut" initial=#true terminal=#true
            state "Wide" terminal=#true
            field "seen" type="bool"
            instance "d1"
            action "open" { move from="Shut" to="Wide"; }
            action "close" { move from="Wide" to="Shut"; }
            action "look" { set "seen" "self is Wide"; }
            invariant "reads-it" "seen or not seen"
        }
        """;

    private const string SetLet = """
        model "set-let-through"
        actor "ann" role="user"
        machine "Runner" {
            state "Here" initial=#true terminal=#true
            field "jobs" set-of="light heavy"
            let "idle" "jobs == none"
            instance "r1"
            action "load" {
                case "jobs == none" { add "jobs" "light"; }
            }
        }
        machine "Job" {
            state "Waiting" initial=#true terminal=#true
            state "Running" terminal=#true
            field "runner" ref="Runner" initial="r1"
            instance "j1"
            action "start" {
                requires "runner.idle"
                move from="Waiting" to="Running"
            }
        }
        """;

    private const string WordOutside = """
        model "word-outside"
        actor "ann" role="user"
        machine "Account" {
            state "Here" initial=#true terminal=#true
            field "lock" one-of="none timed"
            field "wanted" one-of="none timed manual"
            instance "a1"
            action "ask" {
                param "kind" one-of="none timed manual"
                set "wanted" "kind"
            }
            action "apply" { set "lock" "wanted"; }
            invariant "reads-it" "lock == timed or lock != timed"
        }
        """;

    private const string NoSuchField = """
        model "field-or-param"
        actor "ann" role="user"
        machine "Runner" {
            state "Here" initial=#true terminal=#true
            field "cores" type="int" min=0 max=3
            instance "r1"
        }
        machine "Job" {
            state "Waiting" initial=#true terminal=#true
            state "Running" terminal=#true
            instance "j1"
            action "start" {
                param "on" ref="Runner"
                param "size" type="int" min=1 max=2 default="1"
                requires "on.size >= size"
                move from="Waiting" to="Running"
            }
        }
        """;

    private const string SetIsNone = """
        model "set-is-none"
        actor "ann" role="user"
        actor "bob" role="user"
        machine "Poll" {
            state "Open" initial=#true terminal=#true
            state "Closed" terminal=#true
            field "voters" set-of="actor"
            instance "p1"
            action "vote" {
                requires "not actor in voters"
                move from="Open" to="Open"
                add "voters" "actor"
            }
            action "close" {
                requires "not (voters is none)"
                move from="Open" to="Closed"
            }
        }
        """;

    private const string ChangeItself = """
        model "change-itself"
        actor "ann" role="user"
        machine "Job" {
            state "Open" initial=#true terminal=#true
            state "Shut" terminal=#true
            instance "a"
            instance "b"
            action "shut" {
                param "other" ref="Job"
                requires "other == self"
                change "other" { to "Shut"; }
            }
        }
        """;

    private const string Swap = """
        model "swap-and-order"
        actor "ann" role="user"
        machine "Cell" {
            state "Here" initial=#true terminal=#true
            field "v" type="int" min=0 max=2
            instance "c1" { set "v" 1; }
            instance "c2" { set "v" 2; }
            action "trade" {
                param "other" ref="Cell"
                requires "other != self"
                set "v" "other.v"
                change "other" { set "v" "v"; }
            }
            action "step" {
                case "v == 2" { set "v" 0; }
                case "v >= 1" { set "v" 2; }
            }
        }
        """;

    public static TheoryData<string, int> Right => new() { { FlagAsWord, 3 }, { FlagParam, 2 }, { GuardOrNone, 4 }, { GuardOutsideMoves, 6 }, { FlagFromState, 4 }, { SetLet, 4 }, { SetIsNone, 7 }, { Swap, 8 } };

    private static string Problem(string text) => string.Join("\n", Assert.Throws<ModelException>(() => ModelLoader.Parse(text, "m.kdl")).Problems);

    [Theory]
    [MemberData(nameof(Right))]
    public async Task Check_and_TLC_find_the_same_worlds(string text, int worlds)
    {
        var model = ModelLoader.Parse(text, "m.kdl");
        var space = StateSpace.Explore(model);
        Assert.Empty(space.Violations);
        Assert.Equal(worlds, space.States.Count);
        if (!OperatingSystem.IsLinux() || !TlcOwnershipTests.OnPath("docker")) return;
        var output = Directory.CreateTempSubdirectory("statewalk-tlc-meaning-");
        try
        {
            var tlc = await TlcRunner.RunAsync(model, output.FullName);
            Assert.True(tlc.Completed && tlc.Findings.Count == 0, tlc.Output);
            Assert.Equal(worlds, tlc.DistinctStates);
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_rule_that_does_not_hold_is_broken()
    {
        Assert.Equal(["stays-small"], StateSpace.Explore(ModelLoader.Parse(NumberWords, "m.kdl")).Violations.Select(v => v.Rule).Distinct());
        var outside = StateSpace.Explore(ModelLoader.Parse(WordOutside, "m.kdl")).Violations.First();
        Assert.Equal(("range", "Account.lock is one of none, timed"), (outside.Kind, outside.Rule));
        var itself = StateSpace.Explore(ModelLoader.Parse(ChangeItself, "m.kdl")).Violations.First();
        Assert.Equal("none", itself.Kind);
        Assert.Contains("names the acting record itself", itself.Rule);
    }

    [Fact]
    public void Values_of_different_sorts_are_a_problem()
    {
        Assert.Contains("a Runner has no field and no let 'size'", Problem(NoSuchField));
        Assert.Contains("'unlocked' is true or false, never 'maybe'", Problem(FlagAsWord.Replace("unlocked is true", "unlocked is maybe")));
        Assert.Contains("'unlocked' is true or false and '1' is a number", Problem(FlagAsWord.Replace("unlocked is true", "unlocked == 1")));
        Assert.Contains("'size' is no number, and '<=' compares numbers", Problem(NumberWords.Replace("not (size in (2, 3))", "size <= 2")));
        Assert.Contains("'v' is a number, never 'two'", Problem(Swap.Replace("v >= 1", "v in (1, two)")));
        Assert.Contains("'other.v' is a number and 'actor' is a word", Problem(Swap.Replace("other != self", "other.v == actor")));
        Assert.Contains("'voters' is a set: ask for a member with 'ann in voters'", Problem(SetIsNone.Replace("voters is none", "voters is ann")));
        Assert.Contains("sum adds up numbers, and 'Door.unlocked' is none", Problem(FlagAsWord.Replace("unlocked is true", "sum(Door.unlocked where it == self) == 1")));
        Assert.Contains("param 'r1' names a record and has the name of an instance", Problem(GuardOrNone.Replace("\"on\"", "\"r1\"")));
    }
}
