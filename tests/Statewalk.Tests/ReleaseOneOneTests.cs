using System.Text.Json;
using Statewalk.Contract;
using Statewalk.Driver;
using Statewalk.Engine;
using Statewalk.Export;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;

namespace Statewalk.Tests;

/// <summary>1.1: fixtures a build cannot set up, moves with no surface, guards on self, per-move effects and the clock.</summary>
public class ReleaseOneOneTests
{
    private const string Week = """
        model "week"
        fixture "deadline-set"
        actor "olive" role="admin"
        actor "clock" role="time"

        machine "Week" {
            state "Open" initial=#true
            state "Closed"
            instance "wk"

            action "autoLock" environment=#true {
                move from="Open" to="Closed"
                roles "time"
                clock to="deadline"
                effect machine="Entry" from="Running" to="Stopped"
            }
            action "toggle" {
                move from="Open" to="Closed" {
                    effect instance="e1" from="Running" to="Stopped"
                }
                move from="Closed" to="Open"
                roles "admin"
            }
        }

        machine "Entry" {
            state "Running"
            state "Stopped" initial=#true
            state "Gone" terminal=#true
            instance "e1"

            action "resume" {
                move from="Stopped" to="Running"
                move from="Running" to="Running" surface="api"
                roles "admin"
                requires "wk is Open"
            }
            action "stop" {
                move from="Running" to="Stopped"
                move from="Stopped" to="Stopped" surface="api"
                roles "admin"
            }
            action "edit" {
                move from="Stopped" to="Stopped"
                move from="Running" to="Running"
                roles "admin"
                requires "self is Stopped or wk is Open"
            }
            action "purge" {
                move from="Stopped" to="Gone" surface="api"
                roles "admin"
            }
        }
        """;

    private static readonly Model.Model W = Models.Load(Week);

    private static async Task<(ScenarioResult Result, ModelFake Fake, Coverage Coverage)> Run(string text, string? adapter = null, bool clock = false, Action<ModelFake>? setup = null)
    {
        var fake = new ModelFake(W);
        setup?.Invoke(fake);
        var coverage = new Coverage { Adapter = adapter };
        var runner = new ScenarioRunner(W, fake, new RunOptions { Adapter = adapter, Clock = clock }, coverage);
        return (await runner.RunAsync(ScenarioParser.Parse(text, "t.feature").Scenarios.Single()), fake, coverage);
    }

    [Fact]
    public async Task A_fixture_the_build_cannot_set_up_is_not_checked_with_the_reset_named()
    {
        var (r, fake, _) = await Run("Scenario: x\n  Do resume on e1 as olive\n", setup: f => f.ResetUnsupported = true);
        Assert.Equal(Outcome.NotChecked, r.Outcome);
        Assert.Equal("not_checked", r.JsonOutcome);
        Assert.Equal("fixture-unsupported", r.Failure!.Kind);
        Assert.Equal("reset (fixture deadline-set)", r.Failure.AtStep);
        Assert.StartsWith("fixture unsupported: reset (fixture deadline-set): this build has no Invite", r.Failure.Message);
        Assert.DoesNotContain(fake.Requests, q => q.Op == "perform");
    }

    [Fact]
    public async Task A_no_op_move_with_no_surface_on_the_adapter_is_passed_over_and_counts_as_covered()
    {
        var (r, fake, cov) = await Run("""
            Scenario: resume twice
              Do resume on e1 as olive
              Do resume on e1 as olive
              Do stop on e1 as olive
              Do stop on e1 as olive
            """, adapter: "ui");
        Assert.Equal(Outcome.Passed, r.Outcome);
        Assert.Equal(2, fake.Requests.Count(q => q.Op == "perform"));
        Assert.Contains(r.Performed, p => p.Contains("passed over: no surface on adapter 'ui'"));
        var json = cov.ToJson(StateSpace.Explore(W));
        var items = json["items"]!["transitions"]!.AsArray();
        Assert.Equal("no_surface", items.Single(t => (string?)t!["action"] == "resume" && (string?)t["from"] == "Running")!["status"]!.GetValue<string>());
        Assert.Equal("covered", items.Single(t => (string?)t!["action"] == "resume" && (string?)t["from"] == "Stopped")!["status"]!.GetValue<string>());
        // purge has no ui surface either: satisfied without being run
        Assert.Equal("no_surface", items.Single(t => (string?)t!["action"] == "purge")!["status"]!.GetValue<string>());
        Assert.DoesNotContain("purge e1: Stopped -> Gone", json["missingTransitions"]!.AsArray().Select(x => (string?)x));
        Assert.Equal(3, json["transitions"]!["noSurface"]!.GetValue<int>());
    }

    [Fact]
    public async Task On_an_adapter_in_its_surface_the_move_is_sent()
    {
        var (r, fake, cov) = await Run("Scenario: x\n  Do resume on e1 as olive\n  Do resume on e1 as olive\n", adapter: "api");
        Assert.Equal(Outcome.Passed, r.Outcome);
        Assert.Equal(2, fake.Requests.Count(q => q.Op == "perform"));
        Assert.Equal(0, cov.ToJson(StateSpace.Explore(W))["transitions"]!["noSurface"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_move_that_changes_state_with_no_surface_is_not_checked_never_sent()
    {
        var (r, fake, _) = await Run("Scenario: x\n  Do purge on e1 as olive\n", adapter: "ui");
        Assert.Equal(Outcome.NotChecked, r.Outcome);
        Assert.Equal("no-surface", r.Failure!.Kind);
        Assert.Equal(("Entry", "purge", "Stopped"), (r.Failure.Action!.Machine, r.Failure.Action.Action, r.Failure.Action.From));
        Assert.DoesNotContain(fake.Requests, q => q.Op == "perform");
    }

    [Fact]
    public void A_guard_reads_the_acting_instance_as_self()
    {
        var edit = W.Machine("Entry").Actions.First(a => a.Name == "edit");
        var closed = W.Initial.With(W.IndexOf("wk"), "Closed");
        Assert.True(Semantics.Enabled(W, closed, edit, "e1"));
        Assert.False(Semantics.Enabled(W, closed.With(W.IndexOf("e1"), "Running"), edit, "e1"));
        Assert.Equal("guard", Refusals.ReasonFor(W, closed.With(W.IndexOf("e1"), "Running"), new Step(edit, "e1", "olive")));
        Assert.Contains("st_e1 = \"Stopped\"", TlaExport.Module(W));
    }

    [Fact]
    public void A_move_s_effects_apply_only_when_that_move_is_taken()
    {
        var toggle = W.Machine("Week").Actions.First(a => a.Name == "toggle");
        var running = W.Initial.With(W.IndexOf("e1"), "Running");
        Assert.Equal("Stopped", Semantics.Apply(W, running, toggle, "wk")![W.IndexOf("e1")]);
        var closedRunning = running.With(W.IndexOf("wk"), "Closed");
        Assert.Equal("Running", Semantics.Apply(W, closedRunning, toggle, "wk")![W.IndexOf("e1")]);
        var tla = TlaExport.Module(W);
        Assert.Contains("st_wk = \"Open\" /\\ st_e1 = \"Running\" -> \"Stopped\"", tla);
        var contract = ContractView.Text(W);
        Assert.Contains("effect on Open -> Closed: e1 Running -> Stopped", contract);
        Assert.Contains("surface of Running -> Running: api only", contract);
        Assert.Contains("clock: advance to deadline", contract);
    }

    [Fact]
    public void The_loader_checks_effects_clocks_and_self_guards()
    {
        var e = Assert.Throws<ModelException>(() => Models.Load("""
            model "x"
            actor "a" role="r"
            machine "M" {
                state "U" unborn=#true
                state "A" initial=#true
                instance "m1"
                instance "m2" initial="U"
                action "tick" {
                    move from="A" to="A" {
                        effect instance="nobody" from="A" to="A"
                    }
                    roles "r"
                    clock by="P1D"
                }
                action "make" creates=#true {
                    move from="U" to="A"
                    roles "r"
                    requires "self is U"
                }
            }
            """));
        var text = string.Join("\n", e.Problems);
        Assert.Contains("unknown instance 'nobody'", text);
        Assert.Contains("must be environment=#true", text);
        Assert.Contains("a creating action's instance does not exist yet", text);
    }

    [Fact]
    public async Task Time_passing_is_sent_as_advance_to_a_driver_with_a_clock()
    {
        var (r, fake, _) = await Run("Scenario: lock\n  Do resume on e1 as olive\n  Do autoLock on wk as clock\n  Expect e1 is Stopped\n", clock: true);
        Assert.Equal(Outcome.Passed, r.Outcome);
        var advance = Assert.Single(fake.Requests, q => q.Op == "advance");
        Assert.Equal(("autoLock", "deadline", null), (advance.Action, advance.ClockTo, advance.ClockBy));
    }

    [Fact]
    public async Task Without_a_clock_time_passing_is_not_checked_and_not_sent()
    {
        var (r, fake, cov) = await Run("Scenario: lock\n  Do autoLock on wk as clock\n");
        Assert.Equal(Outcome.NotChecked, r.Outcome);
        Assert.Equal("unsupported", r.Failure!.Kind);
        Assert.Equal("autoLock", r.Failure.Action!.Action);
        Assert.DoesNotContain(fake.Requests, q => q.Op is "advance" or "perform");
        Assert.Contains("Week.autoLock@Open", cov.UnsupportedSteps);
    }

    [Fact]
    public async Task The_driver_host_answers_advance_unsupported_by_default()
    {
        var output = new StringWriter();
        await DriverHost.RunAsync(new NoClock(), new StringReader("""{"id":1,"op":"advance","clockBy":"P7D"}""" + "\n"), output);
        var reply = JsonSerializer.Deserialize<Reply>(output.ToString().Trim(), Protocol.Json)!;
        Assert.Equal("unsupported", reply.Result);
    }

    private sealed class NoClock : IDriverHandler
    {
        public Reply Hello(Request request) => new() { Result = "ok" };
        public Task<Reply> ResetAsync(Request request, CancellationToken ct) => Task.FromResult(DriverHost.Ok());
        public Task<Reply> PerformAsync(Request request, CancellationToken ct) => Task.FromResult(DriverHost.Done());
        public Task<Reply> ObserveAsync(Request request, CancellationToken ct) => Task.FromResult(DriverHost.Ok("S"));
        public Task ShutdownAsync() => Task.CompletedTask;
    }
}
