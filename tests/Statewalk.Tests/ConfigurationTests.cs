using System.Text.Json.Nodes;
using Statewalk.Binders;
using Statewalk.Engine;
using Statewalk.Model;
using Statewalk.Tlc;

namespace Statewalk.Tests;

/// <summary>Who acts as something a rule reads, records that models share, binders that hand values on, configurations, casts and rows.</summary>
[Collection("console")]
public class ConfigurationTests
{
    private static readonly string File = Models.Sample("samples/weeks/weeks.kdl");
    private static readonly string Binders = Models.Sample("samples/weeks/binders.kdl");
    private static readonly Model.Model M = ModelLoader.Load(File);

    private static string Problem(Action read) => string.Join("\n", Assert.Throws<ModelException>(read).Problems);

    private static BinderFile Parse(string from, string to) => BinderFile.Parse(System.IO.File.ReadAllText(Binders) is var text && text.Contains(from) ? text.Replace(from, to) : throw new InvalidOperationException(from), Binders, M);

    [Fact]
    public void Who_acts_is_part_of_a_step()
    {
        var space = StateSpace.Explore(M);
        Assert.Empty(space.Violations);
        // Open; submitted by one of three; approved by a lead who is not the one who submitted.
        Assert.Equal(1 + 3 + 4, space.States.Count);
        Assert.Equal("submit on w1 as ann", space.PathTo(space.States.First(w => w[M.IndexOf("w1")] == "Submitted"))[0].ToString().Replace(" with actor=ann", " as ann"));
        Assert.Equal(["nobody-approves-their-own"], StateSpace.Explore(ModelLoader.Load(File, "approves-own")).Violations.Select(v => v.Rule));
        Assert.Equal(["a-notice-while-it-waits"], StateSpace.Explore(ModelLoader.Load(File, "keeps-notice")).Violations.Select(v => v.Rule));
    }

    [Fact]
    public void A_guard_about_who_acts_is_refused_to_that_one_only()
    {
        var space = StateSpace.Explore(M);
        var byBob = space.States.First(w => w[M.IndexOf("w1")] == "Submitted" && w.Facts![M.SlotOf("w1", "submitter")].Equals("bob"));
        var approvals = Refusals.In(M, byBob).Where(p => p.Step.Action.Name == "approve").Select(p => $"{p.Step.Actor} {p.Reason} {p.ExpectedCode()}");
        Assert.Equal(["bob guard own-week", "ann role not-a-lead"], approvals);
        Assert.Null(Refusals.ReasonFor(M, byBob, new Step(M.Action("approve")!, "w1", "cas")));
    }

    [Fact]
    public void A_record_is_shared_and_only_holds_data()
    {
        Assert.Equal("notice", M.Machine("Notice").Instances.Single().Name);
        var dir = Directory.CreateTempSubdirectory("statewalk-include-");
        try
        {
            string Read(string shared, string include = "include \"r.kdl\"")
            {
                System.IO.File.WriteAllText(Path.Combine(dir.FullName, "r.kdl"), shared);
                return Problem(() => ModelLoader.Parse($"model \"m\"\n{include}\nactor \"a\" role=\"r\"", Path.Combine(dir.FullName, "m.kdl")));
            }
            Assert.Contains("r.kdl:1: models share records, so an included file holds only record, not 'actor'", Read("actor \"x\" role=\"r\""));
            Assert.Contains("r.kdl:2: record 'N' only holds data, so it has no state", Read("record \"N\" {\n state \"A\"\n}"));
            Assert.Contains("include: there is no file", Read("", "include \"other.kdl\""));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_step_has_the_surfaces_of_the_part_that_serves_it()
    {
        var model = ModelLoader.Parse("""
            model "doors"
            actor "ann" role="user"
            machine "Door" {
                state "Shut" initial=#true
                state "Wide" terminal=#true
                instance "d1"
                action "open" { roles "user"; move from="Shut" to="Wide" surface="api"; }
            }
            """, "m.kdl");
        IReadOnlyDictionary<string, Edge> Reached(string first) => new BinderSpace(BinderFile.Parse($$"""
            binder "ui" driver="u" adapter="ui" { performs "Door.*"; observes "Door"; }
            binder "api" driver="a" adapter="api" { performs "Door.*"; observes "Door"; }
            configuration "both" { use "{{first}}"; }
            """, "binders.kdl", model).Binders.First(b => b.Name == "both"), model).Transitions;
        Assert.Empty(Reached("ui"));
        Assert.Single(Reached("api"));
    }

    [Fact]
    public void A_flow_that_lacks_something_is_found_before_anything_runs()
    {
        IReadOnlyList<string> Lacks(BinderFile f, string name) => Handed.Lacks(new BinderSpace(f.Binders.First(b => b.Name == name), M));
        Assert.Empty(Lacks(Parse("gives", "gives"), "mixed"));
        var without = Parse("\"Week.store\" ", "");
        Assert.Empty(Lacks(without, "simulated"));
        Assert.Contains(Lacks(without, "mixed"), p => p.StartsWith("binder 'mixed': looking at w1 needs self.store, which nothing gave at the reset"));
        // Given only by the first of two ways to a state: on the other way it is missing.
        var late = Parse("bind \"Week.*\" { needs \"actor.session\"; }", "bind \"Week.submit\" { needs \"actor.session\"; gives \"self.token\"; }\n    bind \"Week.approve\" { needs \"self.token\"; }\n    bind \"Week.reopen\" { needs \"self.tokn\"; }");
        Assert.Contains("Week.reopen", Assert.Single(Lacks(late, "simulated")).Replace("reopen on w1", "Week.reopen"));
    }

    [Theory]
    [InlineData("use \"inbox\"; }\nconfiguration \"mixed\"", "use \"mail\"; }\nconfiguration \"mixed\"", "uses 'mail', which is no binder of this file")]
    [InlineData("use \"page\" \"Week.approve\"", "use \"page\" \"Week.submit\"", "binder 'page' performs no 'Week.submit'")]
    [InlineData("bind \"Notice\" { needs \"self.store\"; }", "bind \"Notice\" { gives \"self.store\"; }", "looking gives nothing")]
    [InlineData("bind \"Week\" { needs \"self.store\"; }", "bind \"Week\" { needs \"actor.store\"; }", "nobody acts when a record is looked at")]
    [InlineData("cast \"bob\"", "cast \"rob\"", "the model has no actor 'rob'")]
    [InlineData("data \"weeks.json\"", "data \"months.json\"", "there is no file")]
    public void What_a_file_says_wrong_is_told(string from, string to, string problem) => Assert.Contains(problem, Problem(() => Parse(from, to)));

    [Fact]
    public void A_row_changes_what_the_model_says_and_only_that()
    {
        Pass Row(string json) => new(new Dictionary<string, string>(), 1, JsonNode.Parse(json)!.AsObject());
        Assert.Equal(8, StateSpace.Explore(Row("""{"w1.hours": 7, "note": "x"}""").Of(M)).States.Count);
        Assert.Single(StateSpace.Explore(Row("""{"w1.hours": 0}""").Of(M)).States);
        Assert.Contains("which the field does not take", Problem(() => Row("""{"w1.hours": 61}""").Of(M)));
        Assert.Contains("the model has no such field or param", Problem(() => Row("""{"w1.hour": 6}""").Of(M)));
    }

    [Fact]
    public void Passes_cover_every_two_values_together()
    {
        var file = Parse("cast \"bob\" \"team-lead\" \"owner\"", "cast \"bob\" \"a\" \"b\" \"c\"\ncast \"cas\" \"d\" \"e\" \"f\"\ncast \"ann\" \"g\" \"h\" \"i\"");
        var (run, left) = Passes.Of(file);
        Assert.InRange(run.Count, 9, 14);
        Assert.Equal(81 - run.Count, left);
        foreach (var (x, y) in new[] { ("bob", "cas"), ("bob", "ann"), ("cas", "ann") })
            Assert.Equal(9, run.Select(p => (p.Cast[x], p.Cast[y])).Distinct().Count());
        foreach (var actor in new[] { "ann", "bob", "cas" }) Assert.Equal(9, run.Select(p => (p.Cast[actor], p.Row)).Distinct().Count());
    }

    [Theory]
    [InlineData("simulated")]
    [InlineData("mixed")]
    public async Task The_sample_runs_in_both_configurations(string configuration)
    {
        if (!OperatingSystem.IsLinux() || !TlcOwnershipTests.OnPath("python3")) return;
        var here = Directory.GetCurrentDirectory();
        var dir = Directory.CreateTempSubdirectory("statewalk-weeks-");
        Directory.SetCurrentDirectory(Models.RepoRoot);
        try
        {
            var coverage = Path.Combine(dir.FullName, "c.json");
            var (exit, text) = await CliTests.Cli("run", File, "--binders", Binders, "--binder", configuration, "--refusals", "--coverage", coverage);
            Assert.True(exit == 0, text);
            Assert.Contains("6 passes over the casts and rows", text);
            Assert.Contains("pass: bob is owner, row 3", text);
            Assert.DoesNotContain("not checked:", text);
            var (placed, report) = await CliTests.Cli("place", File, coverage, "--binders", Binders);
            Assert.True(placed == 0, report);
            // What one configuration showed says nothing about the other.
            Assert.Contains("  " + configuration, report);
            Assert.Matches(@"(?m)^\s+" + (configuration == "mixed" ? "simulated" : "mixed") + @"\s+0/", report);
            var (tested, seen) = await CliTests.Cli("run", File, "--variants", "--binders", Binders, "--binder", configuration);
            Assert.True(tested == 0, seen);
            Assert.Contains("2 rules broken by variants: 2 seen", seen);
        }
        finally
        {
            Directory.SetCurrentDirectory(here);
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task TLC_counts_the_same_worlds()
    {
        if (!OperatingSystem.IsLinux() || !TlcOwnershipTests.OnPath("docker")) return;
        var output = Directory.CreateTempSubdirectory("statewalk-tlc-weeks-");
        try
        {
            var right = await TlcRunner.RunAsync(M, Path.Combine(output.FullName, "right"));
            Assert.True(right.Completed && right.Findings.Count == 0, right.Output);
            Assert.Equal(StateSpace.Explore(M).States.Count, right.DistinctStates);
            var broken = await TlcRunner.RunAsync(ModelLoader.Load(File, "approves-own"), Path.Combine(output.FullName, "broken"));
            Assert.Equal("Inv_nobody_approves_their_own", Assert.Single(broken.Findings).Rule);
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }
}
