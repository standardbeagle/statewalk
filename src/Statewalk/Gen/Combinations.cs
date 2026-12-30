using System.Numerics;
using Statewalk.Binders;
using Statewalk.Engine;
using Statewalk.Model;

namespace Statewalk.Gen;

/// <summary>One payload of an action: a value for each of its parameters, in their order, tried at the step's world.</summary>
/// <param name="Outside">The one parameter whose value is outside its domain, so that it is clear which refusal is expected; null when all are inside.</param>
internal sealed record Payload(Edge At, IReadOnlyList<string> Values, ParamDef? Outside);

/// <summary>What combining the values of parameters did not try, by whole payloads and by two values together.</summary>
/// <param name="LeftOut">Payloads the model allows somewhere that no scenario has.</param>
/// <param name="AllowedNowhere">Payloads no reachable world allows.</param>
/// <param name="PairsNotReached">Two values of two parameters that the budget ended before.</param>
public sealed record NotCombined(BigInteger LeftOut, BigInteger AllowedNowhere, int PairsNotReached)
{
    public static readonly NotCombined None = new(0, 0, 0);

    public static NotCombined operator +(NotCombined a, NotCombined b) => new(a.LeftOut + b.LeftOut, a.AllowedNowhere + b.AllowedNowhere, a.PairsNotReached + b.PairsNotReached);
}

/// <summary>
/// The payloads of one action in which every two values (<see cref="Params.Variants"/>) of two parameters are together at least once.
/// A value outside its domain is combined with values inside theirs only, and two values inside count as tried only where nothing is
/// refused: a refusal would hide what they do together.
/// </summary>
internal sealed class Combinations
{
    private readonly ActionDef _action;
    private readonly bool[] _deciding;
    private readonly int[] _sizes;
    /// <summary>Per parameter its values, in the seed's order and the default last: where no value adds anything yet, an unusual one gives the parameters after it more to combine with.</summary>
    private readonly (string Value, string Class, bool InDomain)[][] _values;
    /// <summary>The first step for each way the deciding parameters are bound, with the text of each of them (null for the others).</summary>
    private readonly List<(Edge At, string?[] Bound)> _steps;

    public Combinations(StateSpace space, ActionDef action, int seed)
    {
        _action = action;
        var deciding = space.Model.DecidingParams(action);
        _deciding = [.. action.Params.Select(deciding.Contains)];
        // By a digest and not by Random, whose numbers may change with .NET: the files are committed, and compared.
        _values = [.. action.Params.Select(p => Params.Variants(p).OrderBy(v => v.Value == p.Default)
            .ThenBy(v => Evidence.Sha($"{seed} {action.Machine}.{action.Name} {p.Name}={v.Value}"), StringComparer.Ordinal).ToArray())];
        _sizes = [.. _values.Select(v => v.Length)];
        _steps = [.. space.Edges.Where(e => e.Step.Action.SameAs(action))
            .Select(e => (At: e, Bound: action.Params.Select((p, k) => _deciding[k] ? Params.TextOf(e.Step.Action, p) : null).ToArray()))
            .DistinctBy(s => string.Join('\n', s.Bound))];
    }

    /// <param name="shown">The payloads other scenarios already have; what is together in one of them is not asked for again.</param>
    public (IReadOnlyList<Payload> Payloads, NotCombined Not) Choose(IReadOnlyList<Payload> shown, int budget)
    {
        var payloads = new List<Payload>();
        var notReached = 0;
        // Those that are performed come first: they show what the values do together, a refusal only that it is refused.
        foreach (var outside in Outsides().Prepend(null))
        {
            var wanted = Pairwise.Pairs(_sizes).Where(p => outside is not { } o || o == (p.A, p.X) || o == (p.B, p.Y)).ToHashSet();
            foreach (var s in shown.Where(s => outside is { } o ? s.Outside == _action.Params[o.Column] && s.Values[o.Column] == _values[o.Column][o.Value].Value : s.Outside == null))
                wanted.RemoveWhere(p => s.Values[p.A] == _values[p.A][p.X].Value && s.Values[p.B] == _values[p.B][p.Y].Value);
            var (rows, missed) = Pairwise.Choose(_sizes, wanted, budget - payloads.Count, row => StepFor(row, outside) != null);
            notReached += missed;
            foreach (var row in rows)
            {
                var at = StepFor(row, outside)!;
                // Where no value fits with the others, the one the world has.
                payloads.Add(new Payload(at, [.. row.Select((v, k) => v is { } x ? _values[k][x].Value : Params.TextOf(at.Step.Action, _action.Params[k]))], outside is { } o ? _action.Params[o.Column] : null));
            }
        }
        var (all, allowed) = Count();
        var tried = shown.Concat(payloads).Where(p => p.Values.Select((v, k) => _values[k].Any(x => x.Value == v)).All(known => known))
            .Select(p => string.Join('\n', p.Values)).Distinct().Count();
        return (payloads, new NotCombined(allowed - tried, all - allowed, notReached));
    }

    private IEnumerable<(int Column, int Value)?> Outsides() =>
        from k in Enumerable.Range(0, _sizes.Length)
        from v in Enumerable.Range(0, _sizes[k])
        where !_values[k][v].InDomain
        select ((int, int)?)(k, v);

    /// <summary>The first step whose world allows the row's values, or null. The value outside its domain has none of its own: there the other parameters have to be allowed.</summary>
    private Edge? StepFor(int?[] row, (int Column, int Value)? outside)
    {
        for (var k = 0; k < row.Length; k++)
            if (row[k] is { } v && !_values[k][v].InDomain && outside != (k, v)) return null;
        return _steps.FirstOrDefault(s => !row.Where((v, k) => _deciding[k] && k != outside?.Column && v is { } x && _values[k][x].Value != s.Bound[k]).Any()).At;
    }

    /// <summary>How many payloads there are with one value outside its domain at most, and how many of them a reachable world allows.</summary>
    private (BigInteger All, BigInteger Allowed) Count()
    {
        var inside = _values.Select(vs => vs.Where(v => v.InDomain).Select(v => v.Value).ToHashSet(StringComparer.Ordinal)).ToArray();
        BigInteger Product(Func<int, bool> of) => Enumerable.Range(0, _sizes.Length).Where(of).Aggregate(BigInteger.One, (n, k) => n * inside[k].Count);
        BigInteger Allowed(int without) => Product(k => k != without && !_deciding[k])
            * _steps.Select(s => s.Bound.Where((_, k) => k != without && _deciding[k]).ToArray() is var bound
                    && s.Bound.Where((v, k) => k != without && _deciding[k] && !inside[k].Contains(v!)).Any() ? null : string.Join('\n', bound))
                .OfType<string>().Distinct().Count();
        var (all, allowed) = (Product(_ => true), Allowed(-1));
        foreach (var outside in Outsides())
        {
            all += Product(k => k != outside!.Value.Column);
            allowed += Allowed(outside!.Value.Column);
        }
        return (all, allowed);
    }
}
