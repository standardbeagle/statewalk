using Statewalk.Seams;

namespace Statewalk.Seams.Sample.Plain;

/// <summary>A product calling a pause point and a probe in a normal build, where neither call may survive.</summary>
public sealed class PlainCounter
{
    private int _value;

    public int Value => _value;

    /// <summary>How often the probe's argument was worked out: never, in a normal build.</summary>
    public int Looks { get; private set; }

    private int Inside()
    {
        Looks++;
        return _value;
    }

    public void Increment()
    {
        var seen = _value;
        Seams.At("plain.counter.read");
        _value = seen + 1;
        Seams.Probe("plain.counter.value", Inside());
    }
}
