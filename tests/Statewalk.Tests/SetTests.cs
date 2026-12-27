using System.Text.Json.Nodes;
using Statewalk.Engine;
using Statewalk.Model;
using Statewalk.Tlc;

namespace Statewalk.Tests;

/// <summary>A field that holds any of its words: who has voted, which runners a job may use.</summary>
public class SetTests
{
    private static readonly string File = Models.Sample("samples/poll/poll.kdl");
    private static readonly Model.Model M = ModelLoader.Load(File);

    /// <summary>Sets of records and of words, one made from another, one read through a reference, and changes to them under a condition.</summary>
    private const string Tags = """
        model "tags"
        actor "ann" role="user"
        actor "bob" role="user"
        machine "Label" {
            state "Free" initial=#true terminal=#true
            instance "red"
            instance "blue"
        }
        machine "Box" {
            state "Open" initial=#true terminal=#true
            state "Shut" terminal=#true
            field "labels" set-of="Label"
            field "rights" set-of="read write" initial="write, read"
            field "other" ref="Box"
            field "by" ref="actor"
            instance "b1" { set "labels" "red"; }
            instance "b2"
            action "label" {
                param "with" ref="Label"
                requires "not with in labels"
                move from="Open" to="Open"
                add "labels" "with"
                set "by" "actor"
            }
            action "take" {
                requires "other == none and self != b1"
                move from="Open" to="Open" { set "labels" "b1.labels"; set "other" "b1"; }
            }
            action "shut" {
                requires "write in rights"
                case "self is Open and other != none and red in other.labels" { to "Shut"; set "rights" "if(by == none, none, read)"; }
                case "self is Open and labels == b1.labels" { to "Shut"; change "Box" where="it != self" { add "labels" "blue"; }; }
            }
            invariant "shut-has-labels" "self is Shut => labels != none"
        }
        """;

    private static string Problem(string from, string to)
    {
        Assert.Contains(from, Tags);
        return string.Join("\n", Assert.Throws<ModelException>(() => ModelLoader.Parse(Tags.Replace(from, to), "tags.kdl")).Problems);
    }

    [Fact]
    public void Everybody_votes_once()
    {
        var space = StateSpace.Explore(M);
        Assert.Empty(space.Violations);
        // Open: for each set of voters, from none in favour to all of them. Closed: the same without the empty one.
        Assert.Equal(20 + 19, space.States.Count);
        var bobVoted = space.States.First(w => w.Facts![M.SlotOf("p1", "voters")].Equals("bob") && w[0] == "Open");
        Assert.Equal(["bob guard already-voted"], Refusals.In(M, bobVoted).Where(p => p.Step.Action.Name == "vote").Select(p => $"{p.Step.Actor} {p.Reason} {p.ExpectedCode()}").Distinct());
        Assert.Contains("a-yes-has-a-voter", StateSpace.Explore(ModelLoader.Load(File, "forgets-who-voted")).Violations.Select(v => v.Rule));
        Assert.Contains("a-yes-has-a-voter", StateSpace.Explore(ModelLoader.Load(File, "keeps-the-count")).Violations.Select(v => v.Rule));
    }

    [Fact]
    public void A_set_is_the_same_whatever_order_it_is_told_in()
    {
        var voters = M.Machine("Poll").Field("voters")!;
        Assert.Equal("ann, bob", Values.FromJson("set", JsonNode.Parse("""["bob", "ann", "bob"]""")));
        Assert.Equal("none", Values.FromJson("set", JsonNode.Parse("[]")));
        Assert.Equal("ann, bob", Values.FromJson("set", JsonNode.Parse("\"bob,ann\"")));
        Assert.Null(Values.FromJson("set", JsonNode.Parse("[1]")));
        Assert.True(voters.Takes("ann, bob") && voters.Takes("none"));
        Assert.False(voters.Takes("ann, eve"));
    }

    [Fact]
    public void A_name_that_fits_nothing_is_a_problem()
    {
        Assert.Empty(StateSpace.Explore(ModelLoader.Parse(Tags, "tags.kdl")).Violations);
        Assert.Contains("'delete' is no value of 'rights'", Problem("write in rights", "delete in rights"));
        Assert.Contains("'by' is no set", Problem("write in rights", "ann in by"));
        Assert.Contains("'labels' and 'rights' have no value in common", Problem("set \"rights\" \"if(by == none, none, read)\"", "set \"rights\" \"labels\""));
        Assert.Contains("set-of= names actor, a machine or two or more words, not 'Lable'", Problem("set-of=\"Label\"", "set-of=\"Lable\""));
        Assert.Contains("which is none of read, write", Problem("set \"labels\" \"red\"", "set \"rights\" \"red\""));
        Assert.Contains("two sets are equal or not", Problem("labels == b1.labels", "labels < b1.labels"));
        Assert.Contains("a set cannot hold 'none'", Problem("set-of=\"read write\" initial=\"write, read\"", "set-of=\"none read write\""));
        Assert.Contains("set-of= names what it may hold, so type=", Problem("set-of=\"Label\"", "set-of=\"Label\" type=\"int\""));
    }

    [Fact]
    public void A_role_stands_for_everybody_who_has_it()
    {
        const string rooms = """
            model "rooms"
            actor "ann" role="staff"
            actor "bob" role="staff"
            actor "eve" role="guest"
            machine "Room" {
                state "Free" initial=#true
                state "Taken"
                field "by" ref="actor"
                instance "r1"
                action "take" {
                    requires "not (actor is guest)"
                    move from="Free" to="Taken"
                    set "by" "actor"
                }
                action "leave" {
                    move from="Taken" to="Free"
                    set "by" "none"
                }
                invariant "staff-only" "self is Taken => by in (staff)"
            }
            """;
        Model.Model Read(string from = "model", string to = "model") => ModelLoader.Parse(rooms.Replace(from, to), "rooms.kdl");
        var space = StateSpace.Explore(Read());
        Assert.Empty(space.Violations);
        Assert.Equal(3, space.States.Count); // Free, taken by ann, taken by bob.
        Assert.NotEmpty(StateSpace.Explore(Read("requires \"not (actor is guest)\"", "")).Violations);
        Assert.Contains("'gust' is no value of 'actor'", Assert.Throws<ModelException>(() => Read("actor is guest", "actor is gust")).Message);
        Assert.Contains("'staff' is an actor and a role of others too", Assert.Throws<ModelException>(() => Read("actor \"ann\"", "actor \"staff\"")).Message);
        Assert.Equal(3, StateSpace.Explore(Read("eve", "guest")).States.Count); // A role with the name of the one who has it.
    }

    [Fact]
    public async Task TLC_counts_the_same_worlds()
    {
        if (!OperatingSystem.IsLinux() || !TlcOwnershipTests.OnPath("docker")) return;
        var output = Directory.CreateTempSubdirectory("statewalk-tlc-sets-");
        try
        {
            foreach (var m in new[] { M, ModelLoader.Parse(Tags, "tags.kdl") })
            {
                var right = await TlcRunner.RunAsync(m, Path.Combine(output.FullName, m.Name));
                Assert.True(right.Completed && right.Findings.Count == 0, right.Output);
                Assert.Equal(StateSpace.Explore(m).States.Count, right.DistinctStates);
            }
            var broken = await TlcRunner.RunAsync(ModelLoader.Load(File, "keeps-the-count"), Path.Combine(output.FullName, "broken"));
            Assert.Contains(broken.Findings, f => f.Rule == "Inv_a_yes_has_a_voter");
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }
}
