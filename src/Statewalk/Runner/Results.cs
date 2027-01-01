using System.Text;
using System.Xml.Linq;
using Statewalk.Driver;
using Statewalk.Engine;

namespace Statewalk.Runner;

public enum Outcome
{
    Passed,
    /// <summary>The product disagreed with the model: a defect in the product or in the model.</summary>
    Failed,
    /// <summary>Nothing about the product could be concluded: a driver fault or an invalid scenario.</summary>
    Error,
    /// <summary>The driver has no way to perform a step the scenario needs through its adapter (<c>unsupported</c>): not a pass, not a failure, not an error.</summary>
    NotChecked,
}

public sealed record Mismatch(string Instance, string Expected, string Observed);

/// <summary>
/// The driver's two readings of one instance differ: what the product shows, and what it holds inside. A finding of its own
/// (<see cref="Kind"/>), beside the scenario's verdict. <paramref name="What"/> is the instance, or the instance and the field.
/// </summary>
public sealed record Disagreement(string What, string Shown, string Inside, string After)
{
    public const string Kind = "probe-disagrees";

    public override string ToString() => $"{Kind}: {What} shows {Shown}, inside it is {Inside} ({After})";
}

public sealed record Failure(
    string Kind,
    string Message,
    string? AtStep,
    IReadOnlyList<Mismatch> Mismatches,
    IReadOnlyList<string> Path,
    IReadOnlyList<string> ShortestPath,
    string? Reproduced,
    IReadOnlyList<Artifact> Artifacts)
{
    /// <summary>The step the scenario stopped at (the one refused, unsupported, mismatched or accepted), when there is one.</summary>
    public FailingStep? Action { get; init; }

    /// <summary>The path made smaller, which <see cref="ShortestPath"/> then says in words; null when it was not shrunk.</summary>
    public ShrunkPath? Shrunk { get; init; }
}

/// <summary>A failing step, structured: the machine and action, the instance, the actor and whether it was an attempt the model forbids.</summary>
public sealed record FailingStep(string Machine, string Action, string Instance, string? Actor, string? Role, string From, bool Forbidden);

/// <summary><paramref name="NotChecked"/>: the expected refusals the driver could not attempt (<c>unsupported</c>, <c>no-route</c>), never counted as passed.</summary>
public sealed record ScenarioResult(string Name, string File, Outcome Outcome, Failure? Failure, IReadOnlyList<string> Performed, TimeSpan Duration, IReadOnlyList<string>? NotChecked = null)
{
    /// <summary>Where the driver's reading inside the product differed from the one the verdict rests on, each difference once.</summary>
    public IReadOnlyList<Disagreement> Disagreements { get; init; } = [];

    public string Label => Outcome switch
    {
        Outcome.Passed => "PASSED",
        Outcome.Failed => "FAILED",
        Outcome.Error => "ERROR",
        _ => "NOT CHECKED",
    };

    public string JsonOutcome => Outcome switch
    {
        Outcome.Passed => "pass",
        Outcome.Failed => "fail",
        Outcome.Error => "error",
        _ => "not_checked",
    };
}

/// <summary>What a run covered against what the model holds.</summary>
public sealed class Coverage
{
    public HashSet<LocalTransition> Transitions { get; } = [];
    public HashSet<(LocalTransition, LocalTransition)> Pairs { get; } = [];
    public HashSet<string> Refusals { get; } = [];
    /// <summary>Refusal probes the driver answered <c>unsupported</c>.</summary>
    public HashSet<string> Unsupported { get; } = [];
    /// <summary>What the driver said when it answered an attempt <c>unsupported</c>, by <see cref="Binders.Obligation.Id"/>.</summary>
    public Dictionary<string, string> UnsupportedWhy { get; } = new(StringComparer.Ordinal);
    /// <summary>Attempts the product left waiting, as the model says, and that changed nothing.</summary>
    public HashSet<string> Waits { get; } = [];
    /// <summary>The same the driver answered <c>unsupported</c>.</summary>
    public HashSet<string> WaitsUnsupported { get; } = [];
    /// <summary>Allowed steps (machine.action@state) the driver answered <c>unsupported</c>: their scenarios are not checked.</summary>
    public HashSet<string> UnsupportedSteps { get; } = [];
    /// <summary>Refusal probes for roles the model declares have no route (<c>no-route</c>): never sent.</summary>
    public HashSet<string> NoRoute { get; } = [];
    /// <summary>Refusals whose code the model names and the product answered with.</summary>
    public HashSet<string> CodesChecked { get; } = [];
    /// <summary>Refusals whose code the model names but the adapter could not see (<c>uncoded</c>).</summary>
    public HashSet<string> CodesUnchecked { get; } = [];
    /// <summary>Parameter values performed or attempted, as <see cref="ParamKey"/>.</summary>
    public HashSet<string> Params { get; } = [];
    /// <summary>Browser steps performed, as <see cref="Model.BrowserSteps.KeyOf"/>.</summary>
    public HashSet<string> Browser { get; } = [];
    /// <summary>Per machine.field: how many observations compared it with the model.</summary>
    public Dictionary<string, int> DataCompared { get; } = new(StringComparer.Ordinal);
    /// <summary>Per machine.field: how many observations of an existing instance left it out.</summary>
    public Dictionary<string, int> DataNotObserved { get; } = new(StringComparer.Ordinal);

    /// <summary>Per <c>Machine.state</c> or <c>Machine.field</c> read inside the product: how often it was compared with the public reading.</summary>
    public Dictionary<string, int> InsideCompared { get; } = new(StringComparer.Ordinal);
    /// <summary>The same, for readings the public one had nothing to compare with.</summary>
    public Dictionary<string, int> InsideNotCompared { get; } = new(StringComparer.Ordinal);

    /// <summary>Obligations (<see cref="Binders.Obligation.Id"/>) performed or attempted, and then observed to agree with the model. <see cref="Transitions"/> also holds those that did not agree.</summary>
    public HashSet<string> Held { get; } = [];
    /// <summary>Obligations at which the product disagreed with the model.</summary>
    public HashSet<string> Disagreed { get; } = [];
    /// <summary>Obligations that came out as the model says as far as the driver could see, and what it could not see.</summary>
    public Dictionary<string, string> HalfSeen { get; } = new(StringComparer.Ordinal);
    /// <summary>Per invariant, the transitions after which it was judged (and held).</summary>
    public Dictionary<string, HashSet<string>> Judged { get; } = new(StringComparer.Ordinal);

    /// <summary>The adapter the run used: a move whose declared surface leaves it out counts as satisfied (<c>no_surface</c>).</summary>
    public string? Adapter { get; set; }

    /// <summary>True when the model declares the transition's move has no surface on <see cref="Adapter"/>.</summary>
    public bool NoSurface(Model.Model model, LocalTransition t) =>
        Adapter != null && model.Machine(t.Machine).ActionNamed(t.Action) is { } a &&
        !Semantics.HasSurface(a, t.From, Adapter);

    /// <summary>
    /// The transitions with no surface on <see cref="Adapter"/>: those whose move has none, and what follows only steps that have none.
    /// </summary>
    private HashSet<LocalTransition> NoSurfaces(StateSpace space, IEnumerable<LocalTransition> transitions)
    {
        var model = space.Model;
        var none = transitions.Where(t => NoSurface(model, t)).ToHashSet();
        if (Adapter == null || !model.HasFollows) return none;
        var (shown, hidden) = (new HashSet<LocalTransition>(), new HashSet<LocalTransition>());
        foreach (var e in space.Edges)
        {
            var all = LocalTransition.All(model, e.Taken);
            (none.Contains(all[0]) ? hidden : shown).UnionWith(all.Skip(1));
        }
        none.UnionWith(hidden.Except(shown));
        return none;
    }

    private bool Satisfied(HashSet<LocalTransition> none, LocalTransition t) => Transitions.Contains(t) || none.Contains(t);

    private bool Satisfied(HashSet<LocalTransition> none, (LocalTransition, LocalTransition) pair) =>
        Pairs.Contains(pair) || none.Contains(pair.Item1) || none.Contains(pair.Item2);

    private string Status(HashSet<LocalTransition> none, LocalTransition t) =>
        Transitions.Contains(t) ? "covered" : none.Contains(t) ? "no_surface" : "missing";

    public static string ParamKey(Model.ActionDef a, Model.ParamDef p, string value) => $"{a.Machine}.{a.Name} {p.Name}={value}";

    /// <summary>The parameter values generation varies (<see cref="Model.Params.Variants"/>): each is a coverage target.</summary>
    public static IReadOnlyCollection<string> ParamTargets(Model.Model model) =>
        model.Actions.SelectMany(a => a.Params.SelectMany(p => Model.Params.Variants(p).Select(v => ParamKey(a, p, v.Value)))).ToHashSet();

    public static (IReadOnlyCollection<LocalTransition> Transitions, IReadOnlyCollection<(LocalTransition, LocalTransition)> Pairs, IReadOnlyCollection<string> Refusals) Targets(StateSpace space)
    {
        var pairs = space.Pairs().Select(p => (LocalTransition.Of(space.Model, p.First), LocalTransition.Of(space.Model, p.Second))).ToHashSet();
        return (space.LocalTransitions(), pairs, RefusalProbes(space).Select(p => p.Key).ToHashSet());
    }

    /// <summary>The browser steps the model declares and a run can get to; none for a model that declares none.</summary>
    public static IReadOnlyList<string> BrowserTargets(StateSpace space) => space.Model.BrowserSteps.Any() ? Gen.BrowserPaths.Targets(space) : [];

    public string Summary(StateSpace space)
    {
        var (t, p, r) = Targets(space);
        var none = NoSurfaces(space, t);
        var pt = ParamTargets(space.Model);
        var waits = WaitProbes(space).Select(x => x.Key).ToList();
        var sb = new StringBuilder();
        var model = space.Model;
        var noSurface = t.Count(x => !Transitions.Contains(x) && none.Contains(x));
        sb.AppendLine($"coverage: transitions {t.Count(x => Satisfied(none, x))}/{t.Count}{(noSurface > 0 ? $" ({noSurface} with no surface on adapter {Adapter})" : "")}, transition pairs {p.Count(x => Satisfied(none, x))}/{p.Count}, refusals {Refusals.Count(r.Contains)}/{r.Count}" +
                      (pt.Count > 0 ? $", parameter values {Params.Count(pt.Contains)}/{pt.Count}" : "") +
                      (waits.Count > 0 ? $", waits {waits.Count(Waits.Contains)}/{waits.Count}" : "") +
                      (BrowserTargets(space) is { Count: > 0 } browser ? $", browser steps {browser.Count(Browser.Contains)}/{browser.Count}" : ""));
        var notChecked = new List<string>();
        if (Unsupported.Count > 0) notChecked.Add($"{Unsupported.Count} refusal probes the driver cannot attempt");
        if (WaitsUnsupported.Count > 0) notChecked.Add($"{WaitsUnsupported.Count} waits the driver cannot attempt");
        if (NoRoute.Count > 0) notChecked.Add($"{NoRoute.Count} refusal probes with no route (no-route)");
        if (UnsupportedSteps.Count > 0) notChecked.Add($"{UnsupportedSteps.Count} allowed steps the driver cannot perform ({string.Join(", ", UnsupportedSteps.Order(StringComparer.Ordinal))})");
        if (notChecked.Count > 0) sb.AppendLine("  not checked: " + string.Join("; ", notChecked));
        if (CodesChecked.Count + CodesUnchecked.Count > 0)
            sb.AppendLine($"  refusal codes: {CodesChecked.Count} checked, {CodesUnchecked.Count} not visible to the adapter");
        if (space.Model.HasData)
        {
            var fields = space.Model.Machines.SelectMany(m => m.Fields.Select(f => $"{m.Name}.{f.Name}")).ToList();
            sb.AppendLine("  data: " + string.Join(", ", fields.Select(f => $"{f} compared {DataCompared.GetValueOrDefault(f)}, not observed {DataNotObserved.GetValueOrDefault(f)}")));
        }
        if (InsideRead.Count > 0)
            sb.AppendLine("  read inside the product: " + string.Join(", ", InsideRead.Select(k => $"{k} compared {InsideCompared.GetValueOrDefault(k)}, not compared {InsideNotCompared.GetValueOrDefault(k)}")));
        var missing = t.Where(x => !Satisfied(none, x)).ToList();
        if (missing.Count > 0) sb.AppendLine("  transitions not covered: " + string.Join("; ", missing));
        return sb.ToString().TrimEnd();
    }

    private List<string> InsideRead => [.. InsideCompared.Keys.Union(InsideNotCompared.Keys).Order(StringComparer.Ordinal)];

    public System.Text.Json.Nodes.JsonObject ToJson(StateSpace space)
    {
        var (t, p, r) = Targets(space);
        var none = NoSurfaces(space, t);
        var pt = ParamTargets(space.Model);
        var waits = WaitProbes(space).OrderBy(x => x.Key, StringComparer.Ordinal).ToList();
        var model = space.Model;
        static System.Text.Json.Nodes.JsonArray Arr(IEnumerable<string> xs) =>
            new(xs.Order(StringComparer.Ordinal).Select(x => (System.Text.Json.Nodes.JsonNode?)x).ToArray());
        var data = new System.Text.Json.Nodes.JsonObject();
        foreach (var m in space.Model.Machines)
        foreach (var f in m.Fields)
        {
            var key = $"{m.Name}.{f.Name}";
            data[key] = new System.Text.Json.Nodes.JsonObject { ["compared"] = DataCompared.GetValueOrDefault(key), ["notObserved"] = DataNotObserved.GetValueOrDefault(key) };
        }
        var report = new System.Text.Json.Nodes.JsonObject
        {
            ["transitions"] = new System.Text.Json.Nodes.JsonObject
            {
                ["covered"] = t.Count(x => Satisfied(none, x)), ["total"] = t.Count, ["noSurface"] = t.Count(x => !Transitions.Contains(x) && none.Contains(x)),
            },
            ["pairs"] = new System.Text.Json.Nodes.JsonObject { ["covered"] = p.Count(x => Satisfied(none, x)), ["total"] = p.Count },
            ["refusals"] = new System.Text.Json.Nodes.JsonObject
            {
                ["covered"] = Refusals.Count(r.Contains), ["total"] = r.Count, ["unsupported"] = Unsupported.Count, ["noRoute"] = NoRoute.Count,
                ["codesChecked"] = CodesChecked.Count, ["codesUnchecked"] = CodesUnchecked.Count,
            },
            ["params"] = new System.Text.Json.Nodes.JsonObject { ["covered"] = Params.Count(pt.Contains), ["total"] = pt.Count },
            ["waits"] = new System.Text.Json.Nodes.JsonObject { ["covered"] = waits.Count(x => Waits.Contains(x.Key)), ["total"] = waits.Count, ["unsupported"] = WaitsUnsupported.Count },
            ["data"] = data,
            ["probes"] = new System.Text.Json.Nodes.JsonObject(InsideRead.Select(k => KeyValuePair.Create(k, (System.Text.Json.Nodes.JsonNode?)new System.Text.Json.Nodes.JsonObject
            {
                ["compared"] = InsideCompared.GetValueOrDefault(k), ["notCompared"] = InsideNotCompared.GetValueOrDefault(k),
            }))),
            ["items"] = new System.Text.Json.Nodes.JsonObject
            {
                ["transitions"] = new System.Text.Json.Nodes.JsonArray(t.OrderBy(x => x.ToString(), StringComparer.Ordinal)
                    .Select(x => (System.Text.Json.Nodes.JsonNode?)TransitionJson(x, Status(none, x))).ToArray()),
                ["pairs"] = new System.Text.Json.Nodes.JsonArray(p.OrderBy(x => x.Item1 + " | " + x.Item2, StringComparer.Ordinal)
                    .Select(x => (System.Text.Json.Nodes.JsonNode?)new System.Text.Json.Nodes.JsonObject
                    {
                        ["first"] = TransitionJson(x.Item1, null),
                        ["second"] = TransitionJson(x.Item2, null),
                        ["status"] = Pairs.Contains(x) ? "covered" : Satisfied(none, x) ? "no_surface" : "missing",
                    }).ToArray()),
                ["refusals"] = new System.Text.Json.Nodes.JsonArray(RefusalProbes(space).OrderBy(x => x.Key, StringComparer.Ordinal)
                    .Select(x => (System.Text.Json.Nodes.JsonNode?)new System.Text.Json.Nodes.JsonObject
                    {
                        ["machine"] = x.Step.Action.Machine,
                        ["action"] = x.Step.Action.Name,
                        ["instance"] = x.Step.Instance,
                        ["state"] = x.InstanceState,
                        ["role"] = x.Role,
                        ["reason"] = x.Reason,
                        ["code"] = x.ExpectedCode(),
                        ["status"] = Refusals.Contains(x.Key) ? "covered" : Unsupported.Contains(x.Key) ? "unsupported" : NoRoute.Contains(x.Key) ? "no_route" : "missing",
                        ["codeChecked"] = CodesChecked.Contains(x.Key) ? true : CodesUnchecked.Contains(x.Key) ? false : null,
                    }).ToArray()),
                ["waits"] = new System.Text.Json.Nodes.JsonArray(waits
                    .Select(x => (System.Text.Json.Nodes.JsonNode?)new System.Text.Json.Nodes.JsonObject
                    {
                        ["machine"] = x.Step.Action.Machine,
                        ["action"] = x.Step.Action.Name,
                        ["instance"] = x.Step.Instance,
                        ["state"] = x.InstanceState,
                        ["role"] = x.Role,
                        ["status"] = Waits.Contains(x.Key) ? "covered" : WaitsUnsupported.Contains(x.Key) ? "unsupported" : "missing",
                    }).ToArray()),
            },
            ["unsupportedSteps"] = Arr(UnsupportedSteps),
            ["missingTransitions"] = Arr(t.Where(x => !Satisfied(none, x)).Select(x => x.ToString())),
        };
        if (BrowserTargets(space) is { Count: > 0 } browser)
            report["browser"] = new System.Text.Json.Nodes.JsonObject
            {
                ["targets"] = browser.Count, ["covered"] = browser.Count(Browser.Contains),
                ["missing"] = new System.Text.Json.Nodes.JsonArray(browser.Where(k => !Browser.Contains(k)).Order(StringComparer.Ordinal).Select(k => (System.Text.Json.Nodes.JsonNode?)k).ToArray()),
            };
        return report;
    }

    private static System.Text.Json.Nodes.JsonObject TransitionJson(LocalTransition x, string? status)
    {
        var o = new System.Text.Json.Nodes.JsonObject { ["machine"] = x.Machine, ["action"] = x.Action, ["instance"] = x.Instance, ["from"] = x.From, ["to"] = x.To };
        if (status != null) o["status"] = status;
        return o;
    }

    /// <summary>Every refusal probe target, one per key, as the model defines it.</summary>
    public static IEnumerable<Probe> RefusalProbes(StateSpace space) =>
        Engine.Refusals.Anywhere(space, waits: false);

    /// <summary>Every attempt that has to wait somewhere, one per key, as the model defines it.</summary>
    public static IEnumerable<Probe> WaitProbes(StateSpace space) => space.Model.Actions.Any(a => a.RequiresWaits)
        ? Engine.Refusals.Anywhere(space, waits: true)
        : [];

    public string Json(StateSpace space) => ToJson(space).ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });

    /// <summary>Adds what another run part covered (a <c>--jobs</c> worker's): sets are unioned, counts summed.</summary>
    public void Add(Coverage other)
    {
        Transitions.UnionWith(other.Transitions);
        Pairs.UnionWith(other.Pairs);
        Refusals.UnionWith(other.Refusals);
        Unsupported.UnionWith(other.Unsupported);
        UnsupportedSteps.UnionWith(other.UnsupportedSteps);
        foreach (var (id, why) in other.UnsupportedWhy) UnsupportedWhy.TryAdd(id, why);
        Waits.UnionWith(other.Waits);
        WaitsUnsupported.UnionWith(other.WaitsUnsupported);
        NoRoute.UnionWith(other.NoRoute);
        CodesChecked.UnionWith(other.CodesChecked);
        CodesUnchecked.UnionWith(other.CodesUnchecked);
        Params.UnionWith(other.Params);
        Browser.UnionWith(other.Browser);
        Held.UnionWith(other.Held);
        Disagreed.UnionWith(other.Disagreed);
        foreach (var (id, unseen) in other.HalfSeen) HalfSeen.TryAdd(id, unseen);
        foreach (var (rule, after) in other.Judged)
            if (Judged.TryGetValue(rule, out var mine)) mine.UnionWith(after);
            else Judged[rule] = [.. after];
        foreach (var (k, n) in other.DataCompared) DataCompared[k] = DataCompared.GetValueOrDefault(k) + n;
        foreach (var (k, n) in other.DataNotObserved) DataNotObserved[k] = DataNotObserved.GetValueOrDefault(k) + n;
        foreach (var (k, n) in other.InsideCompared) InsideCompared[k] = InsideCompared.GetValueOrDefault(k) + n;
        foreach (var (k, n) in other.InsideNotCompared) InsideNotCompared[k] = InsideNotCompared.GetValueOrDefault(k) + n;
    }
}

public static class Reports
{
    public static string Text(ScenarioResult r)
    {
        var sb = new StringBuilder();
        var notChecked = r.NotChecked ?? [];
        sb.AppendLine($"{r.Label}  {r.Name}  ({Path.GetFileName(r.File)}, {r.Duration.TotalSeconds:0.0} s)" +
                      (notChecked.Count > 0 ? $"  [{notChecked.Count} not checked]" : ""));
        foreach (var n in notChecked) sb.AppendLine($"  not checked: {n}");
        foreach (var d in r.Disagreements) sb.AppendLine($"  {d}");
        if (r.Failure is { } f)
        {
            sb.AppendLine($"  {f.Kind}: {f.Message}");
            if (f.AtStep != null) sb.AppendLine($"  at: {f.AtStep}");
            if (f.Mismatches.Count > 0)
            {
                sb.AppendLine("  instance        expected        observed");
                foreach (var m in f.Mismatches) sb.AppendLine($"  {m.Instance,-15} {m.Expected,-15} {m.Observed}");
            }
            // An error is the driver's, not the product's: there is no defect to shorten, so it shows the path the
            // run took to the step it could not do.
            if (r.Outcome is Outcome.Error or Outcome.NotChecked)
                sb.AppendLine($"  path taken: reset{string.Concat(f.Path.Select(s => " → " + s))}");
            else
                sb.AppendLine($"  {(f.Shrunk is not { } small ? "shortest path" : small.Minimal ? $"smallest path that fails ({small.Attempts} attempts)" : "shortened path")}: reset{string.Concat(f.ShortestPath.Select(s => " → " + s))}" + (f.Reproduced == null ? "" : $"  [{f.Reproduced}]"));
            foreach (var a in f.Artifacts) sb.AppendLine($"  artifact {a.Kind}: {a.Path}{(a.Note == null ? "" : $" ({a.Note})")}");
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>The text with every character XML cannot hold written as its code: what a product says must not cost the report.</summary>
    internal static string Printable(string text)
    {
        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (i + 1 < text.Length && char.IsSurrogatePair(text[i], text[i + 1])) sb.Append(text[i]).Append(text[++i]);
            else if (System.Xml.XmlConvert.IsXmlChar(text[i])) sb.Append(text[i]);
            else sb.Append(System.Globalization.CultureInfo.InvariantCulture, $"\\u{(int)text[i]:x4}");
        }
        return sb.ToString();
    }

    public static XDocument JUnit(string suiteName, IReadOnlyList<ScenarioResult> results)
    {
        var suites = new XElement("testsuites");
        foreach (var file in results.GroupBy(r => r.File))
        {
            var suite = new XElement("testsuite",
                new XAttribute("name", $"{suiteName}/{Path.GetFileNameWithoutExtension(file.Key)}"),
                new XAttribute("tests", file.Count()),
                new XAttribute("failures", file.Count(r => r.Outcome == Outcome.Failed)),
                new XAttribute("errors", file.Count(r => r.Outcome == Outcome.Error)),
                new XAttribute("skipped", file.Count(r => r.Outcome == Outcome.NotChecked)),
                new XAttribute("time", file.Sum(r => r.Duration.TotalSeconds).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)));
            foreach (var r in file)
            {
                var tc = new XElement("testcase",
                    new XAttribute("classname", Printable($"{suiteName}.{Path.GetFileNameWithoutExtension(file.Key)}")),
                    new XAttribute("name", Printable(r.Name)),
                    new XAttribute("time", r.Duration.TotalSeconds.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)));
                if (r.Outcome == Outcome.NotChecked)
                    tc.Add(new XElement("skipped", new XAttribute("message", Printable(r.Failure?.Message ?? "not checked"))));
                else if (r.Failure is { } f)
                    tc.Add(new XElement(r.Outcome == Outcome.Failed ? "failure" : "error", new XAttribute("message", Printable(f.Message)), new XAttribute("type", f.Kind), Printable(Text(r))));
                tc.Add(new XElement("system-out", Printable(string.Join("\n", r.Performed.Concat(r.Disagreements.Select(d => d.ToString()))))));
                suite.Add(tc);
            }
            suites.Add(suite);
        }
        return new XDocument(suites);
    }
}
