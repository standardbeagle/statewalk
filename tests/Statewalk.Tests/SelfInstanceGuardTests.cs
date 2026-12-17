using Statewalk.Engine;
using Statewalk.Export;
using Statewalk.Model;

namespace Statewalk.Tests;

/// <summary>
/// A guard that names the acting instance (testwalk#6): two instances of one machine share an action, and a
/// guard differs by which one acts. <c>self is pA</c> read pA only as a state and was refused.
/// </summary>
public class SelfInstanceGuardTests
{
    private static Model.Model Load(string requires, string extraState = "") => ModelLoader.Parse($$"""
        model "poll"
        actor "a" role="owner"
        machine "Poll" {
            state "Idle" initial=#true
            state "Done" terminal=#true
            {{extraState}}
            instance "pA"
            instance "pB"
            action "land" {
                move from="Idle" to="Done"
                roles "owner"
                requires "{{requires}}"
            }
        }
        """, "poll.kdl");

    private static bool Allows(Model.Model model, string instance) =>
        model.Machines[0].Actions[0].Requires!.Holds(model, model.Initial, instance);

    [Theory]
    [InlineData("self is pA", true, false)]
    [InlineData("self in (pA, pB)", true, true)]
    [InlineData("self == pA", true, false)]
    [InlineData("self != pA", false, true)]
    [InlineData("self is pB and self is Idle", false, true)]
    [InlineData("not (self == pA)", false, true)]
    public void A_guard_can_name_the_acting_instance(string requires, bool pA, bool pB)
    {
        var model = Load(requires);
        Assert.Equal(pA, Allows(model, "pA"));
        Assert.Equal(pB, Allows(model, "pB"));
    }

    [Fact]
    public void A_name_that_is_both_a_state_and_an_instance_reads_as_the_state()
    {
        var model = Load("self is pA", "state \"pA\"");
        Assert.False(Allows(model, "pA"));
    }

    [Theory]
    [InlineData("self is pC", "no state or instance 'pC'")]
    [InlineData("self == pC", "no instance 'pC'")]
    public void A_name_that_is_neither_is_refused(string requires, string message)
    {
        var e = Assert.Throws<ModelException>(() => Load(requires));
        Assert.Contains(e.Problems, p => p.Contains(message));
    }

    [Fact]
    public void Only_the_named_instance_takes_the_action_in_the_explored_space_and_in_TLA()
    {
        var model = Load("self is pA");
        var space = StateSpace.Explore(model);
        Assert.DoesNotContain(space.States, w => w[model.IndexOf("pB")] == "Done");
        Assert.Contains(space.States, w => w[model.IndexOf("pA")] == "Done");
        var tla = TlaExport.Module(model);
        Assert.Contains("TRUE", tla);
        Assert.Contains("FALSE", tla);
    }
}
