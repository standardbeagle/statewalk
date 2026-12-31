using System.Diagnostics;
using Statewalk.Driver;

namespace Statewalk.Bench;

/// <summary>A driver whose product is the grid itself, and answers after <paramref name="wait"/>: what is left is what statewalk and the pipe cost.</summary>
internal sealed class GridDriver(bool all, TimeSpan wait) : IDriverHandler
{
    private static readonly Dictionary<string, (string From, string To)> Moves = new() { ["go"] = ("A", "B"), ["on"] = ("B", "C"), ["up"] = ("C", "D"), ["back"] = ("D", "A") };
    private readonly Dictionary<string, string> _states = [];

    public Reply Hello(Request request) => new() { Result = "ok", Driver = "grid", Adapters = ["api"], Capabilities = all ? ["observe-all"] : [] };

    public Task<Reply> ResetAsync(Request request, CancellationToken ct)
    {
        _states.Clear();
        return Answer(DriverHost.Ok());
    }

    public Task<Reply> PerformAsync(Request request, CancellationToken ct)
    {
        var (from, to) = Moves[request.Action!];
        if (_states.GetValueOrDefault(request.Instance!, "A") != from) return Answer(DriverHost.Refused("no"));
        _states[request.Instance!] = to;
        return Answer(DriverHost.Done());
    }

    public Task<Reply> ObserveAsync(Request request, CancellationToken ct) => Answer(DriverHost.Ok(_states.GetValueOrDefault(request.Instance!, "A")));

    /// <summary>One question to the product, however many instances there are.</summary>
    public Task<Reply> ObserveAllAsync(Request request, CancellationToken ct) =>
        Answer(new Reply { Result = "ok", All = [.. request.All!.Select(l => DriverHost.Ok(_states.GetValueOrDefault(l.Instance, "A")))] });

    public Task ShutdownAsync() => Task.CompletedTask;

    private Task<Reply> Answer(Reply reply)
    {
        // Spins: a sleep of a millisecond takes as long as the system's timer likes.
        if (wait > TimeSpan.Zero) for (var since = Stopwatch.GetTimestamp(); Stopwatch.GetElapsedTime(since) < wait;) Thread.SpinWait(20);
        return Task.FromResult(reply);
    }
}
