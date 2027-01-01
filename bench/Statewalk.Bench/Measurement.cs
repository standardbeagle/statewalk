using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Statewalk.Bench;

/// <summary>
/// Times statewalk and the bare program for the same work in turns, so that whatever else the machine does falls on both, and
/// prints the shortest time of each and their ratio. The shortest is the run that was disturbed least.
/// </summary>
internal sealed class Measurement
{
    private readonly int _runs, _large;
    private int _dirs;
    private readonly string? _only;
    private readonly string _root, _work, _tool;
    private readonly string _self = Path.ChangeExtension(typeof(Measurement).Assembly.Location, OperatingSystem.IsWindows() ? ".exe" : null);

    public Measurement(string[] args)
    {
        string? Of(string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();
        _runs = int.Parse(Of("--runs") ?? "5", CultureInfo.InvariantCulture);
        _large = int.Parse(Of("--large") ?? "8", CultureInfo.InvariantCulture);
        _only = Of("--only");
        for (_root = AppContext.BaseDirectory; !File.Exists(Path.Combine(_root, "Statewalk.slnx"));) _root = Path.GetDirectoryName(_root) ?? throw new InvalidOperationException("run it from a checkout");
        _work = Directory.CreateTempSubdirectory("statewalk-bench-").FullName;
        _tool = Of("--tool") ?? Published();
    }

    /// <summary>The tool as a user gets it: a build is not what is installed.</summary>
    private string Published()
    {
        var to = Path.Combine(_work, "tool");
        var (code, said) = Start("dotnet", ["publish", Path.Combine(_root, "src", "Statewalk"), "-c", "Release", "--use-current-runtime", "--no-self-contained", "-o", to, "-v", "q"]);
        return code == 0 ? Path.Combine(to, OperatingSystem.IsWindows() ? "Statewalk.exe" : "Statewalk") : throw new InvalidOperationException(said);
    }

    public int Run()
    {
        try
        {
            Console.WriteLine($"{Environment.MachineName}, {Environment.ProcessorCount} cores, .NET {Environment.Version}, {_runs} runs each, the shortest in ms");
            Console.WriteLine($"{"",-46}{"achieved",10}{"limit",10}{"ratio",8}");
            if (_only is null or "check") Check();
            if (_only is null or "gen") Gen();
            if (_only is null or "run") RunAll();
            if (_only is null or "batch") Batch();
            return 0;
        }
        finally
        {
            Directory.Delete(_work, true);
        }
    }

    private IEnumerable<string> Samples() => Directory.GetFiles(Path.Combine(_root, "samples"), "*.kdl", SearchOption.AllDirectories)
        // Not what models include, nor binders, nor the two that have more states than a search ends with.
        // On amounts.kdl check ends at its memory bound (docs/cli.md, "Memory of a search").
        .Where(f => File.ReadLines(f).Any(l => l.StartsWith("model ", StringComparison.Ordinal)))
        .Where(f => Path.GetRelativePath(_root, f).Replace('\\', '/') is not ("samples/spaces/amounts.kdl" or "samples/spaces/orders.kdl")).Order(StringComparer.Ordinal);

    private void Check()
    {
        foreach (var model in Samples())
        {
            var (files, copy) = (Dir(), Dir());
            Row($"check {Path.GetFileName(model)}", _tool, ["check", model, "--out", files], ["bare-start", model, files, copy]);
        }
        foreach (var n in new[] { 6, _large })
        {
            var said = Row($"check grid of {Math.Pow(4, n):0} states", _tool, ["check", Grid(n), "--out", Dir()], ["bare-check", $"{n}"]);
            foreach (var line in said.Bare.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                if (!said.Tool.Contains(line)) throw new InvalidOperationException($"the bare program found something else: {line}\n{said.Tool}");
        }
    }

    private void Gen()
    {
        foreach (var model in Samples())
        {
            var (files, copy) = (Dir(), Dir());
            Row($"gen {Path.GetFileName(model)}", _tool, ["gen", model, "--out", files], ["bare-start", model, files, copy]);
        }
        foreach (var n in new[] { 6, _large })
        {
            var (files, bare) = (Dir(), Dir());
            Row($"gen grid of {Math.Pow(4, n):0} states", _tool, ["gen", Grid(n), "--out", files], ["bare-gen", $"{n}", Path.GetFileName(Grid(n)), bare]);
            foreach (var f in Directory.GetFiles(files))
                if (!File.ReadAllBytes(f).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(bare, Path.GetFileName(f))))) throw new InvalidOperationException($"the bare program wrote another {Path.GetFileName(f)}");
        }
    }

    private void RunAll()
    {
        foreach (var (n, us) in new[] { (5, 0), (3, 1000) })
        foreach (var all in new[] { false, true })
        {
            var model = Grid(n);
            var scenarios = Dir();
            Start(_tool, ["gen", model, "--out", scenarios]);
            string[] driver = ["driver", .. all ? new[] { "--observe-all" } : [], "--wait-us", $"{us}"];
            string[] Of(string[] more) => ["run", model, scenarios, "--refusals", "--driver", string.Join(' ', driver.Concat(more).Prepend(_self))];
            var sent = Path.Combine(_work, "sent.jsonl");
            var (code, said) = Start(_tool, Of(["--record", sent]));
            if (code != 0) throw new InvalidOperationException(said);
            Row($"run {File.ReadLines(sent).Count()} requests{(us > 0 ? $" of {us / 1000} ms" : "")}{(all ? ", observe-all" : "")}", _tool, Of([]), ["bare-run", sent, _self, .. driver]);
        }
    }

    /// <summary>The same small checks by one `statewalk batch`, which gets each when it has answered the one before, and by a process each. Its limit is one check by itself.</summary>
    private void Batch()
    {
        const int Checks = 20;
        string[][] checks = [.. Enumerable.Range(0, Checks).Select(_ => (string[])["check", Path.Combine(_root, "samples", "timer", "timer.kdl"), "--json", "--out", Dir()])];
        var (apart, together, one) = (double.MaxValue, double.MaxValue, double.MaxValue);
        for (var i = 0; i < _runs; i++)
        {
            one = Math.Min(one, Time(_tool, checks[0]).Ms);
            apart = Math.Min(apart, checks.Sum(c => Time(_tool, c).Ms));
            together = Math.Min(together, InOneProcess(checks));
        }
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{Checks} checks of timer.kdl, one after another: {apart:0} ms in {Checks} processes, {together:0} ms in one; one check by itself {one:0} ms"));
    }

    private double InOneProcess(string[][] commands)
    {
        var since = Stopwatch.GetTimestamp();
        using var p = Process.Start(new ProcessStartInfo(_tool, ["batch"]) { RedirectStandardInput = true, RedirectStandardOutput = true })!;
        foreach (var command in commands)
        {
            p.StandardInput.WriteLine(JsonSerializer.Serialize(new { args = command }));
            p.StandardInput.Flush();
            var answer = p.StandardOutput.ReadLine() ?? throw new InvalidOperationException("batch ended without an answer");
            if (!answer.Contains("\"exitCode\":0,")) throw new InvalidOperationException(answer);
        }
        p.StandardInput.Close();
        p.WaitForExit();
        return Stopwatch.GetElapsedTime(since).TotalMilliseconds;
    }

    private string Grid(int n)
    {
        var path = Path.Combine(_work, $"grid{n}.kdl");
        if (!File.Exists(path)) File.WriteAllText(path, Bench.Grid.Model(n));
        return path;
    }

    private string Dir() => Directory.CreateDirectory(Path.Combine(_work, $"d{_dirs++}")).FullName;

    private (string Tool, string Bare) Row(string what, string tool, string[] args, string[] bare)
    {
        var (achieved, limit, said, bareSaid) = (double.MaxValue, double.MaxValue, "", "");
        for (var i = 0; i < _runs; i++)
        {
            (var took, said) = Time(tool, args);
            achieved = Math.Min(achieved, took);
            (took, bareSaid) = Time(_self, bare);
            limit = Math.Min(limit, took);
        }
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{what,-46}{achieved,10:0}{limit,10:0}{limit / achieved,8:0%}"));
        return (said, bareSaid);
    }

    private static (double Ms, string Said) Time(string program, string[] args)
    {
        var since = Stopwatch.GetTimestamp();
        var (code, said) = Start(program, args);
        var took = Stopwatch.GetElapsedTime(since).TotalMilliseconds;
        return code == 0 ? (took, said) : throw new InvalidOperationException($"{program} {string.Join(' ', args)}: exit {code}\n{said}");
    }

    private static (int Code, string Said) Start(string program, string[] args)
    {
        using var p = Process.Start(new ProcessStartInfo(program, args) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var errors = p.StandardError.ReadToEndAsync();
        var said = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, said + errors.GetAwaiter().GetResult());
    }
}
