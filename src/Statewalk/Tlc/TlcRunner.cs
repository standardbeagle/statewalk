using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Statewalk.Driver;
using Statewalk.Export;

namespace Statewalk.Tlc;

public sealed record TlcTraceState(int Number, string Action, IReadOnlyDictionary<string, string> Values);

/// <param name="Kind"><c>invariant</c>, <c>deadlock</c> or <c>eventually</c>.</param>
public sealed record TlcFinding(string Kind, string Rule, IReadOnlyList<TlcTraceState> Trace)
{
    /// <summary>For an eventually, how the trace goes on for ever: back to the state of that number, or, with 0, nothing happens any more. Null for any other.</summary>
    public int? BackTo { get; init; }
}

public sealed record TlcResult(int ExitCode, bool Completed, long? StatesGenerated, long? DistinctStates, IReadOnlyList<TlcFinding> Findings, string Output)
{
    /// <summary>TLC ended for want of memory: Java's heap was full, or the container was killed at its limit.</summary>
    public bool OutOfMemory => !Completed && (ExitCode == 137 || Regex.IsMatch(Output, "ran out of memory|OutOfMemoryError", RegexOptions.IgnoreCase));

    /// <summary>The rules without a step bound that TLC did not come to a result for, by the module's names.</summary>
    public IReadOnlyList<string> NotJudged { get; init; } = [];
}

/// <summary>
/// Runs TLC on an exported model inside a container (eclipse-temurin plus tla2tools.jar), never on a
/// host Java. The container is removed when TLC ends (<c>--rm</c>) and labelled with the tman run that
/// started it, so a run that dies cannot leave it behind.
/// </summary>
public static class TlcRunner
{
    public const string DefaultImage = "eclipse-temurin:21-jre";
    public const string TlaToolsVersion = "1.8.0";
    public static string TlaToolsUrl => $"https://github.com/tlaplus/tlaplus/releases/download/v{TlaToolsVersion}/tla2tools.jar";

    /// <summary>
    /// What a TLC container may use, in MB: the heap gets half, so Java's own memory beside it has room. Without a limit
    /// Java takes a quarter of the machine, whatever TLC needs. Measured on models of 137,000 and 239,000 states: 324 and
    /// 804 MB with a heap of 512; what TLC cannot keep in memory it writes to its disk.
    /// </summary>
    public const int DefaultMemoryMb = 1024, LeastMemoryMb = 256;

    /// <summary><c>1536m</c> or <c>2g</c> in MB; null when it is neither, or less than <paramref name="least"/>: by default what Java and TLC start with.</summary>
    public static int? MemoryMb(string text, int least = LeastMemoryMb)
    {
        var unit = text.Length > 0 ? char.ToLowerInvariant(text[^1]) : ' ';
        if (unit is not ('m' or 'g') || !int.TryParse(text[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return null;
        var mb = unit == 'g' ? n * 1024L : n;
        return mb >= least && mb <= int.MaxValue ? (int)mb : null;
    }

    public static Task<string> EnsureJarAsync(string? cacheDir = null, TextWriter? log = null, CancellationToken ct = default) =>
        EnsureJarAsync(cacheDir, log, async () =>
        {
            using var http = new HttpClient();
            return await http.GetByteArrayAsync(TlaToolsUrl, ct);
        });

    internal static async Task<string> EnsureJarAsync(string? cacheDir, TextWriter? log, Func<Task<byte[]>> fetch)
    {
        cacheDir ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "statewalk");
        Directory.CreateDirectory(cacheDir);
        var jar = Path.Combine(cacheDir, $"tla2tools-{TlaToolsVersion}.jar");
        if (File.Exists(jar)) return jar;
        log?.WriteLine($"statewalk: fetching {TlaToolsUrl}");
        var bytes = await fetch();
        // Each run writes a file of its own: with a shared one, a run moves away or cuts short what another still writes.
        var tmp = $"{jar}.{Guid.NewGuid():N}.part";
        try
        {
            await File.WriteAllBytesAsync(tmp, bytes);
            // The first one there wins. Its jar may be in use already, so nobody replaces it.
            try { File.Move(tmp, jar, overwrite: false); }
            catch (IOException) when (File.Exists(jar)) { }
        }
        finally
        {
            File.Delete(tmp);
        }
        return jar;
    }

    public static async Task<TlcResult> RunAsync(Model.Model model, string outDir, string image = DefaultImage, TextWriter? log = null, CancellationToken ct = default, int memoryMb = DefaultMemoryMb)
    {
        Directory.CreateDirectory(outDir);
        foreach (var (name, text) in TlaExport.Files(model)) await File.WriteAllTextAsync(Path.Combine(outDir, name), text, ct);
        var jar = await EnsureJarAsync(log: log, ct: ct);
        var module = TlaExport.ModuleName(model);
        Task<TlcResult> Run(string module, string config, string output) => RunAsync(DockerArgs(outDir, jar, image, module, CallerUser(), Environment.GetEnvironmentVariable("TMAN_RUN_ID") ?? "", memoryMb, config), Path.Combine(outDir, output), ct);
        var first = await Run(module, module, "tlc.out");
        var inTheEnd = TlaInTheEnd.ModelOf(model);
        var rules = model.InTheEnd.ToList();
        var together = ReferenceEquals(inTheEnd, model);
        if (rules.Count == 0 || together && first.Findings.Count == 0) return first with { NotJudged = first.Completed ? [] : [.. rules.Select(TlaExport.PropertyName)] };
        if (together && rules is [var only] && first.Findings is [{ Kind: "eventually" } broken]) return first with { Findings = [broken with { Rule = TlaExport.PropertyName(only) }] };
        // TLC stops at the first thing that breaks, and a trace is not always of one named property. Each rule by itself has its own answer.
        var findings = first.Findings.Where(f => f.Kind != "eventually").ToList();
        var notJudged = new List<string>();
        foreach (var rule in rules)
        {
            var name = TlaExport.PropertyName(rule);
            var config = $"{TlaExport.ModuleName(inTheEnd)}-{name}";
            await File.WriteAllTextAsync(Path.Combine(outDir, config + ".cfg"), TlaExport.ConfigOf(rule), ct);
            var own = await Run(TlaExport.ModuleName(inTheEnd), config, $"tlc-{name}.out");
            findings.AddRange(own.Findings.Select(f => f with { Rule = name }));
            if (!own.Completed) notJudged.Add(name);
        }
        return first with { Findings = findings, NotJudged = notJudged };
    }

    private static async Task<TlcResult> RunAsync(List<string> args, string outFile, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("docker")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        ct.ThrowIfCancellationRequested();
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("docker did not start");
        // Read to the end, a stop included: a client that cannot write its output does not end.
        var stdout = p.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = p.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            // The client passes SIGTERM on to the container, which --rm then removes. Without it TLC would run on by itself.
            ProcessTree.Terminate(p);
            try { await p.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(8), CancellationToken.None); }
            catch (TimeoutException) { await ProcessTree.EndAsync(ProcessTree.Of(p), p, TimeSpan.Zero); }
            throw;
        }
        var output = await stdout.WaitAsync(ct) + await stderr.WaitAsync(ct);
        await File.WriteAllTextAsync(outFile, output, ct);
        return Parse(output, p.ExitCode);
    }

    /// <summary>
    /// The container's arguments. It runs as the caller (<paramref name="user"/>, <c>uid:gid</c>), so whatever TLC
    /// writes into the mounted out directory is the caller's to remove; TLC's own state (<c>-metadir</c>) stays on the
    /// container's disk and goes with it, so a run that found a violation leaves no <c>states/</c> behind.
    /// </summary>
    public static List<string> DockerArgs(string outDir, string jar, string image, string module, string? user, string runId, int memoryMb = DefaultMemoryMb, string? config = null)
    {
        var argv = new List<string> { "run", "--rm", "--label", $"tman.run={runId}", "--network", "none", "--memory", $"{memoryMb}m", "--memory-swap", $"{memoryMb}m" };
        if (user is not null) argv.AddRange(["--user", user, "-e", "HOME=/tmp"]);
        argv.AddRange([
            "-v", $"{Path.GetFullPath(outDir)}:/spec", "-v", $"{jar}:/opt/tla2tools.jar:ro", "-w", "/spec",
            image, "java", $"-Xmx{memoryMb / 2}m", "-XX:+UseParallelGC", "-cp", "/opt/tla2tools.jar", "tlc2.TLC",
            "-workers", "1", "-cleanup", "-metadir", "/tmp/tlc", "-config", (config ?? module) + ".cfg", module + ".tla",
        ]);
        return argv;
    }

    /// <summary>The caller as <c>uid:gid</c>, on Linux; null elsewhere (where docker maps the user itself).</summary>
    public static string? CallerUser() => OperatingSystem.IsLinux() ? $"{geteuid()}:{getegid()}" : null;

    [System.Runtime.InteropServices.DllImport("libc")]
    private static extern uint geteuid();

    [System.Runtime.InteropServices.DllImport("libc")]
    private static extern uint getegid();

    private static readonly Regex StatesLine = new(@"(\d[\d,]*) states generated, (\d[\d,]*) distinct states found", RegexOptions.Compiled);
    private static readonly Regex StateHeader = new(@"^State (\d+): (.*)$", RegexOptions.Compiled);
    private static readonly Regex TemporalLine = new(@"^Error: Temporal propert(?:y (\S+) was|ies (?:.+ )?were) violated", RegexOptions.Compiled);
    private static readonly Regex BackLine = new(@"^(?:State \d+: Stuttering|Back to state (\d+))", RegexOptions.Compiled);
    private static readonly Regex Assign = new(@"^(?:/\\ )?(\w+) = (.*)$", RegexOptions.Compiled);

    public static TlcResult Parse(string output, int exitCode)
    {
        var lines = output.Replace("\r", "").Split('\n');
        var findings = new List<TlcFinding>();
        long? generated = null, distinct = null;
        string? kind = null, rule = null;
        int? backTo = null;
        var trace = new List<TlcTraceState>();
        TlcTraceState? current = null;
        Dictionary<string, string>? values = null;

        void Flush()
        {
            if (current != null) trace.Add(current with { Values = values! });
            current = null;
        }

        void Close()
        {
            Flush();
            if (kind != null) findings.Add(new TlcFinding(kind, rule!, trace.ToList()) { BackTo = backTo });
            (kind, backTo) = (null, null);
            trace.Clear();
        }

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            var inv = Regex.Match(line, @"^Error: Invariant (\S+) is violated");
            if (inv.Success)
            {
                Close();
                kind = "invariant";
                rule = inv.Groups[1].Value;
                continue;
            }
            if (line.StartsWith("Error: Deadlock reached", StringComparison.Ordinal))
            {
                Close();
                kind = "deadlock";
                rule = "NoDeadlock";
                continue;
            }
            // One release names the property, or all that break, with one trace for them; another says only that there is one.
            var property = TemporalLine.Match(line);
            if (property.Success)
            {
                Close();
                kind = "eventually";
                rule = property.Groups[1].Success ? property.Groups[1].Value : "";
                continue;
            }
            var sm = StatesLine.Match(line);
            if (sm.Success)
            {
                Close();
                generated = long.Parse(sm.Groups[1].Value.Replace(",", ""));
                distinct = long.Parse(sm.Groups[2].Value.Replace(",", ""));
                continue;
            }
            if (kind == null) continue;
            if (kind == "eventually" && BackLine.Match(line) is { Success: true } back)
            {
                backTo = back.Groups[1].Success ? int.Parse(back.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
                continue;
            }
            var h = StateHeader.Match(line);
            if (h.Success)
            {
                Flush();
                values = new Dictionary<string, string>();
                var action = h.Groups[2].Value;
                var am = Regex.Match(action, @"^<(\w+)");
                current = new TlcTraceState(int.Parse(h.Groups[1].Value), am.Success ? am.Groups[1].Value : action, values);
                continue;
            }
            var a = Assign.Match(line);
            if (a.Success && values != null) values[a.Groups[1].Value] = a.Groups[2].Value.Trim('"');
        }
        Close();
        var completed = output.Contains("Model checking completed", StringComparison.Ordinal) || findings.Count > 0 && generated != null;
        return new TlcResult(exitCode, completed, generated, distinct, findings, output);
    }

    public static string Report(TlcResult r)
    {
        var sb = new StringBuilder();
        sb.AppendLine(r.Findings.Count == 0 && r.Completed
            ? $"TLC: no error found; {r.StatesGenerated} states generated, {r.DistinctStates} distinct."
            : $"TLC: exit {r.ExitCode}; {r.StatesGenerated?.ToString() ?? "?"} states generated, {r.DistinctStates?.ToString() ?? "?"} distinct.");
        foreach (var f in r.Findings)
        {
            sb.AppendLine($"  {f.Kind} {f.Rule}: {(f.BackTo == null ? "shortest trace" : "a way without it")} of {f.Trace.Count} states");
            foreach (var s in f.Trace)
                sb.AppendLine($"    {s.Number}. {s.Action}: {string.Join(", ", s.Values.Select(kv => $"{kv.Key}={kv.Value}"))}");
            if (f.BackTo is { } to) sb.AppendLine(to == 0 ? "    and there nothing happens any more" : $"    and back to {to}, for ever");
        }
        if (r.NotJudged.Count > 0) sb.AppendLine($"  not judged, since TLC did not complete: {string.Join(", ", r.NotJudged)}");
        if (!r.Completed && r.Findings.Count == 0)
        {
            var tail = r.Output.Replace("\r", "").Split('\n').Where(l => l.Length > 0).TakeLast(15);
            sb.AppendLine("  TLC did not complete; its last lines:");
            foreach (var l in tail) sb.AppendLine("    " + l);
            if (r.OutOfMemory) sb.AppendLine("  TLC ran out of memory: give it more with --memory (default " + DefaultMemoryMb + "m)");
        }
        return sb.ToString();
    }
}
