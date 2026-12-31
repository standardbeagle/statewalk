using System.Text;

namespace Statewalk.Bench;

/// <summary>
/// The synthetic model: N instances of one machine that each go round four states on their own, so it has 4^N states and N * 4^N steps.
/// The bare programs here know that and nothing else about models. They do what <c>check</c> and <c>gen</c> have to do for it, with
/// nothing in between: what they take is the limit.
/// </summary>
internal sealed class Grid(int n)
{
    private static readonly string[] States = ["A", "B", "C", "D"];
    private static readonly string[] Actions = ["go", "on", "up", "back"];

    public static string Model(int n)
    {
        var sb = new StringBuilder("model \"grid\"\nfixture \"f\"\nactor \"a\" role=\"r\"\nmachine \"J\" {\n state \"A\" initial=#true observe=\"a\"\n state \"B\" observe=\"b\"\n state \"C\" observe=\"c\"\n state \"D\" observe=\"d\"\n");
        for (var i = 0; i < n; i++) sb.Append($" instance \"i{i}\"\n");
        for (var k = 0; k < 4; k++) sb.Append($" action \"{Actions[k]}\" {{\n  roles \"r\"\n  move from=\"{States[k]}\" to=\"{States[(k + 1) % 4]}\"\n }}\n");
        return sb.Append($"}}\ninvariant \"some\" \"count(J where state is D) <= {n}\"\n").ToString();
    }

    // A state is two bits an instance. A step is k * n + i: action k on instance i, which allows it in state k alone.
    private readonly List<uint> _states = [];
    private readonly List<(int From, byte Step, int To)> _edges = [];
    private readonly List<(int Parent, byte Step)> _parents = [];

    private void Search()
    {
        var known = new Dictionary<uint, int> { [0] = 0 };
        _states.Add(0);
        _parents.Add((-1, 0));
        for (var w = 0; w < _states.Count; w++)
        {
            var s = _states[w];
            var d = 0;
            for (var i = 0; i < n; i++) if ((s >> 2 * i & 3) == 3) d++;
            if (d > n) throw new InvalidOperationException("the rule breaks");
            for (var k = 0; k < 4; k++)
            for (var i = 0; i < n; i++)
            {
                if ((s >> 2 * i & 3) != k) continue;
                var next = s & ~(3u << 2 * i) | (uint)((k + 1) % 4) << 2 * i;
                ref var to = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(known, next, out var seen);
                if (!seen)
                {
                    to = _states.Count;
                    _states.Add(next);
                    _parents.Add((w, (byte)(k * n + i)));
                }
                _edges.Add((w, (byte)(k * n + i), to));
            }
        }
    }

    /// <summary>The first two steps of each pair of transitions, in the order of the search.</summary>
    private IEnumerable<(int First, int Second)> Pairs()
    {
        var taken = new ulong[4 * n];
        for (var e = 0; e < _edges.Count; e++)
        {
            var (_, t, to) = _edges[e];
            // Every state has a step for each instance, and its steps stand together.
            for (var x = to * n; x < to * n + n; x++)
            {
                if ((taken[t] >> _edges[x].Step & 1) != 0) continue;
                taken[t] |= 1ul << _edges[x].Step;
                yield return (e, x);
            }
        }
    }

    /// <summary>What <c>check</c> says of the model.</summary>
    public string Check()
    {
        Search();
        ulong transitions = 0, refusals0 = 0, refusals1 = 0;
        foreach (var e in _edges) transitions |= 1ul << e.Step;
        foreach (var s in _states)
            for (var k = 0; k < 4; k++)
            for (var i = 0; i < n; i++)
            {
                var at = (int)(s >> 2 * i & 3);
                if (at == k) continue;
                var probe = (k * n + i) * 4 + at;
                if (probe < 64) refusals0 |= 1ul << probe;
                else refusals1 |= 1ul << (probe - 64);
            }
        return $"explored {_states.Count} reachable states, {_edges.Count} steps\ncoverage targets: {ulong.PopCount(transitions)} transitions, {Pairs().Count()} transition pairs, {ulong.PopCount(refusals0) + ulong.PopCount(refusals1)} refusal probes";
    }

    /// <summary>Writes the files <c>gen</c> writes for the model, byte for byte.</summary>
    public void Gen(string file, string dir)
    {
        Search();
        var names = new byte[4 * n][];
        var lines = new byte[4 * n][];
        var probes = new byte[4 * n][];
        for (var k = 0; k < 4; k++)
        for (var i = 0; i < n; i++)
        {
            names[k * n + i] = Encoding.UTF8.GetBytes($"{Actions[k]} i{i}: {States[k]} -> {States[(k + 1) % 4]}");
            lines[k * n + i] = Encoding.UTF8.GetBytes($"  Do {Actions[k]} on i{i} as a\n  Expect i{i} is {States[(k + 1) % 4]}\n");
            probes[k * n + i] = Encoding.UTF8.GetBytes($"  Do {Actions[k]} on i{i} as a   # forbidden: state\n  Expect refused\n");
        }
        void Path(Bytes to, int w)
        {
            if (_parents[w].Parent < 0) return;
            Path(to, _parents[w].Parent);
            to.Add(lines[_parents[w].Step]);
        }
        Bytes Start(string note, string what) => new Bytes().Add(Encoding.UTF8.GetBytes($"# Generated by statewalk gen from {file}: {note}\n# Regenerate rather than edit.\nFeature: grid: {what}\n\n"));

        var all = Start("One scenario per local transition (action, instance, from, to), reached by the shortest path.", "every transition");
        ulong seen = 0;
        foreach (var (from, step, _) in _edges)
        {
            if ((seen >> step & 1) != 0) continue;
            seen |= 1ul << step;
            all.Add("Scenario: "u8).Add(names[step]).Add("\n"u8);
            Path(all, from);
            all.Add(lines[step]).Add("\n"u8);
        }
        all.Write(System.IO.Path.Combine(dir, "transitions.feature"));

        all = Start("One scenario per pair of local transitions that can happen one after the other.", "every transition pair");
        foreach (var (e1, e2) in Pairs())
        {
            all.Add("Scenario: "u8).Add(names[_edges[e1].Step]).Add(", then "u8).Add(names[_edges[e2].Step]).Add("\n"u8);
            Path(all, _edges[e1].From);
            all.Add(lines[_edges[e1].Step]).Add(lines[_edges[e2].Step]).Add("\n"u8);
        }
        all.Write(System.IO.Path.Combine(dir, "pairs.feature"));

        all = Start("One scenario per reachable world: every attempt the model forbids there is refused and changes nothing.", "refusals in every state");
        var at = new byte[4 * n][];
        for (var i = 0; i < n; i++)
        for (var s = 0; s < 4; s++) at[i * 4 + s] = Encoding.UTF8.GetBytes($"{(i == 0 ? "" : ", ")}i{i}={States[s]}");
        for (var w = 0; w < _states.Count; w++)
        {
            all.Add("Scenario: refusals when "u8);
            for (var i = 0; i < n; i++) all.Add(at[i * 4 + (int)(_states[w] >> 2 * i & 3)]);
            all.Add("\n"u8);
            Path(all, w);
            for (var k = 0; k < 4; k++)
            for (var i = 0; i < n; i++)
                if ((_states[w] >> 2 * i & 3) != k) all.Add(probes[k * n + i]);
            all.Add("\n"u8);
        }
        all.Write(System.IO.Path.Combine(dir, "refusals.feature"));
    }

    private sealed class Bytes
    {
        private byte[] _all = new byte[1 << 16];
        private int _length;

        public Bytes Add(ReadOnlySpan<byte> more)
        {
            if (_length + more.Length > _all.Length) Array.Resize(ref _all, Math.Max(_all.Length * 2, _length + more.Length));
            more.CopyTo(_all.AsSpan(_length));
            _length += more.Length;
            return this;
        }

        public void Write(string path)
        {
            using var f = File.OpenHandle(path, FileMode.Create, FileAccess.Write);
            RandomAccess.Write(f, _all.AsSpan(0, _length), 0);
        }
    }
}
