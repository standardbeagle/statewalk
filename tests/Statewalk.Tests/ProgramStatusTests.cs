using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Statewalk.Binders;
using Statewalk.Driver;
using Statewalk.Engine;
using Statewalk.Gen;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;
using Statewalk.Terminal;

namespace Statewalk.Tests;

/// <summary>
/// What a long command tells the terminal (OSC 7501), and what it leaves behind when it is stopped. The process tests run the
/// built program: in a terminal of its own (util-linux's <c>script</c>), or stopped by a real SIGTERM.
/// </summary>
public sealed class ProgramStatusTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("statewalk-status-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static List<(string State, int? Progress, string Text)> Reports(string output) =>
        [.. Regex.Matches(output, @"\e\]7501;state=(\w+):app=statewalk(?::progress=(\d+))?:msg=([A-Za-z0-9+/=]*)\e\\").Select(m =>
            (m.Groups[1].Value, m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : (int?)null, Encoding.UTF8.GetString(Convert.FromBase64String(m.Groups[3].Value))))];

    [Fact]
    public void Ticks_write_what_was_told_last_and_only_when_it_changed()
    {
        var terminal = new MemoryStream();
        var status = new ProgramStatus(terminal, "m: starting", timed: false);
        status.Working("m: 1 of 4 scenarios", 25);
        status.Working("m: 2 of 4 scenarios", 50);
        status.Tick();
        status.Tick();
        status.Working("m: 3 of 4 scenarios", 75);
        status.Tick();
        status.Done("m: 1 of 4 scenarios failed");
        status.Failed("too late");
        Assert.Equal([("working", 50, "m: 2 of 4 scenarios"), ("working", 75, "m: 3 of 4 scenarios"), ("done", null, "m: 1 of 4 scenarios failed")],
            Reports(Encoding.ASCII.GetString(terminal.ToArray())));
    }

    /// <summary>A terminal that takes its time with a report.</summary>
    private sealed class Slow : MemoryStream
    {
        public readonly ManualResetEventSlim Writing = new(), GoOn = new();

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Writing.Set();
            GoOn.Wait(TimeSpan.FromSeconds(30));
            base.Write(buffer);
        }
    }

    [Fact]
    public async Task The_end_waits_for_a_report_that_is_being_written()
    {
        var terminal = new Slow();
        var status = new ProgramStatus(terminal, "m: starting", timed: false);
        var tick = Task.Run(status.Tick);
        Assert.True(terminal.Writing.Wait(TimeSpan.FromSeconds(30)));
        var end = Task.Run(() => status.Done("over"));
        await Task.Delay(200);
        Assert.False(end.IsCompleted);
        terminal.GoOn.Set();
        await Task.WhenAll(tick, end);
        Assert.Equal(["working", "done"], Reports(Encoding.ASCII.GetString(terminal.ToArray())).Select(r => r.State));
    }

    [Fact]
    public void A_text_with_control_characters_or_without_end_makes_a_report_the_terminal_takes()
    {
        var report = Assert.Single(Reports(Encoding.ASCII.GetString(ProgramStatus.Render("error", "a\nb\e]c\u009b" + new string('x', 5000), null))));
        Assert.DoesNotContain(report.Text, char.IsControl);
        Assert.StartsWith("a b ]c", report.Text);
        Assert.Equal(200, report.Text.Length);
    }

    [Fact]
    public async Task The_status_behaves_as_its_model_and_each_variant_is_noticed()
    {
        var file = Models.Sample("tests/Statewalk.Tests/models/program-status.kdl");
        var model = ModelLoader.Load(file);
        Assert.Empty(StateSpace.Explore(model).Violations);
        await using var driver = new StatusDriver();
        var scenarios = Generator.Generate(model).SelectMany(g => ScenarioParser.Parse(g.Text, g.FileName).Scenarios).ToList();
        var finished = new List<int>();
        var run = await new ScenarioScheduler(model, new RunOptions(), TextWriter.Null, finished: finished.Add).RunAsync(scenarios, [driver], null);
        Assert.All(run.Results, r => Assert.True(r.Outcome == Outcome.Passed, Runner.Reports.Text(r)));
        Assert.Equal(Enumerable.Range(1, scenarios.Count), finished);

        var variants = new VariantTest(model, null, null, name => ModelLoader.Load(file, name));
        Assert.Equal(2, variants.Cases.Count);
        foreach (var c in variants.Cases)
        {
            var r = await variants.RunAsync(c, driver, new RunOptions());
            Assert.True(r.Outcome == Outcome.Passed, Runner.Reports.Text(r));
        }
    }

    /// <summary>Performs the model on a real <see cref="ProgramStatus"/> and observes what the terminal was sent.</summary>
    private sealed class StatusDriver : IDriver
    {
        /// <summary>Keeps what was written after the class closed it.</summary>
        private sealed class Screen : MemoryStream
        {
            protected override void Dispose(bool disposing) { }
        }

        private Screen _screen = new();
        private ProgramStatus? _status;
        private bool _over;

        public Task<Reply> SendAsync(Request r, CancellationToken ct = default)
        {
            switch (r.Op, r.Action)
            {
                case ("reset", _):
                    (_screen, _over) = (new Screen(), false);
                    _status = new ProgramStatus(_screen, "working", timed: false);
                    break;
                case ("perform", "tick"):
                    _status!.Working($"at {_screen.Length}");
                    _status.Tick();
                    return Task.FromResult(new Reply { Result = "done" });
                case ("perform", "finish"):
                    // The model's one refusal: a command ends once.
                    if (_over) return Task.FromResult(new Reply { Result = "refused", Code = "forbidden", Uncoded = true });
                    _over = true;
                    _status!.Done("result");
                    return Task.FromResult(new Reply { Result = "done" });
                case ("observe", _):
                    var last = Reports(Encoding.ASCII.GetString(_screen.ToArray())).LastOrDefault().State;
                    return Task.FromResult(new Reply { Result = "ok", State = (_over, last) switch { (true, "working") => "BackToWork", (true, null) => "Silent", (true, _) => "Result", (_, null) => "Quiet", _ => "Working" } });
            }
            return Task.FromResult(new Reply { Result = "ok" });
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static string Cli => $"dotnet exec '{typeof(Program).Assembly.Location}'";

    private string Script(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, "#!/bin/sh\n" + text);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    private Process Sh(string command, params (string Name, string Value)[] variables)
    {
        var start = new ProcessStartInfo("/bin/sh", ["-c", command]) { WorkingDirectory = _dir, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["TERM"] = "xterm-256color";
        start.Environment["OSC7577_TOKEN"] = "not-a-real-token-000000";
        foreach (var (name, value) in variables) start.Environment[name] = value;
        return Process.Start(start)!;
    }

    private static async Task<(int Exit, string Out)> EndOf(Process p)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var stderr = p.StandardError.ReadToEndAsync(limit.Token);
        var stdout = await p.StandardOutput.ReadToEndAsync(limit.Token);
        await p.WaitForExitAsync(limit.Token);
        return (p.ExitCode, stdout + await stderr);
    }

    /// <summary>A run of the order sample whose driver takes its time to start, and notes whether it was given the terminal's secret.</summary>
    private string SlowRun()
    {
        var driver = Directory.GetFiles(Models.Sample("samples/order/Order.Driver/bin"), "Order.Driver.dll", SearchOption.AllDirectories).MaxBy(File.GetLastWriteTimeUtc)!;
        var slow = Script("driver.sh", $"printenv OSC7577_TOKEN > '{_dir}/token'\nsleep 2\nexec dotnet exec '{driver}'\n");
        return $"{Cli} run '{Models.Sample("samples/order/order.kdl")}' '{Models.Sample("samples/order/order.feature")}' --driver '{slow}'".Replace("'", "'\\''");
    }

    [Fact]
    public async Task A_long_run_in_a_terminal_reports_working_then_done_and_keeps_the_terminal_s_secret()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var p = Sh($"exec script -qec '{SlowRun()}' /dev/null");
        var (exit, output) = await EndOf(p);
        Assert.True(exit == 0, output);
        var reports = Reports(output);
        Assert.Equal(("working", (int?)null, "order: starting the driver"), reports[0]);
        Assert.All(reports.SkipLast(1), r => Assert.Equal("working", r.State));
        Assert.Equal("done", reports[^1].State);
        Assert.Matches(@"^order: (\d+) of \1 scenarios passed$", reports[^1].Text);
        Assert.Equal("", File.ReadAllText(Path.Combine(_dir, "token")));
    }

    [Fact]
    public async Task Piped_output_gets_no_report_and_neither_does_the_terminal_behind_it()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var p = Sh($"exec script -qec '{SlowRun()} > \"{_dir}/piped\" 2>&1' /dev/null");
        var (exit, output) = await EndOf(p);
        var piped = File.ReadAllText(Path.Combine(_dir, "piped"));
        Assert.True(exit == 0, output + piped);
        Assert.Contains("passed", piped);
        Assert.DoesNotContain("7501", output);
        Assert.DoesNotContain("7501", piped);
    }

    private static async Task<bool> Until(Func<bool> holds)
    {
        var since = Stopwatch.GetTimestamp();
        while (!holds())
        {
            if (Stopwatch.GetElapsedTime(since) > TimeSpan.FromSeconds(30)) return false;
            await Task.Delay(50);
        }
        return true;
    }

    private async Task<(string Sent, int Exit, string Out)> Stopped(string signal, string command, params (string, string)[] variables)
    {
        using var p = Sh("exec " + command, variables);
        try
        {
            var ended = EndOf(p);
            Assert.True(await Until(() => File.Exists(Path.Combine(_dir, "up")) || p.HasExited), "nothing was started");
            Assert.False(p.HasExited, "it ended before it was stopped");
            // A shell starts its background jobs with SIGINT ignored, and that is inherited: a test run started so cannot send one.
            if (signal == "-INT" && Ignores(p.Id, 2)) signal = "-TERM";
            using var kill = Process.Start("kill", [signal, $"{p.Id}"]);
            await kill.WaitForExitAsync();
            var (exit, output) = await ended;
            return (signal, exit, output);
        }
        finally
        {
            if (!p.HasExited) p.Kill(entireProcessTree: true);
        }
    }

    private static bool Ignores(int pid, int signal)
    {
        var mask = File.ReadLines($"/proc/{pid}/status").First(l => l.StartsWith("SigIgn:", StringComparison.Ordinal))["SigIgn:".Length..].Trim();
        return (Convert.ToUInt64(mask, 16) >> (signal - 1) & 1) == 1;
    }

    [Theory]
    // Ends on the end of its input, as a driver built on the kit does, and shuts its product down first.
    [InlineData("cat > /dev/null; sleep 1; echo closed > closed", "closed", "-INT")]
    // Looks at nothing, and would stay behind with what it started.
    [InlineData("sleep 300 & wait", null, "-TERM")]
    // Will not hear of SIGTERM.
    [InlineData("trap '' TERM; sleep 300 & while :; do sleep 1; done", null, "-TERM")]
    // Leaves at once and forgets what it started. Until then it holds its output open (3>&1): a driver that closes it has failed, and the run would end before the signal.
    [InlineData("sleep 300 > /dev/null 2>&1 & exec cat 3>&1 > /dev/null", null, "-TERM")]
    public async Task A_stopped_run_ends_its_driver_and_what_that_started(string driver, string? left, string signal)
    {
        if (!OperatingSystem.IsLinux()) return;
        var script = Script("driver.sh", $"cd '{_dir}'; echo $$ > pid; echo > up\n{driver}\n");
        var (sent, exit, output) = await Stopped(signal, $"{Cli} run --json '{Models.Sample("samples/order/order.kdl")}' '{Models.Sample("samples/order/order.feature")}' --driver '{script}'");
        Assert.True(exit == (sent == "-INT" ? 130 : 143), $"exit {exit}: {output}");
        Assert.DoesNotContain("statewalk.run/1", output);
        Assert.Contains("stopped before it finished", output);
        if (left != null) Assert.True(File.Exists(Path.Combine(_dir, left)), output);
        // Everything the driver started still has the driver's directory as its own.
        Assert.DoesNotContain(Directory.GetDirectories("/proc"), d => int.TryParse(Path.GetFileName(d), out _) && CurrentDirectory(d) == _dir);
    }

    private static string? CurrentDirectory(string process)
    {
        try { return new FileInfo(Path.Combine(process, "cwd")).LinkTarget; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    [Fact]
    public async Task A_stopped_tlc_stops_its_container()
    {
        if (!OperatingSystem.IsLinux()) return;
        // Stands in for docker's client, which passes SIGTERM on to the container.
        Script("docker", $"trap 'echo > \"{_dir}/stopped\"; exit 143' TERM\necho > '{_dir}/up'\nwhile :; do sleep 0.1; done\n");
        Directory.CreateDirectory(Path.Combine(_dir, ".cache/statewalk"));
        File.WriteAllText(Path.Combine(_dir, $".cache/statewalk/tla2tools-{Tlc.TlcRunner.TlaToolsVersion}.jar"), "");
        var (_, exit, output) = await Stopped("-TERM", $"{Cli} tlc '{Models.Sample("samples/order/order.kdl")}' --out '{_dir}/out'",
            ("HOME", _dir), ("PATH", $"{_dir}:{Environment.GetEnvironmentVariable("PATH")}"));
        Assert.True(exit == 143, $"exit {exit}: {output}");
        Assert.True(File.Exists(Path.Combine(_dir, "stopped")), output);
    }
}
