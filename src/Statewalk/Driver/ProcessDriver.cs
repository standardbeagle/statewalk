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
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Task _stderrPump;
    private int _nextId;

    private ProcessDriver(Process process, TimeSpan deadline, TextWriter? log, string name)
    {
        _process = process;
        _deadline = deadline;
        _log = log;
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

    /// <param name="name">Prefixes each line the driver writes to stderr (<c>[driver]</c> by default; <c>run --jobs</c> numbers them).</param>
    public static ProcessDriver Start(string command, TimeSpan deadline, TextWriter? log = null, string? workingDirectory = null, string name = "driver")
    {
        var psi = new ProcessStartInfo("/bin/sh")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardInputEncoding = new UTF8Encoding(false),
            WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory,
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("exec " + command);
        var p = Process.Start(psi) ?? throw new InvalidOperationException($"the driver did not start: {command}");
        return new ProcessDriver(p, deadline, log, name);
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
                        return Reply.Fault($"the driver wrote a line that is not a reply: {Trim(text)} ({e.Message})");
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
        try
        {
            if (!_process.HasExited)
            {
                await SendAsync(new Request { Op = "bye" }).WaitAsync(TimeSpan.FromSeconds(10));
                _process.StandardInput.Close();
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await _process.WaitForExitAsync(cts.Token);
            }
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException or IOException)
        {
            _log?.WriteLine("statewalk: the driver did not exit after bye; killing it");
            try { _process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        }
        await _stderrPump.WaitAsync(TimeSpan.FromSeconds(5)).ContinueWith(_ => { });
        _process.Dispose();
    }
}
