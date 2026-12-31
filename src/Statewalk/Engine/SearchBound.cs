namespace Statewalk.Engine;

/// <summary>
/// How much memory the process may hold while it searches, in bytes. The state limit does not bound that: a state can have
/// thousands of steps out of it, and each is kept. One bound serves every search of a command, since what the earlier ones
/// found is still held. The searches it is given to run on one thread.
/// </summary>
public sealed class SearchBound(long bytes)
{
    /// <summary>What this thread will have allocated when the bound can have been reached: until then there is nothing to measure.</summary>
    private long _next;

    public long Bytes { get; } = bytes;

    /// <summary>
    /// Half of the memory that is free, by the limits of a container where there are any: what comes after the search (coverage
    /// targets, scenarios, exports) needs room too. On a machine whose memory is in use, still a sixteenth of all it has.
    /// </summary>
    public static SearchBound OfFreeMemory()
    {
        // How much is in use is what the last collection saw, and at the start there was none.
        GC.Collect(0);
        var info = GC.GetGCMemoryInfo();
        return new SearchBound(Math.Max((info.TotalAvailableMemoryBytes - info.MemoryLoadBytes) / 2, info.TotalAvailableMemoryBytes / 16));
    }

    /// <summary>Ends the search when the process holds more than the bound. Cheap enough to ask at every step.</summary>
    /// <param name="reached">How many states the search has found.</param>
    /// <param name="explored">How many of them it has looked at.</param>
    internal void Check(Model.Model model, int reached, int explored)
    {
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        if (allocated < _next) return;
        var least = Bytes / 16;
        // With what is garbage by now, which is only worth collecting near the bound.
        var held = GC.GetTotalMemory(false);
        if (held > Bytes - least)
        {
            GC.Collect();
            held = GC.GetTotalMemory(false);
        }
        if (held > Bytes) throw new SearchBoundException(model.Name, Bytes, reached, explored);
        _next = allocated + Math.Max(Bytes - held, least);
    }
}

/// <summary>A search needed more memory than its <see cref="SearchBound"/>: nothing is known of the model.</summary>
public sealed class SearchBoundException(string model, long bytes, int reached, int explored)
    : Exception($"{model}: the search needs more memory than its bound of {bytes / (1024 * 1024)} MB; it reached {reached} states and explored {explored} of them");
