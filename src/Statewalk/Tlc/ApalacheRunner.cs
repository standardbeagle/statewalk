using System.Diagnostics;
using System.Text.Json.Nodes;
using Statewalk.Driver;
using Statewalk.Export;

namespace Statewalk.Tlc;

/// <summary>A step from a state in which every rule holds to one in which some rule does not. The state it starts from need not be reachable.</summary>
/// <param name="AtStart">The rules do not even hold where the model starts; there is no step then.</param>
public sealed record NotInductive(bool AtStart, IReadOnlyDictionary<string, string> Before, IReadOnlyDictionary<string, string> After);

/// <param name="Proved">Both parts went through: the rules hold at the start, and every step keeps them.</param>
/// <param name="Against">Why not, when the checker found a step; null when it could not finish, which <paramref name="Fault"/> says.</param>
public sealed record ProofResult(bool Proved, NotInductive? Against, string? Fault, string Output);

/// <summary>
/// Proves a model's rules by induction with Apalache in a container, as <see cref="TlcRunner"/> runs TLC: removed at its end, labelled with
/// the run's id, without network, as the caller. The image starts as root and makes a user of its own, so its script is passed by.
/// </summary>
public static class ApalacheRunner
{
    public const string DefaultImage = "ghcr.io/apalache-mc/apalache:v0.63.0";

    private const int MemoryMb = 2048, Counterexample = 12;

    public static async Task<ProofResult> RunAsync(Model.Model model, string outDir, string image = DefaultImage, CancellationToken ct = default)
    {
        Directory.CreateDirectory(outDir);
        var module = TlaExport.ModuleName(model);
        await File.WriteAllTextAsync(Path.Combine(outDir, module + ".tla"), TlaCases.Module(model, proof: true), ct);
        // The two parts know nothing of each other.
        using var other = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var start = CheckAsync(outDir, image, module, "start", "Init", 0, other.Token);
        var step = CheckAsync(outDir, image, module, "step", "Inductive", 1, other.Token);
        try
        {
            await Task.WhenAll(start, step);
        }
        catch
        {
            // One could not start or was stopped: the other is ended before this returns.
            await other.CancelAsync();
            await Task.WhenAll(start, step).ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            throw;
        }
        var (atStart, onStep) = (await start, await step);
        var fault = atStart.Fault ?? onStep.Fault;
        return new ProofResult(fault == null && atStart.Against == null && onStep.Against == null, atStart.Against ?? onStep.Against, fault, outDir);
    }

    private static async Task<(NotInductive? Against, string? Fault)> CheckAsync(string outDir, string image, string module, string part, string init, int length, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in DockerArgs(outDir, image, module, part, init, length, TlcRunner.CallerUser(), Environment.GetEnvironmentVariable("TMAN_RUN_ID") ?? "")) psi.ArgumentList.Add(a);
        ct.ThrowIfCancellationRequested();
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("docker did not start");
        var stdout = p.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = p.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            // The client passes SIGTERM on to the container, which --rm then removes.
            ProcessTree.Terminate(p);
            try { await p.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(8), CancellationToken.None); }
            catch (TimeoutException) { await ProcessTree.EndAsync(ProcessTree.Of(p), p, TimeSpan.Zero); }
            throw;
        }
        var output = await stdout + await stderr;
        await File.WriteAllTextAsync(Path.Combine(outDir, part + ".out"), output, ct);
        // Written anew whenever there is a counterexample, and read only then: one of an earlier run is never taken for this one's.
        var trace = Path.Combine(outDir, part, "violation1.itf.json");
        return Read(p.ExitCode, output, p.ExitCode == Counterexample && File.Exists(trace) ? await File.ReadAllTextAsync(trace, ct) : null);
    }

    public static List<string> DockerArgs(string outDir, string image, string module, string part, string init, int length, string? user, string runId)
    {
        var argv = new List<string> { "run", "--rm", "--label", $"tman.run={runId}", "--network", "none", "--memory", $"{MemoryMb}m", "--memory-swap", $"{MemoryMb}m" };
        if (user is not null) argv.AddRange(["--user", user]);
        argv.AddRange([
            "-e", "HOME=/tmp", "-e", $"JVM_ARGS=-Xmx{MemoryMb / 2}m", "-v", $"{Path.GetFullPath(outDir)}:/spec", "-w", "/spec", "--entrypoint", "/opt/apalache/bin/apalache-mc",
            image, "check", "--out-dir=/tmp/out", $"--run-dir=/spec/{part}", $"--init={init}", "--inv=Inductive", $"--length={length}", "--no-deadlock", module + ".tla",
        ]);
        return argv;
    }

    /// <summary>What a run said: 0 no error, 12 a counterexample, anything else that nothing was concluded.</summary>
    internal static (NotInductive? Against, string? Fault) Read(int exit, string output, string? trace)
    {
        if (exit == 0 && output.Contains("The outcome is: NoError", StringComparison.Ordinal)) return (null, null);
        if (exit == Counterexample && trace != null && JsonNode.Parse(trace)?["states"] is JsonArray { Count: > 0 } states)
        {
            var before = Values(states[0]!);
            return (new NotInductive(states.Count == 1, before, states.Count == 1 ? before : Values(states[^1]!)), null);
        }
        var said = output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Contains("rror", StringComparison.Ordinal) && !l.StartsWith("EXITCODE", StringComparison.Ordinal));
        return (null, $"Apalache ended with code {exit} and no result{(said == null ? "" : $": {said}")}");
    }

    private static Dictionary<string, string> Values(JsonNode state) => state.AsObject().Where(v => !v.Key.StartsWith('#')).ToDictionary(v => v.Key, v => Text(v.Value), StringComparer.Ordinal);

    private static string Text(JsonNode? v) => v is JsonObject o && o["#bigint"] is { } n ? n.ToString()
        : v is JsonObject s && s["#set"] is JsonArray members ? $"{{{string.Join(", ", members.Select(Text))}}}"
        : v?.ToString() ?? "?";
}
