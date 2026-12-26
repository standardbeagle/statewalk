namespace Statewalk.Model;

/// <summary>The state of every instance of a model, in <see cref="Model.Instances"/> order. Immutable, compared by value.</summary>
public sealed class World : IEquatable<World>
{
    private readonly string[] _states;
    private readonly int _hash;

    public World(string[] states, DataValues? facts = null)
    {
        _states = states;
        Facts = facts;
        var h = new HashCode();
        foreach (var s in states) h.Add(s, StringComparer.Ordinal);
        if (facts != null) h.Add(facts);
        _hash = h.ToHashCode();
    }

    /// <summary>
    /// The fields the model's guards, cases and rules read (<see cref="Model.Decides"/>), in <see cref="Model.DataSlots"/>
    /// order with <see cref="Unknown"/> for every other field. Null in a model whose data decides nothing.
    /// </summary>
    public DataValues? Facts { get; }

    public string this[int i] => _states[i];

    public int Count => _states.Length;

    public IReadOnlyList<string> States => _states;

    public World With(int i, string state)
    {
        if (_states[i] == state) return this;
        var copy = (string[])_states.Clone();
        copy[i] = state;
        return new World(copy, Facts);
    }

    public World With(DataValues facts) => new(_states, facts);

    public bool Equals(World? other) => other != null && _states.AsSpan().SequenceEqual(other._states) && Equals(Facts, other.Facts);

    public override bool Equals(object? obj) => obj is World w && Equals(w);

    public override int GetHashCode() => _hash;

    public string Describe(Model model) => string.Join(", ", model.Instances.Select((inst, i) => $"{inst.Name}={_states[i]}").Concat(Known(model)));

    private IEnumerable<string> Known(Model model) => Facts == null ? [] : model.DataSlots.Select((s, i) => (s, i)).Where(x => Facts[x.i] is not Unknown)
        .Select(x => $"{x.s.Instance.Name}.{x.s.Field.Name}={Values.Text(Facts[x.i])}");

    public override string ToString() => string.Join("|", _states) + (Facts == null ? "" : "|" + Facts);
}
