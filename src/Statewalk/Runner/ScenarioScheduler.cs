using Statewalk.Driver;
using Statewalk.Scenarios;

namespace Statewalk.Runner;

/// <summary>
/// The once-per-run ledger of refusal probes (<c>--refusals</c>): the first runner to claim a world's probe tries it,
/// every other runner of the same run skips it. Safe to share between <c>--jobs</c> workers.
/// </summary>
public sealed class ProbeClaims
{
    private readonly HashSet<string> _claimed = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    public bool TryClaim(string key)
    {
        lock (_lock) return _claimed.Add(key);
    }
}

/// <summary>What a run produced: every scenario's result in scenario order, and the coverage of all of them.</summary>
/// <param name="NotRun">The scenarios after those, which a spent budget kept from starting.</param>
public sealed record ScheduledRun(IReadOnlyList<ScenarioResult> Results, Coverage Coverage, IReadOnlyList<string> NotRun);

/// <summary>
/// Runs scenarios on one or more drivers (<c>run --jobs N</c>), one scenario per driver at a time.
/// <para>
/// Each driver is a worker that takes the next scenario not yet started. Results, each scenario's log lines and the
/// coverage are reported in scenario order, never completion order: a scenario's log is held until every scenario
/// before it has been written. With one driver the log is written as it happens, exactly as a serial run always did.
/// </para>
/// <para>
/// A driver whose process exits stops taking scenarios while another driver is alive; the scenario it was running
/// reports the fault (an error, exit 3), and nothing is retried. The last driver standing keeps taking scenarios even
/// after it exits, so each remaining scenario reports the fault itself, as a serial run does.
/// </para>
/// </summary>
/// <param name="finished">Told how many scenarios are over, after each.</param>
/// <param name="budget">Asked before each scenario; none starts once it is spent.</param>
public sealed class ScenarioScheduler(Model.Model model, RunOptions options, TextWriter log, TextWriter? diagnostics = null, Action<int>? finished = null, RunBudget? budget = null)
{
    /// <summary>The most drivers one run starts (<c>--jobs</c>).</summary>
    public const int MaxJobs = 64;

    public async Task<ScheduledRun> RunAsync(IReadOnlyList<Scenario> scenarios, IReadOnlyList<IDriver> drivers, string? adapter, CancellationToken ct = default)
    {
        if (drivers.Count is < 1 or > MaxJobs) throw new ArgumentOutOfRangeException(nameof(drivers), drivers.Count, $"between 1 and {MaxJobs} drivers");
        var direct = drivers.Count == 1;
        var results = new ScenarioResult?[scenarios.Count];
        var logs = new string?[scenarios.Count];
        var coverages = drivers.Select(_ => new Coverage { Adapter = adapter }).ToArray();
        var probes = new ProbeClaims();
        var next = -1;
        var written = 0;
        var writeLock = new Lock();
        var abandoned = 0;
        var ran = 0;
        var ranLock = new Lock();

        static bool Exited(IDriver d) => d is IDriverLifetime { HasExited: true };

        void WriteInOrder(int index, string text)
        {
            lock (writeLock)
            {
                logs[index] = text;
                while (written < logs.Length && logs[written] is { } ready)
                {
                    log.Write(ready);
                    logs[written] = "";
                    written++;
                }
                log.Flush();
            }
        }

        async Task WorkAsync(int w)
        {
            var driver = drivers[w];
            string? last = null;
            while (true)
            {
                if (!direct && Exited(driver) && drivers.Where((_, k) => k != w).Any(d => !Exited(d)))
                {
                    var code = driver is ProcessDriver { ExitCode: { } c } ? $" with code {c}" : "";
                    diagnostics?.WriteLine($"statewalk: driver {w + 1} exited{code}{(last == null ? "" : $" during scenario '{last}'")}; it takes no more scenarios");
                    return;
                }
                if (Volatile.Read(ref abandoned) != 0 || budget?.Spent() != null) return;
                var i = Interlocked.Increment(ref next);
                if (i >= scenarios.Count) return;
                var s = scenarios[i];
                last = s.Name;
                var o = direct ? log : new StringWriter();
                o.WriteLine($"scenario: {s.Name}");
                var r = await new ScenarioRunner(model, driver, options, coverages[w], o, probes).RunAsync(s, ct);
                results[i] = r;
                // Counted and told in one: two drivers that finish together never tell a count that goes back.
                lock (ranLock) finished?.Invoke(++ran);
                o.WriteLine(Reports.Text(r));
                if (!direct) WriteInOrder(i, o.ToString()!);
            }
        }

        async Task GuardedAsync(int w)
        {
            try
            {
                await WorkAsync(w);
            }
            catch
            {
                // A worker that throws ends the run, as a throw ends a serial run: the others start nothing new.
                Volatile.Write(ref abandoned, 1);
                throw;
            }
        }

        await Task.WhenAll(Enumerable.Range(0, drivers.Count).Select(w => Task.Run(() => GuardedAsync(w), ct)));
        var coverage = new Coverage { Adapter = adapter };
        foreach (var c in coverages) coverage.Add(c);
        // Taken in order, so what a budget left out is the end of the list.
        var started = budget == null ? scenarios.Count : Math.Min(next + 1, scenarios.Count);
        return new ScheduledRun(results.Take(started).Select((r, i) => r ?? throw new InvalidOperationException($"scenario {i} has no result")).ToList(), coverage, [.. scenarios.Skip(started).Select(s => s.Name)]);
    }
}
