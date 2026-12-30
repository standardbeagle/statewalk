using System.Collections.Concurrent;
using Queues;
using Queues.Drivers;
using Statewalk.Driver;

// Drives samples/queues/queue.kdl against either queue, in its normal build: Queues.Driver mutex | messages [fault].
// The faults are those of Queues.Fault, as for Queues.Race.
ThreadPool.SetMinThreads(16, 16);
var fault = args.Length > 1 ? Enum.Parse<Fault>(args[1]) : Fault.None;
Func<CancellationToken, IQueue> open = args is [var which, .. { Length: <= 1 }] ? which switch
{
    "mutex" => _ => new MutexQueue(capacity: 2, fault),
    "messages" => stop =>
    {
        var queue = new MessageQueue(capacity: 2, fault);
        Task.Run(() => queue.Run(stop));
        return queue;
    },
    _ => throw new ArgumentException($"no such queue: {which}"),
} : throw new ArgumentException("which queue: mutex or messages, and then a fault or nothing");
return await DriverHost.RunAsync(new QueueDriver(fault == Fault.None ? args[0] : $"{args[0]} with {fault}", open));

/// <summary>Each put and take is a call on a thread of its own, since the queue may hold it. After a step the driver waits until every call that is still open is one the queue holds.</summary>
sealed class QueueDriver(string name, Func<CancellationToken, IQueue> open) : IDriverHandler
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(20);

    private CancellationTokenSource _stop = new();
    private IQueue _queue = null!;
    private Dictionary<string, Task> _calls = [];
    private ConcurrentQueue<Item> _put = [];
    private ConcurrentQueue<Item> _taken = [];

    public Reply Hello(Request request) => new() { Result = "ok", Driver = $"queue-{name}", Adapters = ["classes"] };

    public Task<Reply> ResetAsync(Request request, CancellationToken ct)
    {
        _stop.Cancel();
        _stop = new();
        _queue = open(_stop.Token);
        (_calls, _put, _taken) = ([], [], []);
        return Task.FromResult(DriverHost.Ok());
    }

    public Task<Reply> PerformAsync(Request r, CancellationToken ct)
    {
        var (queue, stop, put, taken) = (_queue, _stop.Token, _put, _taken);
        Action call = r.Action switch
        {
            "put" => () =>
            {
                var item = Items.Of[r.Instance!].First(i => !put.Contains(i));
                queue.Put(item, stop);
                put.Enqueue(item);
            },
            "take" => () => taken.Enqueue(queue.Take(stop)),
            _ => throw new InvalidOperationException($"no such action: {r.Action}"),
        };
        _calls[r.Instance!] = Task.Run(call, CancellationToken.None);
        return Task.FromResult(SpinWait.SpinUntil(IsSettled, Deadline) ? DriverHost.Done() : Reply.Fault($"after {r.Action} on {r.Instance} a call neither ended nor was held"));
    }

    private bool IsSettled()
    {
        if (_calls.Values.FirstOrDefault(c => c.IsFaulted) is { } broken) broken.GetAwaiter().GetResult();
        // Counted before the look, so that the look sees all that an ended call did.
        var open = _calls.Values.Count(c => !c.IsCompleted);
        var queue = _queue.Look();
        return !queue.Busy && open == queue.Held;
    }

    public Task<Reply> ObserveAsync(Request r, CancellationToken ct) => Task.FromResult(r.Machine == "Item"
        ? Items.Look(r.Instance!, _queue.Look(), _put, _taken)
        : DriverHost.Ok(_calls.TryGetValue(r.Instance!, out var call) && !call.IsCompleted ? "Held" : "Free"));

    public Task ShutdownAsync()
    {
        _stop.Cancel();
        return Task.CompletedTask;
    }
}
