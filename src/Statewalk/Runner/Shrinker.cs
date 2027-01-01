using System.Globalization;
using System.Text;
using Statewalk.Engine;
using Statewalk.Model;

namespace Statewalk.Runner;

/// <summary>What the model says of an attempt: the product performs it, refuses it, or holds it.</summary>
public enum Expected { Done, Refused, Waiting }

/// <summary>
/// One step of a path that was sent to the product. <paramref name="Action"/> is the action as the model declares it, and
/// <paramref name="Args"/> has every parameter. <paramref name="Forbidden"/> says why the model does not allow the step
/// (<see cref="Forbids"/>), null when it does. <paramref name="Code"/> is the refusal code a scenario named.
/// </summary>
public sealed record PathStep(ActionDef Action, string Instance, string? Actor, IReadOnlyDictionary<string, string> Args, Expected Expect, string? Forbidden, string? Code)
{
    internal static PathStep Of(Model.Model model, World world, Step step, IReadOnlyDictionary<string, string> args, Expected expect, string? code = null)
    {
        var declared = model.Machine(step.Action.Machine).ActionNamed(step.Action.Name)!;
        var full = Params.Full(step.Action, args);
        return new PathStep(declared, step.Instance, step.Actor, full, expect, expect == Expected.Done ? null : Forbids(model, world, declared, step.Instance, step.Actor, full), code);
    }

    /// <summary>
    /// Why the model does not allow a step, told apart further than <see cref="Refusals.ReasonFor"/> does: which parameter is
    /// outside its domain, and whether the instance exists, since a product may have no way to be asked about one that does not.
    /// </summary>
    internal static string? Forbids(Model.Model model, World world, ActionDef action, string instance, string? actor, IReadOnlyDictionary<string, string> args)
    {
        if (Refusals.ReasonFor(model, world, new Step(action, instance, actor), args) is not { } reason) return null;
        if (reason == "param") reason += $" {Params.FirstOutOfDomain(action, args)?.Name}";
        return model.Machine(action.Machine).Unborn(world[model.IndexOf(instance)]) ? $"{reason} of an instance that does not exist" : reason;
    }

    internal Step Bound(Model.Model model) => new(model.Bind(Action, Args, Actor) ?? Action, Instance, Actor);

    /// <summary>The step as a scenario's <c>Do</c> line has it: a parameter at its default is left out.</summary>
    public override string ToString()
    {
        var given = Action.Params.Where(p => Args[p.Name] != p.Default).Select(p => $"{p.Name}={Args[p.Name]}").ToList();
        return $"{Action.Name} on {Instance}{(Actor == null ? "" : $" as {Actor}")}{(given.Count == 0 ? "" : $" with {string.Join(", ", given)}")}" + Expect switch
        {
            Expected.Refused => $" (expect refused{(Code == null ? "" : $" {Code}")})",
            Expected.Waiting => " (expect waiting)",
            _ => "",
        };
    }
}

/// <summary>A failing path made smaller. <paramref name="Minimal"/>: every step left out and every value moved one place was tried, and none failed in the same way.</summary>
public sealed record ShrunkPath(IReadOnlyList<PathStep> Path, int Attempts, bool Minimal);

/// <summary>What makes two failures the same one. The values that were expected and seen are no part of it: they change with the parameters.</summary>
/// <param name="Detail">The refusal code, the invariant or the extra step the failure is about.</param>
/// <param name="Fields">The instances and fields that differed.</param>
internal sealed record SameFailure(string Kind, string? Machine, string? Action, string? Forbidden, string? Detail, string Fields);

/// <summary>What one path did, from a reset. <paramref name="Failure"/> is null unless the product disagreed with the model, and <paramref name="Sent"/> is how many steps were sent by then.</summary>
internal sealed record Replayed(Outcome Outcome, SameFailure? Failure, int Sent, string? Message);

/// <summary>How a search ended: the path to show, a sentence on it, and the small path, null when the failure did not come back.</summary>
internal sealed record Shrinking(IReadOnlyList<PathStep> Path, string Reproduced, ShrunkPath? Shrunk);

/// <summary>
/// Makes a failing path smaller: leaves steps out and moves parameters towards their defaults, for as long as the product
/// still fails in the same way. Only paths the model allows are sent, and each is replayed from a reset, at most
/// <paramref name="limit"/> of them. It decides by nothing but the model and the answers, so the same product gives the same path.
/// </summary>
internal sealed class Shrinker(Model.Model model, int limit, Func<IReadOnlyList<PathStep>, CancellationToken, Task<Replayed>> replay, int searchLimit = StateSpace.DefaultLimit)
{
    /// <summary>The smallest path so far that failed. The last step is the one it fails at.</summary>
    private IReadOnlyList<PathStep> _path = [];
    private SameFailure _failure = null!;
    /// <summary>The paths that did not fail in the same way.</summary>
    private readonly HashSet<string> _passed = new(StringComparer.Ordinal);
    private int _attempts;
    /// <summary>What ended the search before it was through.</summary>
    private string? _ended;

    public async Task<Shrinking> ShrinkAsync(IReadOnlyList<PathStep> taken, SameFailure failure, CancellationToken ct)
    {
        (_path, _failure) = (taken, failure);
        _attempts++;
        var again = await replay(taken, ct);
        if (again.Failure != failure)
        {
            var why = again.Outcome is Outcome.Error or Outcome.NotChecked ? $"replay could not finish: {again.Message}"
                : again.Failure == null ? "not reproduced: the path the run took passed when it was replayed"
                : $"not reproduced: the path the run took failed differently when it was replayed: {again.Failure.Kind}{(again.Failure.Action == null ? "" : $" at {again.Failure.Action}")}";
            return new Shrinking([.. taken.Where((s, i) => s.Expect == Expected.Done || i == taken.Count - 1)], why, null);
        }
        _path = [.. taken.Take(again.Sent)];
        if (_path.Count > 1)
        {
            // Two guesses that are often right and save most of the search: what was refused did not matter, and neither did the way there.
            await FailsAsync([.. _path.Where((s, i) => s.Expect == Expected.Done || i == _path.Count - 1)], ct);
            if (ShortestWay() is { } way) await FailsAsync(way, ct);
        }
        bool smaller;
        do
        {
            smaller = await LeaveOutAsync(ct);
            smaller |= await SimplifyAsync(ct);
        }
        while (smaller && _ended == null);
        const string reproduced = "reproduced by replaying this path";
        return new Shrinking(_path, _ended == null ? reproduced : $"{reproduced}; it may not be the smallest: {_ended}", new ShrunkPath(_path, _attempts, _ended == null));
    }

    /// <summary>The model's shortest way to where the last step is taken, when it is shorter than the one there is.</summary>
    private List<PathStep>? ShortestWay()
    {
        var before = model.Initial;
        foreach (var s in _path.SkipLast(1).Where(s => s.Expect == Expected.Done))
        {
            if (Semantics.Apply(model, before, s.Bound(model).Action, s.Instance) is not { } next) return null;
            before = next;
        }
        if (Planner.ToWorld(model, model.Initial, before, searchLimit) is not { } steps || steps.Count >= _path.Count - 1) return null;
        var way = new List<PathStep>();
        var world = model.Initial;
        foreach (var step in steps)
        {
            way.Add(PathStep.Of(model, world, step, new Dictionary<string, string>(), Expected.Done));
            world = Semantics.Apply(model, world, step.Action, step.Instance)!;
        }
        return [.. way, _path[^1]];
    }

    /// <summary>Leaves out half of the steps at a time, then a quarter, down to each single one. The last step stays.</summary>
    private async Task<bool> LeaveOutAsync(CancellationToken ct)
    {
        var smaller = false;
        for (var size = _path.Count - 1; size > 0; size /= 2)
        for (var at = 0; at < _path.Count - 1;)
        {
            var end = Math.Min(at + size, _path.Count - 1);
            if (await FailsAsync([.. _path.Take(at), .. _path.Skip(end)], ct)) smaller = true;
            else at = end;
        }
        return smaller;
    }

    private async Task<bool> SimplifyAsync(CancellationToken ct)
    {
        var smaller = false;
        for (var i = 0; i < _path.Count; i++)
        foreach (var p in _path[i].Action.Params)
        {
            bool moved;
            do
            {
                moved = false;
                foreach (var line in Lines(p, _path[i].Args[p.Name]))
                {
                    var steps = _path.Count;
                    if (!await NearerAsync(i, p, line, ct)) continue;
                    // Steps went with the value: what is at which place has changed.
                    if (_path.Count != steps) return true;
                    smaller = moved = true;
                    break;
                }
            }
            while (moved);
        }
        return smaller;
    }

    /// <summary>Moves one value along a line, to a place that fails and whose next one does not.</summary>
    private async Task<bool> NearerAsync(int step, ParamDef p, Line line, CancellationToken ct)
    {
        var steps = _path.Count;
        Task<bool> FailsWith(Int128 distance) =>
            FailsAsync([.. _path.Select((s, i) => i == step ? s with { Args = new Dictionary<string, string>(s.Args, StringComparer.Ordinal) { [p.Name] = line.At(distance) } } : s)], ct);
        if (await FailsWith(0)) return true;
        var (passes, fails) = ((Int128)0, line.Length);
        while (fails - passes > 1)
        {
            var middle = passes + (fails - passes) / 2;
            if (!await FailsWith(middle)) passes = middle;
            else if (_path.Count != steps) return true;
            else fails = middle;
        }
        return fails < line.Length;
    }

    /// <summary>Places between a value (at <paramref name="Length"/>) and a simpler one (at 0), each one place from the next.</summary>
    private sealed record Line(Int128 Length, Func<Int128, string> At);

    /// <summary>
    /// The ways to move a value towards its parameter's default. Every parameter of a model has one. One place is 1 for a number and
    /// one position in the list for a choice. For a text it is one character: taken from its end or its start, added, or replaced by the default's.
    /// </summary>
    private static IEnumerable<Line> Lines(ParamDef p, string value)
    {
        var simplest = p.Default!;
        if (value == simplest) yield break;
        switch (p.Type)
        {
            case "int" or "minutes":
                // What is no number has none beside it.
                if (Values.Parse(p.Type, value) is not long from || Values.Parse(p.Type, simplest) is not long to || from == to) yield break;
                yield return new Line(Int128.Abs((Int128)from - to), d => (from > to ? to + d : to - d).ToString(CultureInfo.InvariantCulture));
                break;
            case "choice":
                var choices = p.Choices.ToList();
                var (at, first) = (choices.IndexOf(value), choices.IndexOf(simplest));
                if (at >= 0) yield return new Line(Math.Abs(at - first), d => choices[at > first ? first + (int)d : first - (int)d]);
                break;
            case "bool":
                yield return new Line(1, d => d == 0 ? simplest : value);
                break;
            default:
                yield return new Line(1, d => d == 0 ? simplest : value);
                // By whole characters: half of one is no text.
                Rune[] now = [.. value.EnumerateRunes()], aim = [.. simplest.EnumerateRunes()];
                static string Text(IEnumerable<Rune> runes) => string.Concat(runes);
                var longer = now.Length - aim.Length;
                if (longer > 0)
                {
                    yield return new Line(longer, d => Text(now.Take(aim.Length + (int)d)));
                    yield return new Line(longer, d => Text(now.Skip(longer - (int)d)));
                }
                if (longer < 0) yield return new Line(-longer, d => Text(now.Concat(aim.Skip(now.Length).Take(-longer - (int)d))));
                for (var i = 0; i < Math.Min(now.Length, aim.Length); i++)
                {
                    var place = i;
                    if (now[i] != aim[i]) yield return new Line(1, d => d == 0 ? Text(now.Select((r, k) => k == place ? aim[k] : r)) : value);
                }
                break;
        }
    }

    /// <summary>Whether the product still fails in the same way on this path. It is then the path to go on from.</summary>
    private async Task<bool> FailsAsync(IReadOnlyList<PathStep> path, CancellationToken ct)
    {
        if (_ended != null || Allowed(path) is not { } allowed) return false;
        var key = string.Join('\n', allowed.Select(s => $"{s.Action.Machine}.{s} {s.Code}"));
        if (allowed.SequenceEqual(_path) || _passed.Contains(key)) return false;
        if (_attempts >= limit)
        {
            _ended = $"the limit of {limit} attempts ended the search";
            return false;
        }
        _attempts++;
        var again = await replay(allowed, ct);
        // Nothing is known of this path, and nothing more can be learnt from a driver that has ended.
        if (again.Outcome == Outcome.Error) _ended = $"the driver failed during the search ({again.Message})";
        if (again.Failure != _failure)
        {
            _passed.Add(key);
            return false;
        }
        // It may have failed before its end: what comes after that has no part in it.
        _path = [.. allowed.Take(again.Sent)];
        return true;
    }

    /// <summary>
    /// The path as far as the model allows it: a step on the way that it no longer allows, or no longer forbids for the same
    /// reason, goes too (without its start, nothing can be stopped). Null when that would be the last one, which has to stay what it is.
    /// </summary>
    private List<PathStep>? Allowed(IReadOnlyList<PathStep> path)
    {
        var world = model.Initial;
        var allowed = new List<PathStep>();
        for (var i = 0; i < path.Count; i++)
        {
            var s = path[i];
            var last = allowed.LastOrDefault(a => a.Expect == Expected.Done);
            var fits = PathStep.Forbids(model, world, s.Action, s.Instance, s.Actor, s.Args) == s.Forbidden && !BrowserSteps.IsOutOfPlace(s.Action, s.Instance, last?.Action, last?.Instance);
            if (fits && s.Expect == Expected.Done)
            {
                var next = Semantics.Apply(model, world, s.Bound(model).Action, s.Instance);
                if (next == null || Semantics.Unfit(model, next) != null) fits = false;
                else world = next;
            }
            if (fits) allowed.Add(s);
            else if (i == path.Count - 1) return null;
        }
        return allowed;
    }
}
