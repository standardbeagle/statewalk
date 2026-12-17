namespace Statewalk.Model;

/// <summary>The state of every instance of a model, in <see cref="Model.Instances"/> order. Immutable, compared by value.</summary>
public sealed class World : IEquatable<World>
{
    private readonly string[] _states;
    private readonly int _hash;

    public World(string[] states)
    {
        _states = states;
        var h = new HashCode();
        foreach (var s in states) h.Add(s, StringComparer.Ordinal);
        _hash = h.ToHashCode();
    }

    public string this[int i] => _states[i];

    public int Count => _states.Length;

    public IReadOnlyList<string> States => _states;

    public World With(int i, string state)
    {
        if (_states[i] == state) return this;
        var copy = (string[])_states.Clone();
        copy[i] = state;
        return new World(copy);
    }

    public bool Equals(World? other) => other != null && _states.AsSpan().SequenceEqual(other._states);

    public override bool Equals(object? obj) => obj is World w && Equals(w);

    public override int GetHashCode() => _hash;

    public string Describe(Model model) => string.Join(", ", model.Instances.Select((inst, i) => $"{inst.Name}={_states[i]}"));

    public override string ToString() => string.Join("|", _states);
}
