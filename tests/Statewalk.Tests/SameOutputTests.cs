using Statewalk.Engine;
using Statewalk.Model;
using Statewalk.Runner;

namespace Statewalk.Tests;

/// <summary>
/// The search numbers the worlds it finds and keeps what every step came to, so that nothing is worked out twice. Here is the same worked out the plain
/// way, a step at a time from the rules alone: both must find the same, in the same order, since scenarios are written in that order.
/// </summary>
public class SameOutputTests
{
    public static TheoryData<string> Named() =>
        [.. Directory.GetFiles(Models.Sample("samples"), "*.kdl", SearchOption.AllDirectories)
            .Where(f => File.ReadLines(f).Any(l => l.StartsWith("model ", StringComparison.Ordinal))).Select(f => Path.GetRelativePath(Models.RepoRoot, f)).Order(StringComparer.Ordinal), "invitation", "grid"];

    private static Model.Model Read(string name) => name switch
    {
        "invitation" => Models.Load(Models.Invitation),
        "grid" => Models.Load(Grid(5)),
        _ => ModelLoader.Load(Models.Sample(name)),
    };

    /// <summary>These two have more states than any search ends with, so both searches are cut off early.</summary>
    private static int LimitOf(string name) => Path.GetFileName(name) is "amounts.kdl" or "orders.kdl" ? 200 : StateSpace.DefaultLimit;

    /// <summary>A large one: 4^n worlds with n steps out of each, and a rule that reads them all.</summary>
    internal static string Grid(int n) => $$"""
        model "grid"
        actor "a" role="r"
        actor "b" role="other"
        machine "J" {
            state "A" initial=#true
            state "B"
            state "C"
            state "D"
            {{string.Join("\n    ", Enumerable.Range(0, n).Select(i => $"instance \"i{i}\""))}}
            action "go" { roles "r"; move from="A" to="B"; }
            action "on" { roles "r"; move from="B" to="C"; }
            action "up" { roles "r"; move from="C" to="D"; }
            action "back" { roles "r"; move from="D" to="A"; requires "count(J, B) <= {{n}}"; }
        }
        invariant "some" "count(J, D) <= {{n}}"
        """;

    [Theory]
    [MemberData(nameof(Named))]
    public void The_search_finds_what_a_plain_one_finds(string name)
    {
        var model = Read(name);
        var space = StateSpace.Explore(model, LimitOf(name));
        // By their text, which has nothing to do with how worlds are told apart by the search. Where the model says to stop, it is asked.
        var (states, edges, paths) = (new List<World>(), new List<(World From, Step Step, World To)>(), new Dictionary<string, int> { [model.Initial.ToString()] = 0 });
        var (queue, cutOff) = (new Queue<World>([model.Initial]), false);
        while (queue.TryDequeue(out var w))
        {
            states.Add(w);
            if (Semantics.Unfit(model, w) != null || Semantics.ReadsNone(model, w) != null || w.Facts != null && !DataSemantics.InBound(model, w.Facts)) continue;
            foreach (var step in model.Machines.SelectMany(m => m.Actions.Where(a => !a.Follows).SelectMany(model.Bindings).SelectMany(a => m.Instances.Select(i => new Step(a, i.Name))))
                         .Where(s => Semantics.ActorsFor(model, s.Action).Any() && Semantics.Enabled(model, w, s.Action, s.Instance)))
            {
                var to = Semantics.Apply(model, w, step.Action, step.Instance)!;
                edges.Add((w, step, to));
                if (paths.ContainsKey(to.ToString())) continue;
                if (paths.Count >= LimitOf(name)) cutOff = true;
                else
                {
                    paths[to.ToString()] = paths[w.ToString()] + 1;
                    queue.Enqueue(to);
                }
            }
        }
        Assert.Equal(cutOff, space.Truncated);
        Assert.Equal(states.Select(w => w.ToString()), space.States.Select(w => w.ToString()));
        Assert.Equal(edges.Select(e => $"{e.From} {e.Step} {e.To}"), space.Edges.Select(e => $"{e.From} {e.Step} {e.To}"));
        Assert.All(space.States, w => Assert.Equal(paths[w.ToString()], space.PathTo(w).Count));
        Assert.All(space.States, w => Assert.Equal(w, space.WayTo(w) is { Count: > 0 } way ? way[^1].To : model.Initial));
    }

    [Theory]
    [MemberData(nameof(Named))]
    public void The_coverage_targets_are_those_of_every_step_looked_at(string name)
    {
        var model = Read(name);
        var space = StateSpace.Explore(model, LimitOf(name));
        LocalTransition Own(Edge e) => LocalTransition.Of(model, e.Taken[0]);
        var from = space.Edges.ToLookup(e => e.From.ToString());
        var pairs = space.Edges.SelectMany(first => from[first.To.ToString()].Select(second => (Own(first), Own(second)))).Distinct().ToList();
        var transitions = space.Edges.SelectMany(e => e.Taken.Select(t => LocalTransition.Of(model, t))).Distinct().ToList();
        var refusals = space.States.SelectMany(w => Forbidden(model, w)).ToList();

        Assert.Equal(transitions, space.LocalTransitions());
        Assert.Equal(pairs, space.Pairs().Select(p => (Own(p.First), Own(p.Second))));
        Assert.Equal(refusals.Select(p => p.ToString()), space.States.SelectMany(w => Refusals.In(model, w).Concat(Refusals.WaitsIn(model, w))).Select(p => p.ToString()));
        Assert.Equal(refusals.Where(p => !p.Waits).DistinctBy(p => p.Key).Select(p => p.ToString()), Coverage.RefusalProbes(space).Select(p => p.ToString()));
        Assert.Equal(refusals.Where(p => p.Waits).DistinctBy(p => p.Key).Select(p => p.ToString()), Coverage.WaitProbes(space).Select(p => p.ToString()));
        var targets = Coverage.Targets(space);
        Assert.Equal((transitions.Count, pairs.Count, refusals.Where(p => !p.Waits).DistinctBy(p => p.Key).Count()), (targets.Transitions.Count, targets.Pairs.Count, targets.Refusals.Count));
    }

    /// <summary>The attempts worth making in a world as <see cref="Refusals.In"/> has them: the refusals, then the waits, each in declaration order.</summary>
    private static List<Probe> Forbidden(Model.Model model, World world)
    {
        var probes = new List<Probe>();
        foreach (var m in model.Machines)
        foreach (var declared in m.Actions.Where(a => !a.Environment && !a.Follows))
        foreach (var a in model.Bindings(declared))
        {
            var allowed = Semantics.ActorsFor(model, a).FirstOrDefault();
            var others = model.Actors.Where(x => !a.AllowsRole(x.Role) && (a.BoundActor ?? x.Name) == x.Name).DistinctBy(x => x.Role).ToList();
            var there = m.Instances.Where(i => m.State(world[model.IndexOf(i.Name)]).Unborn == a.Creates).Select(i => i.Name);
            foreach (var i in a.Creates ? there.Where(i => Semantics.MoveIn(model, world, a, i) != null).Take(1) : there)
            {
                var state = world[model.IndexOf(i)];
                if (Semantics.Enabled(model, world, a, i))
                {
                    if (model.Bindings(declared).First(b => b.BoundActor == a.BoundActor && Semantics.Enabled(model, world, b, i)) == a)
                        probes.AddRange(others.Select(x => new Probe(new Step(a, i, x.Name), "role", state, x.Role)));
                    continue;
                }
                if (allowed == null) continue;
                var reason = Semantics.MoveIn(model, world, a, i) == null ? "state" : a.RequiresWaits ? Probe.Wait : "guard";
                if (reason == "guard" && a.RequiresIsBound || reason == "state" && a != model.Bindings(declared)[0] && a.Cases.Count == 0) continue;
                probes.Add(new Probe(new Step(a, i, allowed.Name), reason, state, allowed.Role));
            }
        }
        return [.. probes.Where(p => !p.Waits).Select(p => p.In(model, world)), .. probes.Where(p => p.Waits)];
    }

    /// <summary>A ring has as many pairs as transitions, of which there are too many here for a table of all pairs there could be.</summary>
    [Fact]
    public void The_pairs_of_a_model_with_thousands_of_transitions_are_found()
    {
        const int n = 5000;
        var space = StateSpace.Explore(Models.Load($$"""
            model "ring"
            actor "a" role="r"
            machine "J" {
                {{string.Join("\n    ", Enumerable.Range(0, n).Select(i => $"state \"S{i}\"{(i == 0 ? " initial=#true" : "")}"))}}
                instance "i"
                action "go" {
                    roles "r"
                    {{string.Join("\n        ", Enumerable.Range(0, n).Select(i => $"move from=\"S{i}\" to=\"S{(i + 1) % n}\""))}}
                }
            }
            """));
        Assert.Equal(n, space.LocalTransitions().Count);
        Assert.Equal(Enumerable.Range(0, n).Select(i => ($"S{i}", $"S{(i + 2) % n}")), space.Pairs().Select(p => (p.First.From[0], p.Second.To[0])));
    }

    [Fact]
    public void Worlds_that_differ_in_who_is_where_are_told_apart_and_equal_ones_are_not()
    {
        var one = new World(["A", "B", "A"]);
        Assert.NotEqual(one.GetHashCode(), new World(["B", "A", "A"]).GetHashCode());
        Assert.Equal(new World(["A", "B", "B"]), one.With(2, "B"));
        Assert.Equal(new World(["A", "B", "B"]).GetHashCode(), one.With(2, "B").GetHashCode());
        Assert.Equal(one, one.With(2, "B").With(2, "A"));
        Assert.NotEqual(one, one.With(new DataValues([1L])));
    }
}
