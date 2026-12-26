using System.Text;

namespace Statewalk.Terminal;

/// <summary>
/// Tells the terminal what a long command is doing (OSC 7501, https://www.superlogical.com/rex/docs/build/program-status):
/// <c>working</c> while it goes on, then <c>done</c>, <c>error</c> or <c>idle</c>. It writes to <c>/dev/tty</c>, and only when
/// standard output is a terminal, so no report ever gets into a pipe, a file or a log.
/// <para>
/// A command that is over within <see cref="After"/> reports nothing. From then on a timer writes what <see cref="Working"/>
/// was told last, so the caller may tell it as often as it likes. A tick that comes after the end writes nothing:
/// tests/Statewalk.Tests/models/program-status.kdl.
/// </para>
/// </summary>
public sealed class ProgramStatus : IDisposable
{
    public static readonly TimeSpan After = TimeSpan.FromSeconds(1), Every = TimeSpan.FromMilliseconds(500);

    private const int MaxText = 200;

    private readonly Lock _gate = new();
    private readonly Stream? _terminal;
    private readonly Timer? _timer;
    private volatile Tuple<string, int?> _now;
    private Tuple<string, int?>? _written;
    private bool _over;

    /// <param name="terminal">Where the reports go; null reports nothing. Closed at the end.</param>
    /// <param name="timed">False leaves the ticks to the caller.</param>
    internal ProgramStatus(Stream? terminal, string message, bool timed = true)
    {
        _terminal = terminal;
        _now = new(message, null);
        if (terminal != null && timed) _timer = new Timer(_ => Tick(), null, After, Every);
    }

    public static ProgramStatus Begin(string message) => new(OpenTerminal(), message);

    private static Stream? OpenTerminal()
    {
        if (OperatingSystem.IsWindows() || Console.IsOutputRedirected || Environment.GetEnvironmentVariable("TERM") is null or "" or "dumb") return null;
        try
        {
            return new FileStream("/dev/tty", FileMode.Open, FileAccess.Write, FileShare.ReadWrite, bufferSize: 0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // No controlling terminal.
            return null;
        }
    }

    /// <summary>What the command is doing now, and how far it is (0 to 100) where that is known.</summary>
    public void Working(string message, int? progress = null) => _now = new(message, progress);

    internal void Tick()
    {
        lock (_gate)
        {
            var now = _now;
            if (_over || now.Equals(_written)) return;
            Write(Render("working", now.Item1, now.Item2));
            _written = now;
        }
    }

    /// <summary>The command finished; a violation it found is a result like any other.</summary>
    public void Done(string message) => End("done", message);

    /// <summary>The command itself could not do its work.</summary>
    public void Failed(string message) => End("error", message);

    /// <summary>Somebody stopped the command.</summary>
    public void Stopped() => End("idle", "stopped");

    private void End(string state, string message)
    {
        lock (_gate)
        {
            if (_over) return;
            _over = true;
            _timer?.Dispose();
            if (_written != null) Write(Render(state, message, null));
            _terminal?.Dispose();
        }
    }

    /// <summary>Ends the reports without a last one; the terminal drops <c>working</c> when the process exits.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _over = true;
            _timer?.Dispose();
            _terminal?.Dispose();
        }
    }

    private void Write(byte[] report)
    {
        try
        {
            _terminal?.Write(report);
        }
        catch (IOException)
        {
            // The terminal is gone. The command's result does not depend on it.
        }
    }

    internal static byte[] Render(string state, string message, int? progress)
    {
        // A report whose text holds a control character is discarded whole.
        var text = new string([.. message.Select(c => char.IsControl(c) ? ' ' : c)]).Trim();
        if (text.Length > MaxText) text = text[..(MaxText - 1)] + "…";
        return Encoding.ASCII.GetBytes($"\e]7501;state={state}:app=statewalk{(progress is { } p ? $":progress={Math.Clamp(p, 0, 100)}" : "")}:msg={Convert.ToBase64String(Encoding.UTF8.GetBytes(text))}\e\\");
    }
}
