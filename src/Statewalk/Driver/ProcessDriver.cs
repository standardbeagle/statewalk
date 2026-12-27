using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Statewalk.Driver;

/// <summary>
/// A driver process speaking the protocol on stdio. stdout carries only protocol lines; stderr is the
/// driver's log, copied to <c>log</c>. Each request has a deadline; a missed deadline, a malformed
/// line or the process exiting is a <c>fault</c> reply, never a hang.
/// </summary>
public sealed class ProcessDriver : IDriver, IDriverLifetime
{
    private readonly Process _process;
    private readonly TimeSpan _deadline;
    private readonly TextWriter? _log;
    private readonly CancellationToken _stop;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Task _stderrPump;
    private int _nextId;

    private ProcessDriver(Process process, TimeSpan deadline, TextWriter? log, string name, CancellationToken stop)
    {
        _process = process;
        _deadline = deadline;
        _log = log;
        _stop = stop;
        _stderrPump = Task.Run(async () =>
        {
            string? line;
            while ((line = await process.StandardError.ReadLineAsync()) != null) _log?.WriteLine($"[{name}] {line}");
        });
    }

    /// <summary>The process has exited: every later request is a fault.</summary>
    public bool HasExited => _process.HasExited;

    /// <summary>The exit code once <see cref="HasExited"/>, else null.</summary>
    public int? ExitCode => _process.HasExited ? _process.ExitCode : null;

    /// <param name="command">A command line for the system's shell: <c>/bin/sh</c>, and <c>cmd.exe</c> on Windows.</param>
    /// <param name="name">Prefixes each line the driver writes to stderr (<c>[driver]</c> by default; <c>run --jobs</c> numbers them).</param>
    /// <param name="stop">Cancelled when statewalk itself is told to stop: the driver then has seconds to end, not half a minute.</param>
    public static ProcessDriver Start(string command, TimeSpan deadline, TextWriter? log = null, string? workingDirectory = null, string name = "driver", CancellationToken stop = default)
    {
        stop.ThrowIfCancellationRequested();
        var psi = new ProcessStartInfo(OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : "/bin/sh")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardInputEncoding = new UTF8Encoding(false),
            WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory,
        };
        if (OperatingSystem.IsWindows())
        {
            // As one string: cmd reads the rest of its line itself, and /s takes off the outer quotes alone. It finds npx.cmd as well as python.exe.
            psi.Arguments = $"/d /s /c \"{command}\"";
        }
        else
        {
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("exec " + command);
        }
        var p = Process.Start(psi) ?? throw new InvalidOperationException($"the driver did not start: {command}");
        return new ProcessDriver(p, deadline, log, name, stop);
    }

    public async Task<Reply> SendAsync(Request request, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_process.HasExited) return Reply.Fault($"the driver exited with code {_process.ExitCode}");
            var id = ++_nextId;
            var line = JsonSerializer.Serialize(request with { Id = id }, Protocol.Json);
            try
            {
                await _process.StandardInput.WriteLineAsync(line.AsMemory(), ct);
                await _process.StandardInput.FlushAsync(ct);
            }
            catch (IOException e)
            {
                // The process exited between the check above and the write (a broken pipe): a fault, like any exit.
                return Reply.Fault(_process.HasExited ? $"the driver exited with code {_process.ExitCode}" : $"the driver's input is closed: {e.Message}");
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(_deadline);
            try
            {
                while (true)
                {
                    var text = await _process.StandardOutput.ReadLineAsync(timeout.Token);
                    if (text == null) return Reply.Fault($"the driver closed its output during '{request.Op}'");
                    if (text.Trim().Length == 0) continue;
                    Reply? reply;
                    try
                    {
                        reply = JsonSerializer.Deserialize<Reply>(text, Protocol.Json);
                    }
                    catch (JsonException e)
                    {
                        // What a step gives on can be a session: it goes into no report.
                        return Reply.Fault($"the driver wrote a line that is not a reply: {(text.Contains("\"gives\"") ? "not shown, since it holds values for other steps" : Trim(text))} ({e.Message})");
                    }
                    if (reply == null) return Reply.Fault("the driver wrote an empty reply");
                    if (reply.Id != id) return Reply.Fault($"the driver answered id {reply.Id} to request {id}");
                    return reply;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return Reply.Fault($"the driver did not answer '{request.Op}' within {_deadline.TotalSeconds:0} s");
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string Trim(string s) => s.Length > 200 ? s[..200] + "…" : s;

    public async ValueTask DisposeAsync()
    {
        if (!_process.HasExited)
        {
            // On a stop the driver may leave at once and forget what it started, which nobody would find afterwards.
            var started = ProcessTree.Of(_process);
            var left = await LeavesAsync();
            if (!left || _stop.IsCancellationRequested)
                await ProcessTree.EndAsync([.. started.Union(ProcessTree.Of(_process))], _process, TimeSpan.FromSeconds(_stop.IsCancellationRequested ? 2 : 5));
            // Said afterwards: a log nobody reads must not keep the driver alive.
            if (!left) _log?.WriteLine("statewalk: the driver did not exit after bye; it was ended");
        }
        await _stderrPump.WaitAsync(TimeSpan.FromSeconds(5)).ContinueWith(_ => { });
        _process.Dispose();
    }

    /// <summary>
    /// Says goodbye and waits for the driver to shut its product down. When statewalk is stopping, the end of its input is the
    /// goodbye: a driver ends on it as it does on <c>bye</c>, and an answer it still owes is not waited for.
    /// </summary>
    private async Task<bool> LeavesAsync()
    {
        try
        {
            if (!_stop.IsCancellationRequested) await SendAsync(new Request { Op = "bye" }, _stop).WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (Exception e) when (e is TimeoutException or IOException) { return false; }
        catch (OperationCanceledException) { }
        try { _process.StandardInput.Close(); }
        catch (Exception e) when (e is IOException or InvalidOperationException) { }
        var exit = _process.WaitForExitAsync(CancellationToken.None);
        try
        {
            await exit.WaitAsync(TimeSpan.FromSeconds(30), _stop);
            return true;
        }
        catch (TimeoutException) { return false; }
        catch (OperationCanceledException) { }
        try
        {
            await exit.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
            return true;
        }
        catch (TimeoutException) { return false; }
    }
}
