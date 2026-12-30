namespace Queues;

/// <summary>
/// Where one party leaves letters for another: the only thing the parties of the message queue share. A letter goes straight to a
/// reader that waits. (<c>System.Threading.Channels</c> has the same, but cannot say whether somebody waits.)
/// </summary>
public sealed class Mailbox<T>
{
    private readonly Lock _lock = new();
    private readonly Queue<T> _letters = new();
    private readonly LinkedList<TaskCompletionSource<T>> _readers = new();

    public IReadOnlyList<T> Letters { get { lock (_lock) return [.. _letters]; } }

    /// <summary>How many readers wait for a letter.</summary>
    public int Waiting { get { lock (_lock) return _readers.Count; } }

    public void Post(T letter)
    {
        TaskCompletionSource<T> reader;
        lock (_lock)
        {
            if (_readers.First is not { } first)
            {
                _letters.Enqueue(letter);
                return;
            }
            reader = first.Value;
            _readers.RemoveFirst();
        }
        reader.SetResult(letter);
    }

    public bool TryTake(out T letter)
    {
        lock (_lock) return _letters.TryDequeue(out letter!);
    }

    /// <summary>Takes the first letter, and waits for one when there is none.</summary>
    public T Take(CancellationToken stop)
    {
        var reader = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            if (_letters.TryDequeue(out var letter)) return letter;
            _readers.AddLast(reader);
        }
        // Whoever stops waiting takes nothing: a letter that was already on its way to it is still taken.
        using var stopped = stop.Register(() =>
        {
            bool waited;
            lock (_lock) waited = _readers.Remove(reader);
            if (waited) reader.SetCanceled(stop);
        });
        return reader.Task.GetAwaiter().GetResult();
    }
}
