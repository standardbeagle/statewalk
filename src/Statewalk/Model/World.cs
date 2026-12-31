namespace Statewalk.Model;

/// <summary>The state of every instance of a model, in <see cref="Model.Instances"/> order. Immutable, compared by value.</summary>
public sealed class World : IEquatable<World>
{
    private readonly string[] _states;
    /// <summary>A sum over the instances, so that a world with one more change needs only that change.</summary>
    private readonly uint _hash;

    public World(string[] states, DataValues? facts = null)
    {
        _states = states;
        Facts = facts;
        for (var i = 0; i < states.Length; i++) _hash += Hash(i, states[i]);
    }

    private World(string[] states, uint hash, DataValues? facts) => (_states, _hash, Facts) = (states, hash, facts);

    /// <summary>Well mixed: worlds in which two instances have changed places must not add up to the same.</summary>
    private static uint Hash(int i, string state)
    {
        var h = (uint)state.GetHashCode() + (uint)i * 0x9E3779B1u;
        h = (h ^ h >> 15) * 0x85EBCA77u;
        h = (h ^ h >> 13) * 0xC2B2AE3Du;
        return h ^ h >> 16;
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
        var copy = _states.AsSpan().ToArray();
        copy[i] = state;
        return new World(copy, _hash - Hash(i, _states[i]) + Hash(i, state), Facts);
    }

    /// <summary>The hash of <see cref="With(int, string)"/>, without making that world. For worlds without <see cref="Facts"/>.</summary>
    internal int HashWith(int i, string state) => (int)(_hash - Hash(i, _states[i]) + Hash(i, state));

    /// <summary>Whether this is what <paramref name="other"/> is with the change. For worlds without <see cref="Facts"/>.</summary>
    internal bool IsWith(World other, int at, string state)
    {
        for (var i = 0; i < _states.Length; i++)
            if (_states[i] != (i == at ? state : other._states[i])) return false;
        return true;
    }

    public World With(DataValues facts) => new(_states, _hash, facts);

    public bool Equals(World? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other == null || _hash != other._hash || _states.Length != other._states.Length) return false;
        for (var i = 0; i < _states.Length; i++)
            if (_states[i] != other._states[i]) return false;
        return Equals(Facts, other.Facts);
    }

    public override bool Equals(object? obj) => obj is World w && Equals(w);

    public override int GetHashCode() => Facts == null ? (int)_hash : HashCode.Combine(_hash, Facts);

    public string Describe(Model model)
    {
        var text = new System.Text.StringBuilder();
        void Add(string name, string value) => text.Append(text.Length == 0 ? "" : ", ").Append(name).Append('=').Append(value);
        for (var i = 0; i < _states.Length; i++) Add(model.Instances[i].Name, _states[i]);
        for (var i = 0; i < Facts?.Count; i++)
            if (Facts[i] is not Unknown) Add($"{model.DataSlots[i].Instance.Name}.{model.DataSlots[i].Field.Name}", Values.Text(Facts[i]));
        return text.ToString();
    }

    public override string ToString() => string.Join("|", _states) + (Facts == null ? "" : "|" + Facts);
}
