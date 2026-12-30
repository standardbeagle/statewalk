namespace Queues;

/// <summary>The nth item of a producer; written <c>a1</c>.</summary>
public readonly record struct Item(string Producer, int Number)
{
    public override string ToString() => $"{Producer}{Number}";
}

/// <summary>
/// A queue with room for a fixed number of items. Items on their way to a consumer take room until they are consumed.
/// <para>
/// <c>stop</c> is for the end of the whole queue. It is no way to give up one call and go on: the message queue may still deliver an item
/// to the call that gave up, and nobody would finish with it. The models have no such step.
/// </para>
/// </summary>
public interface IQueue
{
    /// <summary>Puts an item, and waits while there is no room.</summary>
    void Put(Item item, CancellationToken stop = default);

    /// <summary>Takes an item, and waits while there is none.</summary>
    Item Take(CancellationToken stop = default);

    QueueView Look();
}

/// <summary>What a queue holds at one moment.</summary>
/// <param name="Waiting">The items in the line, first to go first.</param>
/// <param name="OnTheirWay">The items given to a consumer that has not acknowledged them.</param>
/// <param name="Held">How many calls wait for room or for an item.</param>
/// <param name="Busy">The queue still has work of its own to do, so the rest may be about to change.</param>
public sealed record QueueView(IReadOnlyList<Item> Waiting, IReadOnlyCollection<Item> OnTheirWay, int Held, bool Busy);

/// <summary>A fault that can be switched on, to show which promise it breaks.</summary>
public enum Fault
{
    None,

    /// <summary>Mutex: a thread releases the lock first and joins the sleepers after it.</summary>
    LostWakeUp,

    /// <summary>Mutex: a producer looks for room before it has the lock.</summary>
    LooksBeforeLocking,

    /// <summary>Messages: an item that is not acknowledged yet is given out again.</summary>
    DeliveredTwice,

    /// <summary>Messages: the item of a consumer that died is not put back.</summary>
    LostWithItsConsumer,
}
