using System.Collections.Concurrent;
using Statewalk.Driver;
using Statewalk.Seams;

namespace Queues.Drivers;

/// <summary>
/// What the drivers of both inner models share: every party of the model is a thread that stops at each pause point, and a step of the
/// model lets one of them run to its next point. The state of a party is the point it stands at.
/// </summary>
abstract class Steps : IDriverHandler
{
    private CancellationTokenSource _stop = new();
    private readonly Dictionary<string, Task> _work = [];
    private readonly ConcurrentDictionary<string, int> _threads = new();

    protected SeamControl Seams { get; private set; } = new();

    /// <summary>The items whose put has returned.</summary>
    protected ConcurrentQueue<Item> Put { get; private set; } = [];

    /// <summary>The items a take has returned.</summary>
    protected ConcurrentQueue<Item> Taken { get; private set; } = [];

    protected abstract string Name { get; }

    protected abstract string[] Points { get; }

    public Reply Hello(Request request) => new() { Result = "ok", Driver = Name, Adapters = ["pause-points"], Capabilities = ["ready"], ReadyActions = [.. ReadyActions] };

    /// <summary>The actions <see cref="Ready"/> never leaves out. One the model does not have may be among them.</summary>
    protected abstract string[] ReadyActions { get; }

    /// <summary>The steps the queue and its parties are about to take, read from where each of them stands.</summary>
    protected abstract IEnumerable<ReadyStep> Ready();

    public Task<Reply> ReadyAsync(Request request, CancellationToken ct) => Task.FromResult(DriverHost.Ok() with { Ready = [.. Ready()] });

    /// <summary>Makes a new queue and starts its parties.</summary>
    protected abstract Task StartAsync(CancellationToken stop);

    public async Task<Reply> ResetAsync(Request request, CancellationToken ct)
    {
        await EndAsync();
        _stop = new();
        Seams = new();
        (Put, Taken) = ([], []);
        await StartAsync(_stop.Token);
        return DriverHost.Ok();
    }

    /// <summary>Starts a party on a thread of its own and waits until it stands at its first point.</summary>
    protected Task<Settled> StartPartyAsync(string party, Action work)
    {
        Seams.Arm(party, Points);
        _work[party] = Seams.Run(party, () => Task.Factory.StartNew(Work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default));
        return SettleAsync(party);

        void Work()
        {
            _threads[party] = Environment.CurrentManagedThreadId;
            work();
        }
    }

    /// <summary>The thread a party runs on, by which the queue speaks of it.</summary>
    protected int ThreadOf(string party) => _threads[party];

    protected Task<Settled> StartProducerAsync(string party, IQueue queue, CancellationToken stop)
    {
        var put = Put;
        return StartPartyAsync(party, () =>
        {
            foreach (var item in Items.Of[party])
            {
                queue.Put(item, stop);
                put.Enqueue(item);
            }
        });
    }

    /// <summary>Lets a party run to its next point, its end, or a place where it is held. Null when it stands at no point.</summary>
    protected async Task<Settled?> GoAsync(string party) => Seams.Go(party) ? await SettleAsync(party) : null;

    private async Task<Settled> SettleAsync(string party)
    {
        var settled = await Seams.SettleAsync(party, _work[party]);
        if (_work[party].IsFaulted) await _work[party];
        return settled;
    }

    protected bool HasEnded(string party) => _work[party].IsCompleted;

    public abstract Task<Reply> PerformAsync(Request r, CancellationToken ct);

    public abstract Task<Reply> ObserveAsync(Request r, CancellationToken ct);

    /// <summary>Stops every party: those held by the queue give up, those at a point run on and find the stop.</summary>
    private async Task EndAsync()
    {
        _stop.Cancel();
        Seams.Dispose();
        await Task.WhenAll(_work.Values).WaitAsync(TimeSpan.FromSeconds(20)).ContinueWith(ended =>
        {
            if (ended.Exception?.InnerException is TimeoutException late) throw late;
        }, TaskScheduler.Default);
        _work.Clear();
    }

    public Task ShutdownAsync() => EndAsync();
}
