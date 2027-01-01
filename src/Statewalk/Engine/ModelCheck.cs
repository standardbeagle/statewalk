using Statewalk.Model;

namespace Statewalk.Engine;

/// <summary>A rule that breaks in <paramref name="State"/>. For an eventually, <paramref name="Way"/> goes on from there without it, and <paramref name="Why"/> says what is wrong with that.</summary>
public sealed record Found(string Kind, string Rule, string? Instance, string State, IReadOnlyList<string> Path, IReadOnlyList<string>? Way = null, string? Why = null);

/// <summary>What exploring a model showed: its reachable states, with its data where data decides nothing, and each rule that breaks in them, once.</summary>
public sealed record ModelCheck(StateSpace Space, DataSpace? Data)
{
    public Model.Model Model => Space.Model;

    public IReadOnlyList<Found> Violations { get; } = Find(Space, Data);

    /// <summary>The state limit cut the exploration off, so what lies past it is not judged.</summary>
    public bool Truncated => Space.Truncated || Data?.Truncated == true;

    /// <summary>Every state was explored, and no rule breaks in any.</summary>
    public bool Ok => Violations.Count == 0 && !Truncated;

    /// <param name="seen">Told now and then how many states were explored, and whether those are the ones with data.</param>
    /// <param name="limit">How many states are explored at most.</param>
    /// <param name="bound">How much memory the searches may hold; past it a <see cref="SearchBoundException"/> ends them.</param>
    public static ModelCheck Of(Model.Model model, Action<int, bool>? seen = null, int limit = StateSpace.DefaultLimit, SearchBound? bound = null)
    {
        var space = StateSpace.Explore(model, limit, seen: n => seen?.Invoke(n, false), bound: bound);
        return new ModelCheck(space, model.HasData && !model.Decides ? DataSpace.Explore(model, limit, seen: n => seen?.Invoke(n, true), bound: bound) : null);
    }

    /// <summary>What the rules without a step bound rely on, which no exploration can show; null when there is no such rule.</summary>
    public static string? Assumed(Model.Model model)
    {
        if (!model.InTheEnd.Any()) return null;
        IEnumerable<string> Fair(Fairness f, string word) => Names(model, f) is { Count: > 0 } of ? [$"{word} fairness of {string.Join(", ", of)}"] : [];
        return $"{string.Join(", ", model.InTheEnd.Select(e => e.Name))}: something goes on as long as it can; {string.Join("; ", Fair(Fairness.Strong, "strong").Concat(Fair(Fairness.Weak, "weak")).DefaultIfEmpty("no fairness"))}";
    }

    /// <summary>The actions of which that much fairness is assumed.</summary>
    public static IReadOnlyList<string> Names(Model.Model model, Fairness fair) => [.. model.Actions.Where(a => a.Fair == fair).Select(a => $"{a.Machine}.{a.Name}")];

    /// <summary>What is no violation and still worth a look: moves nothing enables, and an eventually that is an invariant.</summary>
    public IReadOnlyList<string> Warnings() =>
    [
        .. Space.UnreachableMoves().Select(u => $"no reachable state enables {u}"),
        .. Model.Actions.Any(a => a.Fair != Fairness.None) && !Model.InTheEnd.Any() ? new[] { "fair= changes nothing: only an eventually without within= relies on it, and the model has none" } : [],
        .. Model.Eventually.Where(e => !Space.Truncated && Space.States.All(w => e.Expr.Holds(Model, w))).Select(e => $"eventually '{e.Name}' holds in every reachable state: make it an invariant"),
    ];

    private static List<Found> Find(StateSpace space, DataSpace? data)
    {
        var model = space.Model;
        var violations = space.Violations.Select(v => new Found(v.Kind, v.Rule, null, v.State.Describe(model), Texts(v.Path))).ToList();
        // A rule that reads data is judged by data exploration, not by the control-only space.
        if (data != null)
            violations.AddRange(data.Violations.Where(v => violations.All(x => x.Rule != v.Rule))
                .Select(v => new Found(v.Kind, v.Rule, v.Instance, DataSpace.Describe(model, v.State), Texts(v.Path))));
        // Part of the graph says nothing about every way on; a truncated exploration fails by itself.
        if (!space.Truncated)
            violations.AddRange(model.Eventually.Select(e => Eventually.Check(space, e)).OfType<Overdue>()
                .Select(v => new Found("eventually", v.Rule.Name, null, v.From.Describe(model), Texts(v.Path), Texts(v.Way), v.Why)));
        return violations;
    }

    private static List<string> Texts<T>(IEnumerable<T> steps) where T : notnull => [.. steps.Select(s => s.ToString()!)];
}

/// <summary>A variant held to its <c>expect</c>: every rule it names must break.</summary>
public sealed record VariantCheck(VariantDef Variant, ModelCheck Check)
{
    /// <summary>The rules that had to break and did not.</summary>
    public IReadOnlyList<string> Missing => [.. Variant.Expect.Where(r => Breaking(r) == null)];

    /// <summary>The rules that break and were not named.</summary>
    public IReadOnlyList<string> AlsoBreaks =>
        [.. Check.Violations.Where(v => !Variant.Expect.Any(r => Is(r, v))).Select(v => v.Kind == "deadlock" ? VariantDef.Deadlock : v.Rule).Distinct()];

    public bool Ok => Missing.Count == 0;

    /// <summary>How a rule breaks in the variant; null when it does not.</summary>
    public Found? Breaking(string rule) => Check.Violations.FirstOrDefault(v => Is(rule, v));

    private static bool Is(string rule, Found v) => rule == VariantDef.Deadlock ? v.Kind == "deadlock" : v.Kind is "invariant" or "eventually" && v.Rule == rule;
}
