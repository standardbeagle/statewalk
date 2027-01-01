namespace Statewalk.Driver;

/// <summary>
/// A driver that can say it has gone for good (its process exited), so <c>run --jobs</c> stops handing it
/// scenarios while another driver can still run them, and how it ended. A driver that does not implement it is taken to be alive, and to end well.
/// </summary>
public interface IDriverLifetime
{
    bool HasExited { get; }

    /// <summary>
    /// What went wrong when the driver ended, in words: it answered <c>bye</c> with a fault, or exited with a code other than 0. Null when nothing did, when
    /// statewalk had to end it, and until it is disposed. Ask the driver that was disposed, not one that wraps it for a run.
    /// </summary>
    string? EndFault => null;
}
