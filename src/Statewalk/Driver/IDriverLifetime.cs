namespace Statewalk.Driver;

/// <summary>
/// A driver that can say it has gone for good (its process exited), so <c>run --jobs</c> stops handing it
/// scenarios while another driver can still run them. A driver that does not implement it is taken to be alive.
/// </summary>
public interface IDriverLifetime
{
    bool HasExited { get; }
}
