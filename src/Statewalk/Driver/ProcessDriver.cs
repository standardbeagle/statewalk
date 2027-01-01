using System.Collections.Concurrent;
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
    private readonly Task _stderrPump;

    /// <summary>The reply to the first <c>bye</c>: whoever says it again finds a driver that is leaving.</summary>
    private Reply? _bye;

    /// <summary>
    /// The requests for the one thread that talks to the driver. It writes, waits for the answer, and goes on with whoever asked: that one's next request
    /// is there by the time it looks. A run makes a request at a time, and handing each to another thread and back took longer than the pipe does.
    /// </summary>
    private readonly BlockingCollection<Exchange> _asked = [];

    private sealed class Exchange(Request request) : TaskCompletionSource<Reply>
    {
        public Request Request => request;

        /// <summary>Nobody waits for the answer any more.</summary>
        public volatile bool GivenUp;
    }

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
        new Thread(Talk) { IsBackground = true, Name = $"statewalk {name}" }.Start();
    }

    /// <summary>The process has exited: every later request is a fault.</summary>
    public bool HasExited => _process.HasExited;

    /// <summary>The exit code once <see cref="HasExited"/>, else null.</summary>
    public int? ExitCode => _process.HasExited ? _process.ExitCode : null;

    public string? EndFault { get; private set; }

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
        ct.ThrowIfCancellationRequested();
        var exchange = new Exchange(request);
        _asked.Add(exchange, ct);
        try
        {
            var reply = await exchange.Task.WaitAsync(_deadline, ct);
            if (request.Op == "bye") _bye ??= reply;
            return reply;
        }
        catch (OperationCanceledException)
        {
            exchange.GivenUp = true;
            throw;
        }
        catch (TimeoutException)
        {
            exchange.GivenUp = true;
            return Reply.Fault($"the driver did not answer '{request.Op}' within {_deadline.TotalSeconds:0} s");
        }
    }

    private void Talk()
    {
        var id = 0;
        // What came after its request was given up: it is the first answer the next request finds, and a fault there.
        string? late = null;
        foreach (var exchange in _asked.GetConsumingEnumerable())
        {
            try
            {
                var reply = Exchanged(exchange, ++id, ref late);
                exchange.TrySetResult(reply);
            }
            catch (Exception e)
            {
                exchange.TrySetException(e);
            }
        }
    }

    private Reply Exchanged(Exchange exchange, int id, ref string? late)
    {
        if (_process.HasExited) return Reply.Fault($"the driver exited with code {_process.ExitCode}");
        try
        {
            _process.StandardInput.WriteLine(JsonSerializer.Serialize(exchange.Request with { Id = id }, Protocol.Json));
            _process.StandardInput.Flush();
        }
        catch (IOException e)
        {
            // The process exited between the check above and the write (a broken pipe): a fault, like any exit.
            return Reply.Fault(_process.HasExited ? $"the driver exited with code {_process.ExitCode}" : $"the driver's input is closed: {e.Message}");
        }
        string? text;
        do
        {
            text = late ?? _process.StandardOutput.ReadLine();
            late = null;
            if (text == null) return Reply.Fault($"the driver closed its output during '{exchange.Request.Op}'");
        }
        while (string.IsNullOrWhiteSpace(text));
        if (exchange.GivenUp) late = text;
        try
        {
            var reply = JsonSerializer.Deserialize<Reply>(text, Protocol.Json);
            if (reply == null) return Reply.Fault("the driver wrote an empty reply");
            return reply.Id != id ? Reply.Fault($"the driver answered id {reply.Id} to request {id}") : reply;
        }
        catch (JsonException e)
        {
            // What a step gives on can be a session: it goes into no report.
            return Reply.Fault($"the driver wrote a line that is not a reply: {(text.Contains("\"gives\"") ? "not shown, since it holds values for other steps" : Trim(text))} ({e.Message})");
        }
    }

    private static string Trim(string s) => s.Length > 200 ? s[..200] + "…" : s;

    public async ValueTask DisposeAsync()
    {
        var left = true;
        if (!_process.HasExited)
        {
            // On a stop the driver may leave at once and forget what it started, which nobody would find afterwards.
            var started = ProcessTree.Of(_process);
            left = await LeavesAsync();
            if (!left || _stop.IsCancellationRequested)
                await ProcessTree.EndAsync([.. started.Union(ProcessTree.Of(_process))], _process, TimeSpan.FromSeconds(_stop.IsCancellationRequested ? 2 : 5));
            // Said afterwards: a log nobody reads must not keep the driver alive.
            if (!left) _log?.WriteLine("statewalk: the driver did not exit after bye; it was ended");
        }
        if (left && !_stop.IsCancellationRequested) EndFault = FaultAtEnd(_process.ExitCode);
        _asked.CompleteAdding();
        await _stderrPump.WaitAsync(TimeSpan.FromSeconds(5)).ContinueWith(_ => { });
        _process.Dispose();
    }

    /// <summary>What is wrong with how a driver left by itself; null when nothing is.</summary>
    private string? FaultAtEnd(int code)
    {
        // Only a reply the driver wrote has the id of its request. That it gave none is no fault of its own: then the code says how it ended.
        var said = _bye is { Id: > 0 } reply && reply.Is("fault") ? $"the driver answered 'bye' with a fault: {reply.Message ?? "it did not say which"}" : null;
        if (code == 0) return said;
        return said == null ? $"the driver exited with code {code} {(_bye == null ? "before" : "after")} 'bye'" : $"{said}; it exited with code {code}";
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
