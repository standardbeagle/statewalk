using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using Statewalk.Seams;

namespace Queues;

/// <summary>
/// A queue around one lock. A thread locks, looks, changes the line, releases the lock and wakes whoever sleeps. One that finds no room
/// (or no item) joins the sleepers while it still has the lock, so that nobody can change the line and miss it, and looks again when it
/// is woken. <c>Monitor.Wait</c> and <c>PulseAll</c> do the same; here each step can be seen.
/// </summary>
public sealed class MutexQueue(int capacity, Fault fault = Fault.None) : IQueue
{
    private readonly Lock _lock = new();
    private readonly ConcurrentQueue<ManualResetEventSlim> _sleepers = new();
    private volatile ImmutableList<Item> _line = [];

    private bool HasRoom => _line.Count < capacity;

    private bool HasItem => !_line.IsEmpty;

    public void Put(Item item, CancellationToken stop = default)
    {
        while (!(fault == Fault.LooksBeforeLocking ? LookThenLock() : LockThenLook(() => HasRoom))) Sleep(stop);
        _line = _line.Add(item);
        Point("mutex.wrote");
        _lock.Exit();
        Point("mutex.unlocked");
        WakeAll();
    }

    public Item Take(CancellationToken stop = default)
    {
        while (!LockThenLook(() => HasItem)) Sleep(stop);
        var item = _line[0];
        _line = _line.RemoveAt(0);
        Seams.Probe($"mutex.hand.{Environment.CurrentManagedThreadId}", item);
        Point("mutex.took");
        _lock.Exit();
        Point("mutex.unlocked");
        WakeAll();
        return item;
    }

    public QueueView Look() => new(_line, [], _sleepers.Count, Busy: false);

    /// <summary>Ends with the lock taken, whatever it saw.</summary>
    private bool LockThenLook(Func<bool> canGoOn)
    {
        Point("mutex.outside");
        _lock.Enter();
        Point("mutex.locked");
        var saw = canGoOn();
        Point("mutex.looked");
        return saw;
    }

    /// <summary>The fault: what it saw may be over by the time it has the lock. Its points have names of their own, since other steps come after them.</summary>
    private bool LookThenLock()
    {
        Point("mutex.early.outside");
        var saw = HasRoom;
        Point("mutex.early.looked");
        _lock.Enter();
        Point("mutex.early.locked");
        return saw;
    }

    /// <summary>Called with the lock, returns without it, once woken.</summary>
    private void Sleep(CancellationToken stop)
    {
        var bell = new ManualResetEventSlim();
        if (fault == Fault.LostWakeUp)
        {
            _lock.Exit();
            Point("mutex.leaving");
            _sleepers.Enqueue(bell);
        }
        else
        {
            _sleepers.Enqueue(bell);
            _lock.Exit();
        }
        Point("mutex.asleep");
        bell.Wait(stop);
    }

    private void WakeAll()
    {
        while (_sleepers.TryDequeue(out var bell)) bell.Set();
    }

    /// <summary>A pause point that also says which one it is, and whether this thread has the lock. Compiled out of a normal build.</summary>
    [Conditional(Seams.Symbol)]
    private void Point(string name)
    {
        Seams.Probe($"mutex.at.{Environment.CurrentManagedThreadId}", name);
        Seams.Probe($"mutex.holds.{Environment.CurrentManagedThreadId}", _lock.IsHeldByCurrentThread);
        Seams.At(name);
    }
}
