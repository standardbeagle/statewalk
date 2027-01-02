using System.Text.Json;
using System.Text.Json.Nodes;
using Statewalk.Driver;
using Statewalk.Engine;
using Statewalk.Gen;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;

namespace Statewalk.Export;

/// <summary>
/// Writes scenarios with what has to be seen after every step, so that a player without an engine can run them inside a
/// component's test: it sends the requests and compares, and decides nothing. What it cannot judge is in <c>notChecked</c>
/// with the reason. The steps and what they lead to come from <see cref="ScenarioWalk"/>, which the runner follows too.
/// </summary>
/// <param name="joined">
/// Whether a scenario may go on from where the one before it ended, for scenarios that <c>gen</c> made: they exist for their
/// transitions, pairs and values, so what an earlier one showed may be left out. One somebody wrote is always played whole.
/// </param>
public sealed class PlayerPlan(Model.Model model, bool joined)
{
    public const string Schema = "statewalk.plan/1";

    /// <summary>How many states of the model are looked through for a way from one scenario to the next.</summary>
    private const int SearchLimit = 5_000;

    /// <summary>The largest whole number JavaScript holds exactly.</summary>
    private const long SafeInteger = (1L << 53) - 1;

    /// <summary>A step a player sends, and where the model is after it.</summary>
    private sealed record Sent(Step Step, IReadOnlyDictionary<string, string> Args, DataNode After);

    /// <summary>
    /// What a step shows: its transitions and values, all its values together, and its pair with the step before. A step that ends in a
    /// state which looks like another one shows it only with the steps after it, up to one that ends where nothing looks alike.
    /// </summary>
    private sealed record Shown(IReadOnlyList<string> Own, string? Pair);

    private sealed record Played(string Name, string Feature, IReadOnlyList<Sent> Steps, IReadOnlyList<Shown> Shows)
    {
        /// <summary>How many steps may be left out, counted from the start: all that they show, the pair with the next one too, was shown before.</summary>
        public int Skippable { get; set; }

        public DataNode At(int step, DataNode start) => step == 0 ? start : Steps[step - 1].After;
    }

    private readonly List<JsonNode> _requests = [];
    private readonly Dictionary<string, int> _requestAt = new(StringComparer.Ordinal);
    private readonly List<JsonNode> _looks = [];
    private readonly Dictionary<string, int> _lookAt = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, string> _open = new(StringComparer.Ordinal);
    private readonly SortedSet<string> _unjudged = new(StringComparer.Ordinal);
    private readonly Dictionary<DataNode, IReadOnlyList<Sent>> _next = [];

    private DataNode Start => new(model.Initial, Blank(model.InitialData));

    /// <param name="notCombined">What the scenarios leave out of the combined values, where <c>gen</c> made them.</param>
    public JsonObject Write(IReadOnlyList<ScenarioFile> files, NotCombined? notCombined = null)
    {
        var playable = new List<Played>();
        var left = new List<(string Name, string Feature, string Why)>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        foreach (var s in file.Scenarios)
        {
            var feature = Path.GetFileName(file.Path);
            var name = names.Add(s.Name) ? s.Name : Enumerable.Range(1, int.MaxValue).Select(n => $"{s.Name} ({feature}{(n == 1 ? "" : $" {n}")})").First(names.Add);
            if (Follow(s, name, feature, out var why) is { } played) playable.Add(played);
            else left.Add((name, feature, why!));
        }
        var features = playable.Select(p => p.Feature).ToHashSet(StringComparer.Ordinal);
        var start = Look(Start);
        var scenarios = new JsonArray([.. InOrder(playable)]);
        var notChecked = new JsonArray();
        void Not(string what, string why) => notChecked.Add(new JsonObject { ["what"] = what, ["why"] = why });
        foreach (var group in left.GroupBy(l => (l.Feature, l.Why)))
        {
            var o = new JsonObject { ["what"] = $"{group.Count()} scenario{(group.Count() == 1 ? "" : "s")} of {group.Key.Feature}", ["why"] = group.Key.Why, ["count"] = group.Count() };
            // refusals.feature can hold tens of thousands: a file left out as a whole says enough by its name.
            if (features.Contains(group.Key.Feature)) o["scenarios"] = new JsonArray([.. group.Select(l => (JsonNode)l.Name)]);
            notChecked.Add(o);
        }
        if (notCombined is { PairsNotReached: > 0 }) Not($"{notCombined.PairsNotReached} pairs of parameter values", "gen made no scenario for them within its budget of combinations");
        Not("refusals and roles", "the player sends only steps the model allows, so nothing says what the product does with one it forbids, for its state, its values or the role that asks");
        if (model.Levels.Count > 0) Not($"the levels {string.Join(", ", model.Levels)}", "a component test runs none of them and counts as coverage of none; run the model with --binders");
        foreach (var (field, why) in _open) Not(field, why);
        foreach (var rule in _unjudged) Not($"the rule {rule}", "it reads a value the plan cannot know");
        return new JsonObject
        {
            ["schema"] = Schema, ["statewalk"] = Program.Version, ["model"] = model.Name, ["fixture"] = model.Fixture,
            ["machines"] = new JsonObject(model.Machines.Select(m => KeyValuePair.Create(m.Name, (JsonNode?)new JsonObject
            {
                ["view"] = m.IsView,
                ["fields"] = new JsonObject(m.Fields.Select(f => KeyValuePair.Create(f.Name, (JsonNode?)f.Type))),
            }))),
            ["instances"] = new JsonArray([.. model.Instances.Select(i => (JsonNode)new JsonObject { ["machine"] = i.Machine, ["instance"] = i.Name })]),
            ["requests"] = new JsonArray([.. _requests]),
            ["looks"] = new JsonArray([.. _looks]),
            ["start"] = start,
            ["scenarios"] = scenarios,
            ["notChecked"] = notChecked,
        };
    }

    private Played? Follow(Scenario s, string name, string feature, out string? why)
    {
        why = s.Steps.Any(x => x is ExpectRefusedStep) ? "a step has to be refused, and the player sends only steps the model allows"
            : s.Steps.Any(x => x is ExpectWaitingStep) ? "a step has to wait, and the player cannot tell a call that waits"
            : s.Steps.Any(x => x is DoStep d && model.MachineOf(d.Instance).ActionNamed(d.Action)?.Browser != null) ? "a browser step needs a browser, and a component's test has none" : null;
        if (why != null) return null;
        var walk = new ScenarioWalk(model);
        walk.GoOnFrom(Blank(walk.Data));
        var steps = new List<Sent>();
        var shows = new List<Shown>();
        var alike = new List<bool>();
        LocalTransition? last = null;
        if (Breaks(walk.World, walk.Data) is { } atOnce) why = atOnce;
        for (var k = 0; k < s.Steps.Count && why == null; k++)
        {
            foreach (var a in walk.AttemptsOf(s.Steps[k], k + 1 < s.Steps.Count ? s.Steps[k + 1] : null)!)
            {
                var transitions = LocalTransition.All(model, walk.World, a.Step);
                shows.Add(new Shown([.. transitions.Select(t => t.ToString()), .. a.Step.Action.Params.Select(p => Coverage.ParamKey(a.Step.Action, p, Params.TextOf(a.Step.Action, p, a.Args))), .. a.Step.Action.Params.Count > 1 ? [PathStep.Of(model, walk.World, a.Step, a.Args, Expected.Done).ToString()] : Array.Empty<string>()],
                    last == null ? null : $"{last}, then {transitions[0]}"));
                last = transitions[0];
                alike.Add(LooksLikeAnother(a.Step, walk));
                walk.Take(a.Step, a.Args, null);
                walk.GoOnFrom(Blank(walk.Data));
                steps.Add(new Sent(a.Step, a.Args, new DataNode(walk.World, walk.Data)));
                if (Breaks(walk.World, walk.Data) is not { } broken) continue;
                why = broken;
                break;
            }
        }
        return why == null ? new Played(name, feature, steps, [.. shows.Select((s, k) => Until(s, k))]) : null;

        Shown Until(Shown s, int k)
        {
            var end = k;
            while (end < steps.Count - 1 && alike[end]) end++;
            if (end == k) return s;
            var after = $", seen by {string.Join(", ", shows.Skip(k + 1).Take(end - k).Select(x => x.Own[0]))}";
            return new Shown([.. s.Own.Select(o => o + after)], s.Pair == null ? null : s.Pair + after);
        }
    }

    /// <summary>A rule the model itself breaks: the runner would report it of a product that does just what the model says.</summary>
    private string? Breaks(World world, DataValues data)
    {
        foreach (var inv in model.Invariants)
        {
            if (Semantics.BrokenFor(model, inv, world, data) != null) return $"the model breaks its own rule '{inv.Name}' on the way: statewalk check says how";
            if (Semantics.HasSubject(model, inv, world) && !Semantics.Judged(model, inv, world, data)) _unjudged.Add(inv.Name);
        }
        return null;
    }

    /// <summary>Whether the state the step brought its instance to is observed as another one too.</summary>
    private bool LooksLikeAnother(Step step, ScenarioWalk before)
    {
        var after = Semantics.Apply(model, before.World, step.Action, step.Instance)!;
        return Enumerable.Range(0, model.Instances.Count).Any(i =>
        {
            // The states of a view follow from its fields, which are compared: another state would be other data.
            var machine = model.MachineOf(model.Instances[i].Name);
            if (machine.IsView || after[i] == before.World[i]) return false;
            var states = machine.States;
            var look = states.First(s => s.Name == after[i]).ObserveAs;
            return states.Count(s => s.ObserveAs == look) > 1;
        });
    }

    /// <summary>The data without what only a run can know: a value compared within a tolerance goes on from the one that was seen.</summary>
    private DataValues Blank(DataValues data)
    {
        for (var i = 0; i < model.DataSlots.Count; i++)
            if (model.DataSlots[i].Field.Tolerance > 0) data = data.With(i, Unknown.Value);
        return data;
    }

    /// <summary>
    /// The scenarios in the order they are played, each with its way from the end of the one before it where there is one. The
    /// next is always the one that takes the fewest steps from here. A scenario is entered only where the model is in the very state
    /// and data it has there, so it sees the same whether it was entered or played from its start.
    /// </summary>
    private IEnumerable<JsonNode> InOrder(List<Played> remaining)
    {
        var shown = new Dictionary<string, int>(StringComparer.Ordinal);
        var number = 0;
        DataNode? here = null;
        while (remaining.Count > 0)
        {
            var (next, at, way) = joined && here is { } from ? Nearest(from, remaining) ?? (remaining[0], 0, null) : (remaining[0], 0, null);
            remaining.Remove(next);
            var needs = way == null ? [] : next.Shows.Take(at + 1).SelectMany((s, k) => (k < at ? s.Own : []).Concat(s.Pair == null ? [] : [s.Pair])).Select(x => shown[x]).Distinct().Order().ToList();
            foreach (var s in next.Shows)
            foreach (var x in s.Pair == null ? s.Own : [.. s.Own, s.Pair]) shown.TryAdd(x, number);
            number++;
            foreach (var p in remaining)
                while (p.Skippable + 1 < p.Steps.Count && p.Shows[p.Skippable].Own.All(shown.ContainsKey) && shown.ContainsKey(p.Shows[p.Skippable + 1].Pair!)) p.Skippable++;
            here = next.At(next.Steps.Count, Start);
            var o = new JsonObject { ["name"] = next.Name, ["feature"] = next.Feature, ["steps"] = Steps(next.Steps) };
            if (way != null) o["join"] = new JsonObject { ["way"] = Steps(way), ["at"] = at, ["needs"] = new JsonArray([.. needs.Select(n => (JsonNode)n)]) };
            yield return o;
        }

        JsonArray Steps(IReadOnlyList<Sent> steps) => new([.. steps.Select(s => (JsonNode)new JsonObject { ["do"] = Request(s), ["see"] = Look(s.After) })]);
    }

    private (Played, int, IReadOnlyList<Sent>?)? Nearest(DataNode from, List<Played> remaining)
    {
        var entries = remaining.SelectMany(p => Enumerable.Range(0, p.Skippable + 1).Select(at => (Scenario: p, At: at))).ToLookup(e => e.Scenario.At(e.At, Start));
        var parents = new Dictionary<DataNode, (DataNode From, Sent By)?> { [from] = null };
        var queue = new Queue<(DataNode Node, int Far)>([(from, 0)]);
        (Played Scenario, int At, DataNode Node, int Cost)? best = null;
        var bound = SearchBound.Current;
        while (queue.TryDequeue(out var n) && (best == null || n.Far < best.Value.Cost))
        {
            bound.Check(model, parents.Count, parents.Count - queue.Count - 1);
            foreach (var (scenario, at) in entries[n.Node])
                if (n.Far + scenario.Steps.Count - at is var cost && (best == null || cost < best.Value.Cost)) best = (scenario, at, n.Node, cost);
            if (parents.Count >= SearchLimit) continue;
            foreach (var s in NextOf(n.Node))
                if (parents.TryAdd(s.After, (n.Node, s))) queue.Enqueue((s.After, n.Far + 1));
        }
        if (best is not { } found) return null;
        var way = new List<Sent>();
        for (var at = found.Node; parents[at] is { } p; at = p.From) way.Insert(0, p.By);
        return (found.Scenario, found.At, way);
    }

    private IReadOnlyList<Sent> NextOf(DataNode node)
    {
        if (_next.TryGetValue(node, out var known)) return known;
        var none = new Dictionary<string, string>();
        var next = new List<Sent>();
        foreach (var edge in Semantics.EdgesFrom(model, node.World))
        {
            var step = edge.Step with { Actor = Semantics.ActorsFor(model, edge.Step.Action).First().Name };
            var after = new DataNode(edge.To,
                Blank(DataSemantics.Apply(model, node.World, node.Data, step.Action, step.Instance, Params.Typed(step.Action, none), null)));
            if (Breaks(after.World, after.Data) == null) next.Add(new Sent(step, none, after));
        }
        return _next[node] = next;
    }

    private int Request(Sent s)
    {
        // What a step is expected to change is for a driver that has to name what it creates. A player's binding is never shown it.
        var request = ScenarioRunner.PerformRequest(model, model.Initial, s.Step, s.Args) with { Expect = null };
        var o = JsonSerializer.SerializeToNode(request, Protocol.Json)!.AsObject();
        o.Remove("id");
        return Kept(new JsonObject { ["text"] = PathStep.Of(model, model.Initial, s.Step, s.Args, Expected.Done).ToString(), ["request"] = o }, _requests, _requestAt);
    }

    /// <summary>What every instance has to look like: its state as it is observed, its data, and the fields nobody can say.</summary>
    private int Look(DataNode at)
    {
        var look = new JsonArray();
        for (var i = 0; i < model.Instances.Count; i++)
        {
            var inst = model.Instances[i];
            var machine = model.Machine(inst.Machine);
            var state = machine.State(at.World[i]);
            var fields = new JsonObject();
            var open = new JsonArray();
            // An instance that does not exist yet has no data to see.
            foreach (var f in state.Unborn ? [] : machine.Fields)
            {
                var value = at.Data[model.SlotOf(inst.Name, f.Name)];
                if (value is Unknown || value is long and (> SafeInteger or < -SafeInteger))
                {
                    open.Add(f.Name);
                    _open.TryAdd($"{machine.Name}.{f.Name}", f.Tolerance > 0 ? $"it is compared within {f.Tolerance}, going on from the value that was seen, which only a run knows"
                        : value is long ? "a value of it is larger than JavaScript holds exactly"
                        : "after some steps its value follows from what the driver reports, which only a run knows");
                }
                else fields[f.Name] = Values.ToJson(value);
            }
            var o = new JsonObject { ["state"] = state.ObserveAs, ["fields"] = fields };
            if (open.Count > 0) o["open"] = open;
            look.Add(o);
        }
        return Kept(look, _looks, _lookAt);
    }

    private static int Kept(JsonNode node, List<JsonNode> all, Dictionary<string, int> at)
    {
        var text = node.ToJsonString();
        if (at.TryGetValue(text, out var known)) return known;
        all.Add(node);
        return at[text] = all.Count - 1;
    }
}
