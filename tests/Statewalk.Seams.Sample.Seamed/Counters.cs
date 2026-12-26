using Statewalk.Seams;

namespace Statewalk.Seams.Sample;

/// <summary>A read-then-write counter: two increments that interleave between the read and the write lose one.</summary>
public sealed class RacyCounter
{
    private int _value;

    public int Value => Volatile.Read(ref _value);

    public Task IncrementAsync() => Task.Run(() =>
    {
        var seen = Volatile.Read(ref _value);
        Seams.At("counter.read");
        Volatile.Write(ref _value, seen + 1);
        Seams.Probe("counter.value", seen + 1);
    });
}

/// <summary>The same counter with the read and the write under one lock: the second increment waits.</summary>
public sealed class LockedCounter
{
    private readonly Lock _gate = new();
    private int _value;

    public int Value { get { lock (_gate) return _value; } }

    public Task IncrementAsync() => Task.Run(() =>
    {
        lock (_gate)
        {
            var seen = _value;
            Seams.At("counter.read");
            _value = seen + 1;
        }
    });
}
