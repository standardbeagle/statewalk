using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Statewalk.Driver;
using Statewalk.Engine;
using Statewalk.Gen;
using Statewalk.Runner;
using Statewalk.Scenarios;

namespace Statewalk.Tests;

/// <summary>
/// <c>run --jobs N</c>: scenarios on N drivers, reported in scenario order whatever order they finish in; a failure or
/// a driver crash in one worker reported for its own scenario; one driver exactly as a serial run.
/// </summary>
public class JobsTests
{
    private static readonly Model.Model M = Models.Load(Models.Invitation);

    private const string Four = """
        Scenario: first
          Do accept on link1 as olive
          Expect owner is Active
        Scenario: second
          Do expire on link1 as clock
        Scenario: third
          Do accept on link1 as bob
          Expect refused
        Scenario: fourth
          Do reissue on link2 as ops
        """;

    private static List<Scenario> Parse(string text) => ScenarioParser.Parse(text, "jobs.feature").Scenarios.ToList();

    private static async Task<(ScheduledRun Run, string Log, string Diagnostics)> Schedule(IReadOnlyList<Scenario> scenarios, IReadOnlyList<IDriver> drivers, bool refusals = false)
    {
        var log = new StringWriter();
        var diagnostics = new StringWriter();
        var run = await new ScenarioScheduler(M, new RunOptions { Refusals = refusals }, log, diagnostics).RunAsync(scenarios, drivers, null);
        return (run, log.ToString(), diagnostics.ToString());
    }

    /// <summary>The scenario names in the order the log opens them.</summary>
    private static List<string> Opened(string log) =>
        log.Split('\n').Where(l => l.StartsWith("scenario: ", StringComparison.Ordinal)).Select(l => l["scenario: ".Length..].TrimEnd('\r')).ToList();

    /// <summary>The log without durations, which are the one thing two equal runs may not share.</summary>
    private static string Timeless(string log) => Regex.Replace(log, @"\d+\.\d s\)", "#.# s)");

    [Fact]
    public async Task Results_and_log_come_in_scenario_order_when_scenarios_finish_out_of_order()
    {
        var scenarios = Parse(Four);
        // Each driver takes one scenario before either runs (the fast one waits for the slow one to be sent its first
        // reset). The slow one then holds that reset until the fast one starts its third scenario, so the slow one's
        // scenario (the first or the second: they race for the first) finishes after a later one.
        var released = new TaskCompletionSource();
        var slow = new Gated(new ModelFake(M), released.Task);
        var fast = new Counting(new ModelFake(M), slow.Entered, resets => { if (resets == 3) released.TrySetResult(); });
        var (run, log, _) = await Schedule(scenarios, [slow, fast]);

        Assert.Equal(["first", "second", "third", "fourth"], run.Results.Select(r => r.Name));
        Assert.All(run.Results, r => Assert.Equal(Outcome.Passed, r.Outcome));
        Assert.Equal(["first", "second", "third", "fourth"], Opened(log));
        Assert.Equal(3, fast.Resets);
        Assert.True(slow.HeldFirst, "the slow driver never held a scenario back, so nothing finished out of order");
        // Each scenario's lines stay together: its result line comes before the next scenario opens.
        var lines = log.ReplaceLineEndings("\n").Split('\n');
        for (var i = 0; i < scenarios.Count; i++)
        {
            var open = Array.IndexOf(lines, $"scenario: {scenarios[i].Name}");
            var result = Array.FindIndex(lines, open, l => l.StartsWith("PASSED  " + scenarios[i].Name, StringComparison.Ordinal));
            Assert.True(result > open);
            if (i + 1 < scenarios.Count) Assert.True(result < Array.IndexOf(lines, $"scenario: {scenarios[i + 1].Name}"));
        }
    }

    [Fact]
    public async Task A_failing_scenario_in_one_worker_is_reported_for_that_scenario_alone()
    {
        var scenarios = Parse(Four);
        // The product drops reissue's effect: the fourth scenario fails, on whichever driver runs it.
        var drivers = Enumerable.Range(0, 3).Select(_ => { var f = new ModelFake(M); f.DropEffects.Add("reissue"); return (IDriver)f; }).ToList();
        var (run, log, _) = await Schedule(scenarios, drivers);

        Assert.Equal([Outcome.Passed, Outcome.Passed, Outcome.Passed, Outcome.Failed], run.Results.Select(r => r.Outcome));
        Assert.Equal("state-mismatch", run.Results[3].Failure!.Kind);
        Assert.Equal(["first", "second", "third", "fourth"], Opened(log));
        Assert.Contains("FAILED  fourth", log);
    }

    [Fact]
    public async Task A_driver_crash_in_one_worker_is_an_error_for_its_scenario_and_the_others_run_on()
    {
        var scenarios = Parse(Four);
        // Both drivers die on expire, like a product process that crashes on it; only one of them is sent it.
        var a = new Crashing(new ModelFake(M), "expire");
        var b = new Crashing(new ModelFake(M), "expire");
        var (run, log, diagnostics) = await Schedule(scenarios, [a, b]);

        Assert.Equal(["first", "second", "third", "fourth"], run.Results.Select(r => r.Name));
        var second = run.Results[1];
        Assert.Equal(Outcome.Error, second.Outcome);
        Assert.Equal("driver-fault", second.Failure!.Kind);
        Assert.Contains("exited with code 137", second.Failure.Message);
        Assert.All(run.Results.Where(r => r.Name != "second"), r => Assert.Equal(Outcome.Passed, r.Outcome));
        var crashed = a.Crashed ? a : b;
        Assert.False((a.Crashed ? b : a).Crashed);
        Assert.Equal(0, crashed.SentAfterCrash);
        Assert.Matches(@"driver [12] exited during scenario 'second'; it takes no more scenarios", diagnostics);
        Assert.Equal(["first", "second", "third", "fourth"], Opened(log));
    }

    [Fact]
    public async Task When_every_driver_has_crashed_each_remaining_scenario_reports_the_fault_as_a_serial_run_does()
    {
        var scenarios = Parse(Four);
        var serial = await Schedule(scenarios, [new Crashing(new ModelFake(M), "expire")]);
        // Each of these dies at its second scenario at the latest, so both die whatever each is handed.
        var parallel = await Schedule(scenarios, [new Crashing(new ModelFake(M), "expire", afterResets: 1), new Crashing(new ModelFake(M), "expire", afterResets: 1)]);

        // Serial: once the driver is gone, every later scenario is an error naming the exit; nothing is skipped.
        Assert.Equal([Outcome.Passed, Outcome.Error, Outcome.Error, Outcome.Error], serial.Run.Results.Select(r => r.Outcome));
        Assert.All(serial.Run.Results.Skip(1), r => Assert.Contains("exited with code 137", r.Failure!.Message));
        // Parallel: both drivers die, yet every scenario has a result, in order, and none is a silent pass.
        Assert.Equal(["first", "second", "third", "fourth"], parallel.Run.Results.Select(r => r.Name));
        Assert.Equal(Outcome.Error, parallel.Run.Results[1].Outcome);
        Assert.Contains(parallel.Run.Results, r => r.Outcome == Outcome.Error && r.Name != "second");
    }

    [Fact]
    public async Task One_driver_is_exactly_the_serial_run_and_more_drivers_reach_the_same_results()
    {
        var scenarios = Generator.Generate(M).Where(g => g.FileName == "transitions.feature" || g.FileName == "pairs.feature")
            .SelectMany(g => ScenarioParser.Parse(g.Text, g.FileName).Scenarios).ToList();
        Assert.True(scenarios.Count >= 4);

        // The serial loop as `run` wrote it before --jobs: one runner, one coverage, the log as it happens.
        var serialLog = new StringWriter();
        var serialCoverage = new Coverage();
        var serialResults = new List<ScenarioResult>();
        var options = new RunOptions { Refusals = true };
        var runner = new ScenarioRunner(M, new ModelFake(M), options, serialCoverage, serialLog);
        foreach (var s in scenarios)
        {
            serialLog.WriteLine($"scenario: {s.Name}");
            var r = await runner.RunAsync(s);
            serialResults.Add(r);
            serialLog.WriteLine(Reports.Text(r));
        }
        var space = StateSpace.Explore(M);

        var one = await Schedule(scenarios, [new ModelFake(M)], refusals: true);
        Assert.Equal(Timeless(serialLog.ToString()), Timeless(one.Log));
        Assert.Equal(serialCoverage.Json(space), one.Run.Coverage.Json(space));
        Assert.Equal(serialResults.Select(r => (r.Name, r.Outcome)), one.Run.Results.Select(r => (r.Name, r.Outcome)));

        var four = await Schedule(scenarios, Enumerable.Range(0, 4).Select(_ => (IDriver)new ModelFake(M)).ToList(), refusals: true);
        Assert.Equal(serialResults.Select(r => (r.Name, r.Outcome)), four.Run.Results.Select(r => (r.Name, r.Outcome)));
        Assert.Equal(scenarios.Select(s => s.Name), Opened(four.Log));
        // Refusal probes are claimed once per run across workers, so coverage is the serial run's.
        Assert.Equal(serialCoverage.Json(space), four.Run.Coverage.Json(space));
    }

    /// <summary>Many actions, each with a parameter its guard reads: what a run first asks of them is worked out by whichever worker comes first.</summary>
    private static Model.Model Fresh() => Models.Load($$"""
        model "box"
        actor "ann" role="user"
        machine "Box" {
            state "Open" initial=#true
            state "Closed" terminal=#true
            instance "box"
            field "left" type="int" min=0 max=8 initial=5
            action "close" {
                move from="Open" to="Closed"
                roles "user"
            }
        {{string.Concat(Enumerable.Range(1, 30).Select(n => $$"""
            action "take{{n}}" {
                param "size" type="int" min=1 max=8 default=1
                move from="Open" to="Open"
                roles "user"
                requires "size <= left"
            }

        """))}}
        }
        """);

    [Fact]
    public async Task Many_drivers_on_a_model_nothing_has_asked_yet_make_the_probes_of_one()
    {
        const int workers = 8;
        var scenarios = Parse(string.Join("\n", Enumerable.Range(0, workers).Select(i => $"Scenario: s{i}\n  Do close on box as ann")));
        async Task<(List<string> Sent, List<string> Refusals)> Run(int jobs)
        {
            // Read anew each time, so that no earlier run has filled what it keeps.
            var model = Fresh();
            var sent = new ConcurrentQueue<string>();
            var together = new Together(jobs);
            var drivers = Enumerable.Range(0, jobs).Select(_ => (IDriver)new Recording(new ModelFake(model), together, sent)).ToList();
            var run = await new ScenarioScheduler(model, new RunOptions { Refusals = true }, new StringWriter()).RunAsync(scenarios, drivers, null);
            Assert.All(run.Results, r => Assert.Equal(Outcome.Passed, r.Outcome));
            return ([.. sent.Order(StringComparer.Ordinal)], [.. run.Coverage.Refusals.Order(StringComparer.Ordinal)]);
        }

        var one = await Run(1);
        // Every size over 5 of every action, tried once in the run, beside each scenario's own step.
        Assert.Equal(30 * 3, one.Sent.Count(s => s.StartsWith("take", StringComparison.Ordinal) && Regex.IsMatch(s, "size=(6|7|8)$")));
        for (var round = 0; round < 40; round++)
        {
            var many = await Run(workers);
            Assert.Equal(one.Sent, many.Sent);
            Assert.Equal(one.Refusals, many.Refusals);
        }
    }

    [Fact]
    public async Task Whoever_asks_first_everybody_gets_the_same_bindings()
    {
        // Refusals tells the first attempt from the others by identity, so equal lists are not enough.
        for (var round = 0; round < 20; round++)
        {
            var model = Fresh();
            var takes = model.Actions.Where(a => a.Name != "close").ToList();
            using var start = new Barrier(8);
            var seen = await Task.WhenAll(Enumerable.Range(0, start.ParticipantCount).Select(_ => Task.Factory.StartNew(() =>
            {
                start.SignalAndWait();
                return takes.Select(model.Bindings).ToList();
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)));
            for (var a = 0; a < takes.Count; a++) Assert.All(seen, s => Assert.Same(seen[0][a], s[a]));
        }
    }

    /// <summary>Completes once so many have come to it.</summary>
    private sealed class Together(int count)
    {
        private readonly TaskCompletionSource _all = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _waiting = count;

        public Task Arrive()
        {
            if (Interlocked.Decrement(ref _waiting) == 0) _all.TrySetResult();
            return _all.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
    }

    /// <summary>Holds its first observe, which the first probes follow, until every driver has one, and notes each action it is sent.</summary>
    private sealed class Recording(IDriver inner, Together together, ConcurrentQueue<string> sent) : IDriver
    {
        private bool _arrived;

        public async Task<Reply> SendAsync(Request request, CancellationToken ct = default)
        {
            if (request.Op == "observe" && !_arrived)
            {
                _arrived = true;
                await together.Arrive();
            }
            if (request.Action != null) sent.Enqueue($"{request.Action} {string.Join(" ", (request.Args ?? []).Select(a => $"{a.Key}={a.Value}"))}");
            return await inner.SendAsync(request, ct);
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    /// <summary>Holds the first reset until <c>release</c> completes.</summary>
    private sealed class Gated(IDriver inner, Task release) : IDriver
    {
        private int _resets;
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool HeldFirst { get; private set; }
        public Task Entered => _entered.Task;

        public async Task<Reply> SendAsync(Request request, CancellationToken ct = default)
        {
            if (request.Op == "reset" && Interlocked.Increment(ref _resets) == 1)
            {
                _entered.TrySetResult();
                await release.WaitAsync(TimeSpan.FromSeconds(30), ct);
                HeldFirst = true;
            }
            return await inner.SendAsync(request, ct);
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    /// <summary>Holds its first reset until <c>first</c> completes, and calls back with the number of resets it has been sent.</summary>
    private sealed class Counting(IDriver inner, Task first, Action<int> onReset) : IDriver
    {
        private int _resets;
        public int Resets => _resets;

        public async Task<Reply> SendAsync(Request request, CancellationToken ct = default)
        {
            if (request.Op == "reset")
            {
                var n = Interlocked.Increment(ref _resets);
                if (n == 1) await first.WaitAsync(TimeSpan.FromSeconds(30), ct);
                onReset(n);
            }
            return await inner.SendAsync(request, ct);
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    /// <summary>A driver process that dies when sent <c>action</c> (or at a reset past <c>afterResets</c>): that and every later request is a fault.</summary>
    private sealed class Crashing(IDriver inner, string action, int afterResets = int.MaxValue) : IDriver, IDriverLifetime
    {
        private int _resets;
        public bool Crashed { get; private set; }
        public int SentAfterCrash { get; private set; }
        public bool HasExited => Crashed;

        public Task<Reply> SendAsync(Request request, CancellationToken ct = default)
        {
            if (Crashed)
            {
                SentAfterCrash++;
                return Task.FromResult(Reply.Fault("the driver exited with code 137"));
            }
            if (request.Op == "reset" && ++_resets > afterResets || request.Op == "perform" && request.Action == action)
            {
                Crashed = true;
                return Task.FromResult(Reply.Fault("the driver exited with code 137"));
            }
            return inner.SendAsync(request, ct);
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
