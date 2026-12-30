using System.Globalization;
using System.Numerics;
using Statewalk.Engine;
using Statewalk.Model;

namespace Statewalk.Spaces;

/// <summary>How large a space is, about what it takes to drive all of it, and what would fit. It suggests; what a space claims stays as it is declared.</summary>
/// <param name="States">Those explored: all of them, or the first ones when <paramref name="CutOff"/>.</param>
/// <param name="Refusals">Attempts the model forbids, and those that have to wait.</param>
/// <param name="Requests">For every move and every refusal of all of <paramref name="States"/>.</param>
public sealed record SpaceSize(int States, long Moves, long Refusals, long Requests, bool CutOff, EvidenceKind Suggested, string? Split)
{
    /// <summary>The most requests at which driving everything is suggested.</summary>
    public const long Drivable = 50_000;

    private const int Sample = 2_000;

    /// <summary>The size of a checked model. Data that decides nothing is no part of its states, and a cut there leaves as much unknown.</summary>
    public static SpaceSize Of(ModelCheck check) => Of(check.Space, check.Truncated || check.Data?.OutOfBound > 0);

    private static SpaceSize Of(StateSpace space, bool truncated)
    {
        var model = space.Model;
        var cutOff = truncated || IsCutOff(space);
        // The refusals of a large space are counted in some of its states, evenly spread.
        var every = Math.Max(1, space.States.Count / Sample);
        // A state that breaks its own range or view can be asked nothing.
        var sampled = space.States.Where((w, i) => i % every == 0 && Semantics.Unfit(model, w) == null).ToList();
        var refusals = sampled.Sum(w => (long)Tour.Forbidden(model, w).Count()) * space.States.Count / Math.Max(1, sampled.Count);
        var requests = (space.Edges.Count + refusals) * (1 + model.Instances.Count);
        return new SpaceSize(space.States.Count, space.Edges.Count, refusals, requests, cutOff,
            model.Kind == ModelKind.Concept ? EvidenceKind.Concept : cutOff ? EvidenceKind.Fuzzed : requests > Drivable ? EvidenceKind.Partial : EvidenceKind.Complete,
            cutOff || requests > Drivable ? SplitOf(space) : null);
    }

    /// <summary>States were left out: by the limit, or by a field's <c>bound</c>, past which nothing is explored.</summary>
    public static bool IsCutOff(StateSpace space) => space.Truncated || space.OutOfBound > 0;

    /// <summary>The machines that nothing connects, as spaces of their own; or, when all are connected, the machine that multiplies most.</summary>
    private static string? SplitOf(StateSpace space)
    {
        var model = space.Model;
        var part = model.Machines.ToDictionary(m => m.Name, m => m.Name, StringComparer.Ordinal);
        void Join(IEnumerable<string> machines)
        {
            var all = machines.Select(m => part[m]).Distinct().ToList();
            foreach (var m in part.Keys.ToList()) if (all.Contains(part[m])) part[m] = all[0];
        }
        foreach (var a in model.Actions)
        {
            var reads = a.Cases.Select(c => c.When).Append(a.Requires).Concat(a.AllDataOps.SelectMany(o => new[] { o.When, o.Value })).Concat(a.AllEffects.Select(e => e.When)).OfType<Expr>();
            Join(reads.SelectMany(e => MachinesIn(model, e)).Concat(Semantics.Touches(model, a)).Append(a.Machine));
        }
        foreach (var i in model.Invariants) Join(MachinesIn(model, i.Expr).Concat(i.Machine == null ? [] : [i.Machine]));
        foreach (var e in model.Eventually) Join(MachinesIn(model, e.Expr));

        // How many values each instance has by itself, in what was explored.
        var values = model.Instances.Select((_, i) => space.States.Select(w => Local(model, w, i)).Distinct().Count()).ToList();
        BigInteger Product(Func<InstanceDef, bool> of) => model.Instances.Select((x, i) => (x, i)).Where(p => of(p.x)).Aggregate(BigInteger.One, (n, p) => n * values[p.i]);
        var parts = part.GroupBy(p => p.Value, p => p.Key).ToList();
        if (parts.Count > 1)
            return $"nothing connects {string.Join(" with ", parts.Select(p => string.Join(" and ", p)))}: as spaces of their own they have at most {string.Join(" + ", parts.Select(p => Short(Product(i => p.Contains(i.Machine)))))} states";
        var most = model.Machines.Where(m => m.Instances.Count > 1).MaxBy(m => Product(i => i.Machine == m.Name));
        return most == null ? null : string.Create(CultureInfo.InvariantCulture, $"every machine is connected with the others; {most.Name} multiplies most, with {most.Instances.Count} instances of up to {values[model.IndexOf(most.Instances[0].Name)]} values each");
    }

    private static string Local(Model.Model model, World w, int instance) =>
        w[instance] + (w.Facts == null ? "" : string.Concat(model.DataSlots.Select((s, i) => (s, i)).Where(x => x.s.Instance == model.Instances[instance]).Select(x => "|" + w.Facts[x.i])));

    /// <summary>The machines whose records an expression reads.</summary>
    internal static IEnumerable<string> MachinesIn(Model.Model model, Expr e) =>
        e.Names().Select(n => n.Kind switch
        {
            "machine" => n.Name,
            "instance" when model.IndexOf(n.Name) >= 0 => model.MachineOf(n.Name).Name,
            "field" when n.Scope != null && model.IndexOf(n.Scope) >= 0 => model.MachineOf(n.Scope).Name,
            _ => null,
        }).OfType<string>().Distinct();

    private static string Short(BigInteger n) => n < 1_000_000 ? ((long)n).ToString("N0", CultureInfo.InvariantCulture) : $"10^{(int)BigInteger.Log10(n)}";
}
