using System.Globalization;
using Statewalk.Engine;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;

namespace Statewalk.Spaces;

/// <summary>SplitMix64: the same numbers on every system and in every .NET, so that a seed finds the same walk again.</summary>
internal sealed class Dice(ulong state)
{
    private ulong _state = state;

    public ulong Next()
    {
        var z = _state += 0x9E3779B97F4A7C15;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
        return z ^ (z >> 31);
    }

    public int Below(int n) => (int)(Next() % (ulong)n);

    public long Between(long least, long most) => (long)((Int128)least + (Int128)(Next() % (UInt128)((Int128)most - least + 1)));

    public T Of<T>(IReadOnlyList<T> all) => all[Below(all.Count)];

    public List<T> Shuffled<T>(IEnumerable<T> all)
    {
        var list = all.ToList();
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = Below(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
        return list;
    }
}

/// <summary>A rule of the model that broke on a walk, past whatever the exploration saw.</summary>
public sealed record WalkedViolation(int Walk, string Rule, IReadOnlyList<string> Path);

/// <summary>
/// Random walks through a model, each a scenario of its own that depends on the seed and its number and nothing else. The model alone
/// says where a walk goes. It asks for no list of all steps, so a parameter may have any number of values.
/// </summary>
public sealed class Walks(Model.Model model, ulong seed, int steps)
{
    /// <summary>One attempt in this many is one the model forbids.</summary>
    private const int Forbidden = 5;

    private readonly IReadOnlyList<ActionDef> _actions = [.. model.Actions.Where(a => !a.Follows && Semantics.ActorsFor(model, a).Any())];

    /// <summary>The rules that broke in the model on the walks made so far, each once.</summary>
    public List<WalkedViolation> Violations { get; } = [];

    /// <param name="number">From 1.</param>
    public Scenario Walk(int number, string file)
    {
        var dice = new Dice(new Dice(seed).Next() ^ (ulong)number * 0xD6E8FEB86659FD93);
        var walk = new ScenarioWalk(model);
        var attempts = new List<Attempt>();
        while (attempts.Count < steps)
        {
            if (dice.Below(Forbidden) == 0 && Refused(dice, walk.World) is { } no)
            {
                attempts.Add(no);
                continue;
            }
            if (Allowed(dice, walk.World) is not { } next) break;
            attempts.Add(next);
            walk.Take(next.Step, next.Args, null);
            var broken = Semantics.Unfit(model, walk.World)?.Rule
                ?? Semantics.Broken(model, walk.World, model.HasData && !model.Decides ? walk.Data : null).FirstOrDefault()?.Name;
            if (broken == null) continue;
            if (Violations.All(v => v.Rule != broken)) Violations.Add(new WalkedViolation(number, broken, [.. attempts.Where(a => a.Expect == Expected.Done).Select(a => a.Step.ToString())]));
            break;
        }
        // A model with no step at all still has a state to look at.
        return attempts.Count == 0 ? new Scenario($"walk {number}", file, 1, []) : ScenarioText.Of($"walk {number}", attempts, model, file);
    }

    private Attempt? Allowed(Dice dice, World w)
    {
        foreach (var a in dice.Shuffled(_actions))
        foreach (var i in dice.Shuffled(model.Machine(a.Machine).Instances))
            // A few values each: most guards let some through, and which ones is not known without trying.
            for (var k = 0; k < (a.Params.Count == 0 ? 1 : 4); k++)
            {
                var args = Values(dice, a);
                var actor = dice.Of([.. model.Actors.Where(x => a.AllowsRole(x.Role))]).Name;
                if (model.Bind(a, args, actor) is { } bound && Semantics.Enabled(model, w, bound, i.Name)) return new Attempt(new Step(bound, i.Name, actor), args, Expected.Done);
            }
        return null;
    }

    /// <summary>An attempt the model forbids and a product can be asked for: the same ones as <see cref="Refusals.In"/>, with any values.</summary>
    private Attempt? Refused(Dice dice, World w)
    {
        for (var k = 0; k < 20; k++)
        {
            var a = dice.Of(_actions);
            if (a.Environment) continue;
            var machine = model.Machine(a.Machine);
            var instance = a.Creates ? machine.Instances.FirstOrDefault(i => machine.Unborn(w[model.IndexOf(i.Name)])) : dice.Of(machine.Instances);
            if (instance == null || !a.Creates && machine.Unborn(w[model.IndexOf(instance.Name)])) continue;
            var args = Values(dice, a);
            var actor = dice.Of(model.Actors);
            var step = new Step(a, instance.Name, actor.Name);
            var reason = Refusals.ReasonFor(model, w, step, args);
            // One reason at a time: which of two a product names first is its own matter.
            if (reason is "state" or "guard" && !a.AllowsRole(actor.Role)) continue;
            if (reason is null or Probe.Wait or "param" || a.Creates && reason == "state" || reason == "guard" && a.RequiresIsBound || reason == "role" && a.NoRoute.Contains(actor.Role)) continue;
            return new Attempt(step, args, Expected.Refused);
        }
        return null;
    }

    private static Dictionary<string, string> Values(Dice dice, ActionDef a) => a.Params.ToDictionary(p => p.Name, p => Value(dice, p), StringComparer.Ordinal);

    private static string Value(Dice dice, ParamDef p)
    {
        var known = Params.Variants(p).Where(v => v.InDomain).Select(v => v.Value).ToList();
        if (dice.Below(2) == 0 && known.Count > 0) return dice.Of(known);
        switch (p.Type)
        {
            case "int" or "minutes" when p.Min != null || p.Max != null:
                return dice.Between(p.Min ?? p.Max!.Value - 1000, p.Max ?? p.Min!.Value + 1000).ToString(CultureInfo.InvariantCulture);
            case "string":
                var least = p.MinLength ?? 1;
                return new string([.. Enumerable.Range(0, (int)dice.Between(least, Math.Max(least, Math.Min(p.MaxLength ?? 20, least + 40)))).Select(_ => (char)('a' + dice.Below(26)))]);
            default:
                return known.Count > 0 ? dice.Of(known) : p.Default!;
        }
    }
}
