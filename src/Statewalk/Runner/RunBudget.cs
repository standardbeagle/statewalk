using System.Diagnostics;
using Statewalk.Driver;

namespace Statewalk.Runner;

/// <summary>
/// How much of a driver's time a run may take. It counts what is sent through <see cref="On"/>, and no scenario is to start once it is spent:
/// the one that is running ends. Requests give the same run every time, minutes do not.
/// </summary>
public sealed class RunBudget(int? requests, double? minutes)
{
    private readonly long _start = Stopwatch.GetTimestamp();
    private int _sent;

    public int Sent => Volatile.Read(ref _sent);

    public TimeSpan Took => Stopwatch.GetElapsedTime(_start);

    /// <summary>What is spent, in words; null while there is some left.</summary>
    /// <param name="share">Of the whole budget, from 0 to 1.</param>
    public string? Spent(double share = 1) =>
        requests is { } r && Sent >= r * share ? "the budget of requests" : minutes is { } m && Took.TotalMinutes >= m * share ? "the budget of time" : null;

    public IDriver On(IDriver driver) => new Counted(this, driver);

    private sealed class Counted(RunBudget budget, IDriver driver) : IDriver, IDriverLifetime
    {
        public bool HasExited => driver is IDriverLifetime { HasExited: true };

        public Task<Reply> SendAsync(Request request, CancellationToken ct = default)
        {
            Interlocked.Increment(ref budget._sent);
            return driver.SendAsync(request, ct);
        }

        public ValueTask DisposeAsync() => driver.DisposeAsync();
    }
}
