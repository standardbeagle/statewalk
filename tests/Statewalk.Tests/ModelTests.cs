using Statewalk.Engine;
using Statewalk.Export;
using Statewalk.Kdl;
using Statewalk.Model;

namespace Statewalk.Tests;

public class KdlTests
{
    [Fact]
    public void Parses_nodes_arguments_properties_children_and_comments()
    {
        var nodes = KdlParser.Parse("""
            // a comment
            model "m"
            machine "A" {
                state "X" initial=#true terminal=false   /* inline */
                /- state "skipped"
                n 3 -2 1.5 #null; other "two words"
            }
            """);
        Assert.Equal(["model", "machine"], nodes.Select(n => n.Name));
        var machine = nodes[1];
        Assert.Equal("A", machine.Arg(0));
        Assert.Equal(["state", "n", "other"], machine.Children.Select(c => c.Name));
        var state = machine.Children[0];
        Assert.True(state.Flag("initial"));
        Assert.False(state.Flag("terminal"));
        Assert.Equal([3L, -2L, 1.5m, null], machine.Children[1].Args);
        Assert.Equal("two words", machine.Children[2].Arg(0));
    }

    [Fact]
    public void An_unclosed_block_is_refused_naming_the_file()
    {
        var e = Assert.Throws<KdlException>(() => KdlParser.Parse("machine \"A\" {\n  state \"X\"\n", "f.kdl"));
        Assert.Contains("f.kdl:", e.Message);
        Assert.Contains("not closed", e.Message);
    }
}

public class ModelLoaderTests
{
    [Fact]
    public void Loads_the_invitation_model()
    {
        var m = Models.Load(Models.Invitation);
        Assert.Equal("invite", m.Name);
        Assert.Equal("fresh", m.Fixture);
        Assert.Equal(["owner", "link1", "link2"], m.Instances.Select(i => i.Name));
        Assert.Equal(["Pending", "Current", "Unissued"], m.Initial.States);
        var reissue = m.Action("reissue")!;
        Assert.True(reissue.Creates);
        Assert.True(m.Action("expire")!.Environment);
        Assert.Equal("Invalid", m.Machine("Invitation").State("Void").ObserveAs);
    }

    private const string Guarded = """
        actor "ann" role="user"
        machine "Job" {
            state "Idle" initial=#true
            state "Done" terminal=#true
            instance "j1"
            action "finish" { move from="Idle" to="Done"; requires "count(Job, Done) == 0"; }
        }
        invariant "one" "count(Job, Done) <= 1"
        variant "free" expect="one" { remove "Job.finish" "requires" from="count(Job, Done) == 0"; }
        """;

    [Theory]
    [InlineData("model \"m\"", ModelKind.Application)]
    [InlineData("model \"m\" kind=\"application\"", ModelKind.Application)]
    [InlineData("model \"m\" kind=\"concept\"", ModelKind.Concept)]
    public void A_model_is_of_the_application_unless_it_says_it_is_a_concept_and_so_is_each_variant(string node, ModelKind kind)
    {
        var text = $"{node}\n{Guarded}";
        Assert.Equal(kind, ModelLoader.Parse(text).Kind);
        Assert.Equal(("m-free", kind), (ModelLoader.Parse(text, variant: "free").Name, ModelLoader.Parse(text, variant: "free").Kind));
        // What expand prints is a model of its own, of the same kind.
        Assert.Equal(kind, ModelLoader.Parse(KdlWriter.Write(ModelLoader.ExpandText(text, "m.kdl", "free"))).Kind);
    }

    [Theory]
    [InlineData("\"Concept\"")]
    [InlineData("\"design\"")]
    [InlineData("#null")]
    [InlineData("#true")]
    public void An_unknown_kind_is_a_problem_with_its_line(string kind)
    {
        var e = Assert.Throws<ModelException>(() => ModelLoader.Parse($"// first\nmodel \"m\" kind={kind}\n{Guarded}", "m.kdl"));
        Assert.Contains("is neither application nor concept", Assert.Single(e.Problems));
        Assert.StartsWith("m.kdl:2: ", e.Problems[0]);
    }

    [Fact]
    public void Reports_every_problem_at_once()
    {
        var e = Assert.Throws<ModelException>(() => Models.Load("""
            model "bad"
            actor "a" role="r"
            machine "M" {
                state "A"
                state "B"
                instance "i"
                action "go" {
                    move from="A" to="Nowhere"
                    roles "ghost"
                    effect instance="j" from="A" to="B"
                    requires "i is Missing"
                }
                action "p" {
                    move from="B" to="A"
                    param "n" type="int"
                }
            }
            invariant "x" "count(Other, A) <= 1"
            """));
        var text = string.Join("\n", e.Problems);
        Assert.Contains("move to 'Nowhere'", text);
        Assert.Contains("role 'ghost' is held by no actor", text);
        Assert.Contains("unknown instance 'j'", text);
        Assert.Contains("'i' has no state 'Missing'", text);
        Assert.Contains("param 'n' needs default", text);
        Assert.Contains("unknown machine 'Other'", text);
        Assert.True(e.Problems.Count >= 6);
    }

    [Fact]
    public void A_nondeterministic_action_is_refused()
    {
        var e = Assert.Throws<ModelException>(() => Models.Load("""
            model "m"
            actor "a" role="r"
            machine "M" {
                state "A"; state "B"; state "C"
                instance "i"
                action "go" { move from="A" to="B"; move from="A" to="C"; }
            }
            """));
        Assert.Contains(e.Problems, p => p.Contains("not deterministic"));
    }
}

public class ExprTests
{
    private static readonly Model.Model M = Models.Load(Models.Invitation);

    [Theory]
    [InlineData("owner is Pending", true)]
    [InlineData("owner is Active", false)]
    [InlineData("link1 in (Void, Current)", true)]
    [InlineData("count(Invitation, Current) == 1", true)]
    [InlineData("count(Invitation, Current, Unissued) >= 2", true)]
    [InlineData("owner is Active => link1 is Accepted", true)]
    [InlineData("not (owner is Pending) or link2 is Current", false)]
    [InlineData("owner is Pending and (link1 is Current and count(Invitation, Accepted) < 1)", true)]
    public void Evaluates_over_a_world(string text, bool expected) =>
        Assert.Equal(expected, ExprParser.Parse(text).Holds(M, M.Initial));

    [Theory]
    [InlineData("owner is")]
    [InlineData("count(Invitation) <= 1")]
    [InlineData("owner was Active")]
    [InlineData("count(Invitation, A) owner")]
    public void Refuses_malformed_text(string text) => Assert.Throws<ExprException>(() => ExprParser.Parse(text));
}

public class StateSpaceTests
{
    private static readonly Model.Model M = Models.Load(Models.Invitation);

    [Fact]
    public void Applies_moves_and_both_kinds_of_effect()
    {
        var reissue = M.Action("reissue")!;
        var after = Semantics.Apply(M, M.Initial, reissue, "link2")!;
        Assert.Equal(["Pending", "Void", "Current"], after.States);
        var accepted = Semantics.Apply(M, after, M.Action("accept")!, "link2")!;
        Assert.Equal(["Active", "Void", "Accepted"], accepted.States);
        Assert.Null(Semantics.Apply(M, accepted, reissue, "link2"));
    }

    [Fact]
    public void Explores_every_reachable_world_breadth_first()
    {
        var space = StateSpace.Explore(M);
        // owner Pending: (Current,Unissued) (Void,Current) (Expired,Unissued) (Void,Expired) (Expired,Current) (Void,Void)? no.
        Assert.Equal(M.Initial, space.States[0]);
        Assert.All(space.States, w => Assert.True(space.Reachable(w)));
        Assert.Empty(space.Violations);
        var deepest = space.States.Last();
        Assert.Equal(space.PathTo(deepest).Count, space.States.Max(w => space.PathTo(w).Count));
        Assert.Contains(space.LocalTransitions(), t => t.Action == "reissue" && t.Instance == "link2");
        Assert.Empty(space.UnreachableMoves());
    }

    [Fact]
    public void Finds_a_deadlock_and_a_broken_invariant_with_the_shortest_path()
    {
        var m = Models.Load("""
            model "d"
            actor "a" role="r"
            machine "M" {
                state "A" initial=#true
                state "B"
                state "C"
                instance "i"
                action "toB" { move from="A" to="B"; }
                action "toC" { move from="B" to="C"; }
                action "back" { move from="A" to="A"; }
            }
            invariant "never-c" "not (i is C)"
            """);
        var space = StateSpace.Explore(m);
        var deadlock = Assert.Single(space.Violations, v => v.Kind == "deadlock");
        Assert.Equal(["C"], deadlock.State.States);
        Assert.Equal(["toB", "toC"], deadlock.Path.Select(s => s.Action.Name));
        var inv = Assert.Single(space.Violations, v => v.Kind == "invariant");
        Assert.Equal("never-c", inv.Rule);
        Assert.Equal(2, inv.Path.Count);
    }

    /// <summary>A lock that only a run's effects move; <paramref name="free"/> goes on its Free state.</summary>
    private static Model.Model WithALock(string free, string releases) => Models.Load($$"""
        model "lock"
        actor "a" role="r"
        machine "Lock" {
            state "Free" initial=#true {{free}}
            state "Held"
            instance "l"
        }
        machine "Run" {
            state "Idle" initial=#true
            state "In"
            state "Out" terminal=#true
            instance "r1"
            action "enter" { move from="Idle" to="In"; requires "l is Free"; effect instance="l" from="Free" to="Held"; }
            action "leave" { move from="In" to="Out"; {{releases}} }
        }
        """);

    [Theory]
    [InlineData("", "")]
    [InlineData("", "effect instance=\"l\" from=\"Held\" to=\"Free\";")]
    [InlineData("terminal=#true", "effect instance=\"l\" from=\"Held\" to=\"Free\";")]
    public void A_machine_that_never_acts_does_not_make_a_finished_world_a_deadlock(string free, string releases) =>
        Assert.Empty(StateSpace.Explore(WithALock(free, releases)).Violations);

    [Fact]
    public void A_machine_that_never_acts_but_marks_its_ends_is_a_deadlock_in_any_other_state()
    {
        var deadlock = Assert.Single(StateSpace.Explore(WithALock("terminal=#true", "")).Violations);

        Assert.Equal("deadlock", deadlock.Kind);
        Assert.Equal(["Held", "Out"], deadlock.State.States);
    }

    [Fact]
    public void Tla_settles_a_machine_that_never_acts_as_exploration_does()
    {
        Assert.Contains("/\\ st_l \\in {\"Free\", \"Held\"}\n    /\\ st_r1 \\in {\"Out\"}", Settled(TlaExport.Module(WithALock("", ""))));
        Assert.Contains("/\\ st_l \\in {\"Free\"}\n    /\\ st_r1 \\in {\"Out\"}", Settled(TlaExport.Module(WithALock("terminal=#true", ""))));

        static string Settled(string tla) => tla.Replace("\r", "").Split("Settled ==\n")[1];
    }

    [Fact]
    public void Every_requires_of_an_action_must_hold_not_only_the_last()
    {
        // 1.3.0 kept only the last `requires` of an action: "go" moved with x Off, and a model that wrote its guard in
        // two lines passed on states it meant to exclude (dev-setup's ci-wait, 2026-12-21).
        var m = Models.Load("""
            model "two-requires"
            actor "a" role="r"
            machine "S" {
                state "Off" initial=#true terminal=#true
                state "On" terminal=#true
                instance "x" initial="Off"
                instance "y" initial="Off"
                action "on" { move from="Off" to="On"; }
            }
            machine "A" {
                state "Idle" initial=#true terminal=#true
                state "Moved" terminal=#true
                instance "a" initial="Idle"
                action "go" { move from="Idle" to="Moved"; requires "x is On"; requires "y is On"; }
            }
            invariant "moved-only-when-both" "a is Moved => (x is On and y is On)"
            """);
        var space = StateSpace.Explore(m);
        Assert.DoesNotContain(space.Violations, v => v.Kind == "invariant");
        Assert.Equal("(x is On) and (y is On)", m.Action("go")!.RequiresText);
    }

    [Fact]
    public void A_bound_requires_and_a_plain_one_on_one_action_are_refused()
    {
        var e = Assert.ThrowsAny<Exception>(() => Models.Load("""
            model "mixed"
            actor "a" role="r"
            machine "S" {
                state "Off" initial=#true terminal=#true
                state "On" terminal=#true
                instance "x" initial="Off"
                action "go" { move from="Off" to="On"; requires "x is Off" bound=#true; requires "x is Off"; }
            }
            """));
        Assert.Contains("requires", e.Message);
    }

    [Fact]
    public void Navigate_uses_only_the_named_actors_steps()
    {
        var path = Planner.To(M, M.Initial, "link1", "Void")!;
        Assert.Equal(["reissue on link2 as ops"], path.Select(s => s.ToString()));
        Assert.Null(Planner.To(M, M.Initial, "link1", "Void", actor: "olive"));
        var viaClock = Planner.To(M, M.Initial, "link1", "Expired")!;
        Assert.Equal("clock", Assert.Single(viaClock).Actor);
    }

    [Fact]
    public void Refusal_probes_skip_environment_and_unborn_instances_but_try_a_guarded_create()
    {
        var accepted = Semantics.Apply(M, M.Initial, M.Action("accept")!, "link1")!;
        var probes = Refusals.In(M, accepted).ToList();
        Assert.DoesNotContain(probes, p => p.Step.Action.Name == "expire");
        var create = Assert.Single(probes, p => p.Step.Action.Name == "reissue");
        Assert.Equal(("link2", "guard", "ops"), (create.Step.Instance, create.Reason, create.Step.Actor));
        Assert.Contains(probes, p => p.Step.Action.Name == "accept" && p.Step.Instance == "link1" && p.Reason == "state");
        var initialProbes = Refusals.In(M, M.Initial).ToList();
        Assert.Contains(initialProbes, p => p.Step.ToString() == "accept on link1 as bob" && p.Reason == "role");
        Assert.DoesNotContain(initialProbes, p => p.Step.Instance == "link2" && p.Step.Action.Name == "accept");
    }
}

public class BoundTests
{
    [Fact]
    public void A_guard_marked_bound_is_never_probed()
    {
        var m = Models.Load("""
            model "b"
            actor "a" role="r"
            machine "M" {
                state "None" unborn=#true
                state "On" initial=#true
                instance "i" initial="On"
                instance "j" initial="None"
                action "spawn" { move from="On" to="On"; requires "j is None" bound=#true; effect instance="j" from="None" to="On"; }
                action "rule" { move from="On" to="On"; requires "j is None"; }
            }
            """);
        var after = Semantics.Apply(m, m.Initial, m.Action("spawn")!, "i")!;
        var probes = Refusals.In(m, after).Select(p => p.Step.ToString()).ToList();
        Assert.DoesNotContain(probes, p => p.StartsWith("spawn"));
        Assert.Contains(probes, p => p.StartsWith("rule on i"));
    }
}

public class ExportTests
{
    private static readonly Model.Model M = Models.Load(Models.Invitation);

    [Fact]
    public void Tla_has_one_action_per_action_and_instance_and_the_invariants()
    {
        var tla = TlaExport.Module(M);
        Assert.Contains("---- MODULE invite ----", tla);
        Assert.Contains("VARIABLES st_owner, st_link1, st_link2", tla);
        Assert.Contains("accept_link1 ==", tla);
        Assert.Contains("reissue_link2 ==", tla);
        Assert.Contains("st_link1' = CASE st_link1 = \"Current\" -> \"Void\" [] OTHER -> st_link1", tla);
        Assert.Contains("st_owner' = CASE st_owner = \"Pending\" -> \"Active\" [] OTHER -> st_owner", tla);
        Assert.Contains("Inv_one_current == ((IF st_link1 \\in {\"Current\"} THEN 1 ELSE 0) + (IF st_link2 \\in {\"Current\"} THEN 1 ELSE 0)) =< 1", tla.Replace("(((", "(("));
        Assert.Contains("Done == (Settled \\/ AtCapacity) /\\ UNCHANGED vars", tla);
        Assert.EndsWith("====\n", tla);
        Assert.All([tla, TlaExport.Config(M), MermaidExport.Render(M), .. Statewalk.Gen.Generator.Generate(M).Select(g => g.Text)], text => Assert.DoesNotContain('\r', text));
        var cfg = TlaExport.Config(M);
        Assert.Contains("INVARIANT Inv_active_means_accepted", cfg);
        Assert.Contains("CHECK_DEADLOCK TRUE", cfg);
    }

    [Fact]
    public void Mermaid_draws_each_machine()
    {
        var mmd = MermaidExport.Render(M);
        Assert.Equal(2, mmd.Split("stateDiagram-v2").Length - 1);
        Assert.Contains("Current --> Accepted : accept by invitee [owner is Pending] / owner Pending→Active", mmd);
        Assert.Contains("Unissued --> Current : reissue by host [owner is Pending] / other Invitation Current→Void", mmd);
        Assert.Contains("[*] --> Unissued", mmd);
        Assert.Contains("Accepted --> [*]", mmd);
    }

    [Fact]
    public void Parses_a_tlc_invariant_trace()
    {
        const string output = """
            TLC2 Version 2.19
            Error: Invariant Inv_one_current is violated.
            Error: The behavior up to this point is:
            State 1: <Initial predicate>
            /\ st_owner = "Pending"
            /\ st_link1 = "Current"

            State 2: <reissue_link2 line 30, col 5 to line 35, col 40 of module invite>
            /\ st_owner = "Pending"
            /\ st_link1 = "Current"

            12 states generated, 7 distinct states found, 0 states left on queue.
            """;
        var r = Tlc.TlcRunner.Parse(output, 12);
        var f = Assert.Single(r.Findings);
        Assert.Equal(("invariant", "Inv_one_current"), (f.Kind, f.Rule));
        Assert.Equal(["Initial", "reissue_link2"], f.Trace.Select(s => s.Action));
        Assert.Equal("Current", f.Trace[1].Values["st_link1"]);
        Assert.Equal(7, r.DistinctStates);
    }

    [Fact]
    public void Parses_a_clean_tlc_run()
    {
        var r = Tlc.TlcRunner.Parse("Model checking completed. No error has been found.\n40 states generated, 9 distinct states found, 0 states left on queue.\n", 0);
        Assert.True(r.Completed);
        Assert.Empty(r.Findings);
        Assert.Equal(40, r.StatesGenerated);
    }
}
