using System.Runtime.InteropServices;

namespace Statewalk.Terminal;

/// <summary>
/// SIGINT and SIGTERM as a cancelled token, for a command that has started something (a driver, a container) and has to
/// end it before it exits. A second signal ends the command at once, as it would without this.
/// </summary>
public sealed class StopSignal : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly PosixSignalRegistration[] _registrations;
    private int _exit;

    public StopSignal() => _registrations = [On(PosixSignal.SIGINT, 130), On(PosixSignal.SIGTERM, 143)];

    public CancellationToken Token => _stop.Token;

    /// <summary>The exit code of a process the signal ended (128 and its number); null while none came.</summary>
    public int? Exit => Volatile.Read(ref _exit) is var e and not 0 ? e : null;

    private PosixSignalRegistration On(PosixSignal signal, int exit) => PosixSignalRegistration.Create(signal, c =>
    {
        if (Interlocked.CompareExchange(ref _exit, exit, 0) != 0) return;
        c.Cancel = true;
        _stop.Cancel();
    });

    public void Dispose()
    {
        // The token's source is left alone: a signal that is just being handled still cancels it.
        foreach (var r in _registrations) r.Dispose();
    }
}
