using Statewalk.Seams;

namespace Statewalk.Seams.Sample.Plain;

/// <summary>A product calling a pause point in a normal build, where the call must not survive.</summary>
public sealed class PlainCounter
{
    private int _value;

    public int Value => _value;

    public void Increment()
    {
        var seen = _value;
        Seams.At("plain.counter.read");
        _value = seen + 1;
    }
}
