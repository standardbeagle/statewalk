using System.Text.Json.Nodes;
using Statewalk.Driver;
using Statewalk.Seams;

namespace Queues.Drivers;

/// <summary>Drives samples/queues/mutex.kdl: each action is one thread's run from its pause point to the next.</summary>
sealed class MutexSteps(Fault fault) : Steps
{
    private static readonly string[] s_parties = ["a", "b", "c", "d"];

    private MutexQueue _queue = null!;

    protected override string Name => $"mutex-steps{(fault == Fault.None ? "" : $" with {fault}")}";

    protected override string[] Points => ["mutex.outside", "mutex.locked", "mutex.looked", "mutex.wrote", "mutex.took", "mutex.unlocked", "mutex.leaving", "mutex.asleep",
        "mutex.early.outside", "mutex.early.looked", "mutex.early.locked"];

    // Not what comes after a look with the lock: that hangs on what the thread saw, which the queue does not say.
    protected override string[] ReadyActions =>
        [.. new[] { "lock", "look", "release", "wake", "join" }.SelectMany(a => new[] { $"Producer.{a}", $"Consumer.{a}" })];

    protected override IEnumerable<ReadyStep> Ready()
    {
        foreach (var party in s_parties)
        {
            var next = Seams.ParkedAt(party) switch
            {
                "mutex.outside" or "mutex.early.looked" => "lock",
                "mutex.locked" or "mutex.early.outside" => "look",
                "mutex.wrote" or "mutex.took" => "release",
                "mutex.unlocked" => "wake",
                "mutex.leaving" => "join",
                _ => null,
            };
            if (next != null) yield return new(Items.Of.ContainsKey(party) ? "Producer" : "Consumer", next, party);
        }
    }

    protected override async Task StartAsync(CancellationToken stop)
    {
        var (queue, taken) = (_queue = new MutexQueue(capacity: 2, fault), Taken);
        foreach (var producer in Items.Of.Keys) await StartProducerAsync(producer, queue, stop);
        foreach (var consumer in new[] { "c", "d" })
            await StartPartyAsync(consumer, () =>
            {
                while (!stop.IsCancellationRequested) taken.Enqueue(queue.Take(stop));
            });
    }

    public override async Task<Reply> PerformAsync(Request r, CancellationToken ct)
    {
        if (await GoAsync(r.Instance!) is not { } settled) return DriverHost.Unsupported($"{r.Instance} stands at no pause point");
        // Whoever was woken goes back to look again; whoever was not sleeps on.
        if (r.Action == "wake")
            foreach (var sleeper in s_parties.Where(p => p != r.Instance && Seams.ParkedAt(p) == "mutex.asleep"))
                await GoAsync(sleeper);
        return r.Action == "lock" && settled.Kind == SettleKind.Blocked ? DriverHost.Waiting("another thread has the lock") : DriverHost.Done();
    }

    public override Task<Reply> ObserveAsync(Request r, CancellationToken ct)
    {
        if (r.Machine == "Item")
            return Task.FromResult(Items.Look(r.Instance!, _queue.Look(), Put, [.. Taken, .. new[] { "c", "d" }.Select(InHand).OfType<Item>()]));
        // The last point it passed: one that waits for the lock is still outside, and one that sleeps is asleep, held there or not.
        var state = HasEnded(r.Instance!) ? "Done" : Probed("at", r.Instance!)!.GetValue<string>() switch
        {
            "mutex.outside" or "mutex.early.outside" => "Outside",
            "mutex.locked" or "mutex.early.locked" => "Locked",
            "mutex.looked" or "mutex.early.looked" => "Looked",
            "mutex.wrote" => "Wrote",
            "mutex.took" => "Took",
            "mutex.unlocked" => "Unlocked",
            "mutex.leaving" => "Leaving",
            "mutex.asleep" => "Asleep",
            var other => other,
        };
        return Task.FromResult(DriverHost.Ok(state) with { Fields = new() { ["holds"] = !HasEnded(r.Instance!) && Probed("holds", r.Instance!)!.GetValue<bool>() } });
    }

    /// <summary>What a consumer took out of the line, while its take has not returned yet.</summary>
    private Item? InHand(string consumer) =>
        Seams.ParkedAt(consumer) is "mutex.took" or "mutex.unlocked" ? Items.Named(Probed("hand", consumer)!.GetValue<string>()) : null;

    /// <summary>What the queue said last of a party's thread.</summary>
    private JsonNode? Probed(string what, string party) =>
        Seams.TryProbed($"mutex.{what}.{ThreadOf(party)}", out var value) ? value : throw new InvalidOperationException($"the queue said no '{what}' of {party}");
}
