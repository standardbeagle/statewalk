namespace Statewalk.Engine;

/// <summary>Two values together: value <see cref="X"/> of column <see cref="A"/> and value <see cref="Y"/> of the later column <see cref="B"/>, by position.</summary>
public readonly record struct ValuePair(int A, int X, int B, int Y) : IComparable<ValuePair>
{
    public int CompareTo(ValuePair other) => (A, X, B, Y).CompareTo((other.A, other.X, other.B, other.Y));
}

/// <summary>
/// Chooses combinations in which every wanted two values are together at least once: far fewer than all with all, and
/// enough to find what two values together make go wrong. The same input always gives the same choice.
/// </summary>
public static class Pairwise
{
    /// <summary>Every two values of two columns, for columns of these sizes.</summary>
    public static IEnumerable<ValuePair> Pairs(IReadOnlyList<int> sizes) =>
        from a in Enumerable.Range(0, sizes.Count)
        from b in Enumerable.Range(a + 1, sizes.Count - a - 1)
        from x in Enumerable.Range(0, sizes[a])
        from y in Enumerable.Range(0, sizes[b])
        select new ValuePair(a, x, b, y);

    /// <summary>At most <paramref name="budget"/> rows, one position per column, and how many of the wanted pairs they do not reach.</summary>
    /// <param name="allows">
    /// Whether a row, of which some columns may still be null, can be had; every row can when it is left out. A wanted pair it does not allow is
    /// passed over and not counted. A column stays null in a row where none of its values is allowed with the others.
    /// </param>
    public static (IReadOnlyList<int?[]> Rows, int NotReached) Choose(IReadOnlyList<int> sizes, IEnumerable<ValuePair> wanted, int budget = int.MaxValue, Func<int?[], bool>? allows = null)
    {
        int?[] Start(ValuePair p)
        {
            var row = new int?[sizes.Count];
            (row[p.A], row[p.B]) = (p.X, p.Y);
            return row;
        }
        bool Allows(int?[] row, int k, int v)
        {
            if (allows == null) return true;
            row[k] = v;
            var ok = allows(row);
            row[k] = null;
            return ok;
        }
        var left = wanted.Where(p => allows == null || allows(Start(p))).ToHashSet();
        var rows = new List<int?[]>();
        while (left.Count > 0 && rows.Count < budget)
        {
            var row = Start(left.Min());
            for (var k = 0; k < sizes.Count; k++)
                // Each in turn the one that covers most of what is left with those chosen.
                row[k] ??= Enumerable.Range(0, sizes[k]).Where(v => Allows(row, k, v)).Select(v => (int?)v)
                    .MaxBy(v => Enumerable.Range(0, sizes.Count).Count(o => row[o] is { } w && left.Contains(o < k ? new(o, w, k, v!.Value) : new(k, v!.Value, o, w))));
            left.RemoveWhere(p => row[p.A] == p.X && row[p.B] == p.Y);
            rows.Add(row);
        }
        return (rows, left.Count);
    }
}
