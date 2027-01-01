using Statewalk.Driver;
using Statewalk.Seams;

namespace Queues.Drivers;

/// <summary>Drives samples/queues/messages.kdl. The queue's own thread is a party too: it stops before each delivery.</summary>
sealed class MessageSteps(Fault fault) : Steps
{
    private const string QueueItself = "queue";

    private sealed class ConsumerDied : Exception;

    /// <summary>A consumer's place in the scenario: its end of the queue, and the item it works with.</summary>
    private sealed class Party(MessageQueue.Consumer end)
    {
        public MessageQueue.Consumer End { get; } = end;
        public Item? Holding { get; set; }
        public bool Dies { get; set; }
    }

    private MessageQueue _queue = null!;
    private Dictionary<string, Party> _consumers = [];

    protected override string Name => $"message-steps{(fault == Fault.None ? "" : $" with {fault}")}";

    protected override string[] Points => ["messages.send", "messages.no-room", "messages.read", "messages.deliver", "messages.ask", "messages.asked", "consumer.works", "consumer.dead"];

    // What the queue does twice has a name of its own, as in the variant `delivered-twice`. That a consumer dies is the driver's doing, so it is never ready.
    protected override string[] ReadyActions => ["Consumer.ask", "Consumer.deliver", "Consumer.deliverAgain", "Consumer.receive", "Consumer.acknowledge", "Consumer.returns"];

    protected override IEnumerable<ReadyStep> Ready()
    {
        if (_queue.NextDelivery is var (item, to))
            yield return new("Consumer", _queue.Look().OnTheirWay.Contains(item) ? "deliverAgain" : "deliver", _consumers.Single(c => c.Value.End == to).Key, new() { ["item"] = item.ToString() });
        foreach (var (name, party) in _consumers)
        {
            var next = Seams.ParkedAt(name) switch
            {
                "messages.ask" => "ask",
                "messages.asked" when party.End.Delivered != null => "receive",
                "consumer.works" => "acknowledge",
                "consumer.dead" => "returns",
                _ => null,
            };
            if (next != null) yield return new("Consumer", next, name);
        }
    }

    protected override async Task StartAsync(CancellationToken stop)
    {
        var queue = _queue = new MessageQueue(capacity: 2, fault);
        _consumers = new[] { "c", "d" }.ToDictionary(name => name, _ => new Party(new MessageQueue.Consumer(queue)));
        await StartPartyAsync(QueueItself, () => queue.Run(stop));
        foreach (var producer in Items.Of.Keys) await StartProducerAsync(producer, queue, stop);
        foreach (var (name, party) in _consumers)
        {
            var (seams, taken) = (Seams, Taken);
            await StartPartyAsync(name, () =>
            {
                while (!stop.IsCancellationRequested) Consume(party, seams, taken, stop);
            });
        }
    }

    private static void Consume(Party party, SeamControl seams, System.Collections.Concurrent.ConcurrentQueue<Item> taken, CancellationToken stop)
    {
        try
        {
            taken.Enqueue(party.End.Take(item =>
            {
                party.Holding = item;
                seams.Reach("consumer.works");
                party.Holding = null;
                if (party.Dies) throw new ConsumerDied();
            }, stop));
        }
        catch (ConsumerDied)
        {
            party.Dies = false;
            seams.Reach("consumer.dead");
        }
    }

    public override async Task<Reply> PerformAsync(Request r, CancellationToken ct)
    {
        if (r.Action is "deliver" or "deliverAgain")
        {
            if (Seams.ParkedAt(QueueItself) != "messages.deliver") return DriverHost.Refused("nothing-to-deliver");
            await GoAsync(QueueItself);
            return DriverHost.Done();
        }
        if (r.Action == "dies") _consumers[r.Instance!].Dies = true;
        if (await GoAsync(r.Instance!) is not { } settled) return DriverHost.Unsupported($"{r.Instance} stands at no pause point");
        // The queue reads its post, unless it is about to deliver: then it does so once it is let go.
        while (Seams.ParkedAt(QueueItself) == "messages.read" && _queue.HasPost) await GoAsync(QueueItself);
        return settled.Point == "messages.no-room" ? DriverHost.Waiting("the queue has no room to give") : DriverHost.Done();
    }

    public override Task<Reply> ObserveAsync(Request r, CancellationToken ct)
    {
        if (r.Machine == "Item") return Task.FromResult(Items.Look(r.Instance!, _queue.Look(), Put, Taken));
        if (r.Machine == "Producer") return Task.FromResult(DriverHost.Ok(HasEnded(r.Instance!) ? "Done" : "Sending"));
        var party = _consumers[r.Instance!];
        var state = Seams.ParkedAt(r.Instance!) switch
        {
            "messages.ask" => "Idle",
            "messages.asked" => party.End.Delivered == null ? "Asking" : "Delivered",
            "consumer.works" => "Holding",
            "consumer.dead" => "Dead",
            var other => $"at {other ?? "no point"}",
        };
        return Task.FromResult(DriverHost.Ok(state) with { Fields = new() { ["has"] = (party.Holding ?? party.End.Delivered)?.ToString() ?? "none" } });
    }
}
