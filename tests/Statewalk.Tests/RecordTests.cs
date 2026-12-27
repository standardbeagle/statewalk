using Statewalk.Contract;
using Statewalk.Engine;
using Statewalk.Gen;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;
using Statewalk.Tlc;

namespace Statewalk.Tests;

/// <summary>Records that refer to each other: reads through a reference, sums and conditions over records, and changes to others.</summary>
public class RecordTests
{
    private static readonly string File = Models.Sample("samples/runners/runners.kdl");
    private static readonly Model.Model M = ModelLoader.Load(File);

    /// <summary>A shelf whose slots are put to use by a creating action, read through a reference that is none until then.</summary>
    private const string Shelf = """
        model "shelf"
        actor "ann" role="user"
        machine "Slot" {
            state "Free" initial=#true terminal=#true
            state "Taken" terminal=#true
            field "last" ref="Box"
            instance "s1"
            instance "s2"
            action "free" {
                requires "self is Taken and last is Gone"
                case "last.heavy" { to "Free"; set "last" "none"; }
                else { to "Free"; }
            }
        }
        machine "Box" {
            state "Absent" unborn=#true
            state "Here" terminal=#true
            state "Gone" terminal=#true
            field "heavy" type="bool"
            field "slot" ref="Slot"
            instance "b1" initial="Absent" { set "heavy" #true; }
            instance "b2" initial="Absent"
            let "alone" "not any(Box where it != self and slot == self.slot and state is Here)"
            action "bring" creates=#true {
                param "to" ref="Slot"
                requires "to is Free"
                move from="Absent" to="Here" { set "slot" "to"; }
                change "to" { to "Taken"; set "last" "self"; }
            }
            action "take" {
                requires "alone"
                move from="Here" to="Gone"
            }
            invariant "one-box-to-a-slot" "self is Here => alone and slot.last == self"
        }
        invariant "all-in-a-slot" "all(Box where state is Here => slot != none) and count(Box where state is Here) <= 2"
        """;

    private static string Problem(string change, string to, string? text = null)
    {
        text ??= System.IO.File.ReadAllText(File);
        Assert.Contains(change, text);
        return string.Join("\n", Assert.Throws<ModelException>(() => Models.Load(text.Replace(change, to))).Problems);
    }

    [Fact]
    public void What_is_read_of_other_records_decides_and_a_change_reaches_every_record_it_is_about()
    {
        var space = StateSpace.Explore(M);
        Assert.Empty(space.Violations);
        Assert.Empty(space.UnreachableMoves());
        int At(string slot) => M.DataSlots.ToList().FindIndex(s => $"{s.Instance.Name}.{s.Field.Name}" == slot);
        // The big runner holds one job of two cores and the small job, never both jobs of two.
        Assert.Contains(space.States, w => Equals(w.Facts![At("build.runner")], "big") && Equals(w.Facts[At("lint.runner")], "big"));
        Assert.DoesNotContain(space.States, w => Equals(w.Facts![At("build.runner")], "big") && Equals(w.Facts[At("suite.runner")], "big"));
        Assert.DoesNotContain(space.States, w => Equals(w.Facts![At("build.runner")], "small"));
        var death = space.Edges.First(e => e.Step.Action.Name == "dies" && e.Step.Instance == "big" && Equals(e.From.Facts![At("build.runner")], "big") && Equals(e.From.Facts[At("lint.runner")], "big"));
        Assert.Equal(["Waiting", "Waiting"], new[] { "build", "lint" }.Select(j => death.To[M.IndexOf(j)]));
        Assert.Equal(["none", "none"], new[] { "build.runner", "lint.runner" }.Select(s => death.To.Facts![At(s)]));
        Assert.Empty(StateSpace.Explore(Models.Load(Shelf)).Violations);
    }

    [Fact]
    public void Each_variant_breaks_its_rule()
    {
        foreach (var v in M.Variants)
            Assert.Contains(StateSpace.Explore(ModelLoader.Load(File, v.Name)).Violations, x => x.Rule == v.Expect[0]);
    }

    [Fact]
    public async Task The_generated_scenarios_agree_with_the_model_and_cover_it()
    {
        foreach (var m in new[] { M, Models.Load(Shelf) })
        {
            var coverage = new Coverage();
            var runner = new ScenarioRunner(m, new ModelFake(m), new RunOptions { Refusals = true }, coverage);
            foreach (var f in Generator.Generate(m))
            foreach (var s in ScenarioParser.Parse(f.Text, f.FileName).Scenarios)
            {
                var r = await runner.RunAsync(s);
                Assert.True(r.Outcome == Outcome.Passed, $"{f.FileName}: {s.Name}: {r.Failure?.Message}");
            }
            var (t, p, refusals) = Coverage.Targets(StateSpace.Explore(m));
            Assert.Subset(coverage.Transitions, t.ToHashSet());
            Assert.Subset(coverage.Pairs, p.ToHashSet());
            Assert.Subset(coverage.Refusals, refusals.ToHashSet());
        }
    }

    [Fact]
    public void A_refusal_says_which_of_the_codes_fits_the_world()
    {
        var space = StateSpace.Explore(M);
        var codes = space.States.SelectMany(w => Refusals.In(M, w).Select(p => (Down: w[M.IndexOf(p.Step.Action.Bound!["on"]!.ToString()!)] == "Down", p.Reason, Code: p.ExpectedCode()))).Distinct().ToList();
        Assert.All(codes.Where(c => c.Reason == "guard"), c => Assert.Equal(c.Down ? "runner-down" : "no-room", c.Code));
        Assert.Contains(codes, c => c.Code == "no-room");
        Assert.All(codes.Where(c => c.Reason == "state"), c => Assert.Equal("not-waiting", c.Code));
    }

    [Fact]
    public void A_read_through_a_reference_that_is_none_is_a_fault_in_the_model()
    {
        const string Read = " reads through a reference that is none", Change = Read + ", or changes through one that is none or names the acting record itself";
        Violation One(string from, string to) => Assert.Single(StateSpace.Explore(Models.Load(System.IO.File.ReadAllText(File).Split("variant \"books")[0].Replace(from, to))).Violations, v => v.Kind == "none");
        Assert.Equal("invariant a-running-job-has-a-runner-that-is-up" + Read, One("self is Running => runner != none and runner is Up", "runner is Up or self is not-running".Replace("self is not-running", "self is Waiting")).Rule);
        Assert.Equal("Job.ends" + Read, One("move from=\"Running\" to=\"Done\" { set \"runner\" \"none\"; }", "requires \"runner is Up\"\n case \"self is Running\" { to \"Done\"; }").Rule);
        Assert.Equal("Job.ends" + Change, One("move from=\"Running\" to=\"Done\" { set \"runner\" \"none\"; }", "case \"self is Waiting\" { change \"runner\" { set \"cores\" 1; }; }").Rule);
    }

    [Fact]
    public void A_name_that_fits_nothing_is_a_problem()
    {
        Assert.Contains("refers to machine 'Runer', which the model does not declare", Problem("field \"runner\" ref=\"Runner\"", "field \"runner\" ref=\"Runer\""));
        Assert.Contains("'runner' refers to a Runner, which has no state 'Upp'", Problem("runner != none and runner is Up", "runner != none and runner is Upp"));
        Assert.Contains("no field, let or param is named 'coress' there", Problem("on.used + cores <= on.cores\"\n", "on.used + cores <= on.coress\"\n", System.IO.File.ReadAllText(File).Split("variant \"books")[0]));
        Assert.Contains("'runner' is never a Job", Problem("runner != none and runner is Up", "runner != self"));
        Assert.Contains("unknown machine 'Jb'", Problem("sum(Job.cores where", "sum(Jb.cores where"));
        Assert.Contains("let 'used' reads itself", Problem("sum(Job.cores where state is Running and", "sum(Job.cores where self.used == 1 and"));
        Assert.Contains("cores 4 is outside 1 to 3", Problem("set \"cores\" 3", "set \"cores\" 4"));
        Assert.Contains("its machine has no field 'core'", Problem("instance \"small\" { set \"cores\" 1; }", "instance \"small\" { set \"core\" 1; }"));
        Assert.Contains("a reference names one record, so where= has no meaning", Problem("change \"Job\" where=\"runner == self\"", "change \"on\" where=\"cores == 1\"", System.IO.File.ReadAllText(File).Replace("action \"dies\" environment=#true description=\"it stops answering: its jobs wait again\" {", "action \"dies\" {\n param \"on\" ref=\"Job\"")));
    }

    [Fact]
    public void The_contract_says_what_was_written()
    {
        var text = ContractView.Text(M);
        Assert.Contains("change Job where runner == self: to Waiting; set runner none", text);
        Assert.DoesNotContain("build.runner", text);
        Assert.Contains("runner-down", text);
    }

    [Fact]
    public async Task TLC_counts_the_same_worlds()
    {
        if (!OperatingSystem.IsLinux() || !TlcOwnershipTests.OnPath("docker")) return;
        var output = Directory.CreateTempSubdirectory("statewalk-tlc-records-");
        try
        {
            foreach (var m in new[] { M, Models.Load(Shelf) })
            {
                var right = await TlcRunner.RunAsync(m, Path.Combine(output.FullName, m.Name));
                Assert.True(right.Completed && right.Findings.Count == 0, right.Output);
                Assert.Equal(StateSpace.Explore(m).States.Count, right.DistinctStates);
            }
            var broken = await TlcRunner.RunAsync(ModelLoader.Load(File, "forgets-jobs"), Path.Combine(output.FullName, "broken"));
            Assert.Equal("Inv_a_running_job_has_a_runner_that_is_up", Assert.Single(broken.Findings).Rule);
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }
}
