using Statewalk.Engine;
using Statewalk.Model;

namespace Statewalk.Scenarios;

public abstract record ScenarioStep(int Line, string Text);

/// <summary><c>Given &lt;instance&gt; is &lt;State&gt;</c>: reach that state by the model's shortest path (like Navigate).</summary>
public sealed record GivenStep(int Line, string Text, string Instance, string State, string? Actor) : ScenarioStep(Line, Text);

/// <summary><c>Navigate &lt;instance&gt; to &lt;State&gt; [as &lt;actor&gt;]</c>.</summary>
public sealed record NavigateStep(int Line, string Text, string Instance, string State, string? Actor) : ScenarioStep(Line, Text);

/// <summary><c>Do &lt;action&gt; on &lt;instance&gt; as &lt;actor&gt; [with k=v, k=v]</c>.</summary>
public sealed record DoStep(int Line, string Text, string Action, string Instance, string Actor, IReadOnlyDictionary<string, string> Args) : ScenarioStep(Line, Text);

/// <summary><c>Expect &lt;instance&gt; is &lt;State&gt;</c>.</summary>
public sealed record ExpectStateStep(int Line, string Text, string Instance, string State) : ScenarioStep(Line, Text);

/// <summary><c>Expect refused [code]</c>: the Do before it must be refused, changing nothing.</summary>
public sealed record ExpectRefusedStep(int Line, string Text, string? Code) : ScenarioStep(Line, Text);

/// <summary><c>Expect waiting</c>: the Do before it must wait, changing nothing. It is a scenario's last line: the call stays open.</summary>
public sealed record ExpectWaitingStep(int Line, string Text) : ScenarioStep(Line, Text);

public sealed record Scenario(string Name, string File, int Line, IReadOnlyList<ScenarioStep> Steps);

public sealed record ScenarioFile(string Path, string? Feature, IReadOnlyList<Scenario> Scenarios);

public sealed class ScenarioException(IReadOnlyList<string> problems) : Exception(string.Join(Environment.NewLine, problems))
{
    public IReadOnlyList<string> Problems { get; } = problems;
}

/// <summary>Reads the Gherkin-like scenario text. One step per line; <c>#</c> starts a comment.</summary>
public static class ScenarioParser
{
    public static ScenarioFile Load(string path) => Parse(System.IO.File.ReadAllText(path), path);

    public static ScenarioFile Parse(string text, string file = "<scenarios>")
    {
        var problems = new List<string>();
        string? feature = null;
        var scenarios = new List<Scenario>();
        string? name = null;
        var nameLine = 0;
        var steps = new List<ScenarioStep>();
        var lines = text.Replace("\r", "").Split('\n');

        void Close()
        {
            if (name != null) scenarios.Add(new Scenario(name, file, nameLine, steps.ToList()));
            steps.Clear();
        }

        for (var n = 0; n < lines.Length; n++)
        {
            var lineNo = n + 1;
            var raw = lines[n];
            var hash = raw.IndexOf('#');
            var line = (hash >= 0 ? raw[..hash] : raw).Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("Feature:", StringComparison.Ordinal))
            {
                feature = line["Feature:".Length..].Trim();
                continue;
            }
            if (line.StartsWith("Scenario:", StringComparison.Ordinal))
            {
                Close();
                name = line["Scenario:".Length..].Trim();
                nameLine = lineNo;
                continue;
            }
            if (name == null)
            {
                problems.Add($"{file}:{lineNo}: a step before any 'Scenario:' line");
                continue;
            }
            var step = ParseStep(line, lineNo);
            if (step == null) problems.Add($"{file}:{lineNo}: '{line}' is not a step (Given, Navigate, Do, Expect)");
            else steps.Add(step);
        }
        Close();
        if (problems.Count > 0) throw new ScenarioException(problems);
        return new ScenarioFile(file, feature, scenarios);
    }

    private static ScenarioStep? ParseStep(string line, int lineNo)
    {
        var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string? ActorAfter(int i) => words.Length == i + 2 && words[i] == "as" ? words[i + 1] : null;
        switch (words[0])
        {
            case "Given" when words.Length >= 4 && words[2] == "is" && (words.Length == 4 || ActorAfter(4) != null):
                return new GivenStep(lineNo, line, words[1], words[3], ActorAfter(4));
            case "Navigate" when words.Length >= 4 && words[2] == "to" && (words.Length == 4 || ActorAfter(4) != null):
                return new NavigateStep(lineNo, line, words[1], words[3], ActorAfter(4));
            case "Do" when words.Length >= 6 && words[2] == "on" && words[4] == "as":
                var args = new Dictionary<string, string>(StringComparer.Ordinal);
                if (words.Length > 6)
                {
                    if (words[6] != "with") return null;
                    var rest = string.Join(' ', words.Skip(7));
                    foreach (var pair in rest.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        var eq = pair.IndexOf('=');
                        if (eq <= 0) return null;
                        args[pair[..eq].Trim()] = pair[(eq + 1)..].Trim();
                    }
                }
                return new DoStep(lineNo, line, words[1], words[3], words[5], args);
            case "Expect" when words.Length == 4 && words[2] == "is":
                return new ExpectStateStep(lineNo, line, words[1], words[3]);
            case "Expect" when words.Length is 2 or 3 && words[1] == "refused":
                return new ExpectRefusedStep(lineNo, line, words.Length == 3 ? words[2] : null);
            case "Expect" when words.Length == 2 && words[1] == "waiting":
                return new ExpectWaitingStep(lineNo, line);
            default:
                return null;
        }
    }

    /// <summary>
    /// Checks a scenario against the model before anything runs: every name exists, every Expect agrees
    /// with the model, a Do the model forbids (including one whose parameter is outside its domain) is
    /// followed by Expect refused, one it lets wait by Expect waiting, and one it allows by neither.
    /// </summary>
    public static IReadOnlyList<string> Validate(Model.Model model, Scenario s)
    {
        var problems = new List<string>();
        var world = model.Initial;
        (ActionDef Action, string Instance)? last = null;
        void P(ScenarioStep st, string m) => problems.Add($"{s.File}:{st.Line}: {m}");
        for (var k = 0; k < s.Steps.Count; k++)
        {
            var step = s.Steps[k];
            switch (step)
            {
                case GivenStep or NavigateStep:
                    var (inst, state, actor) = step is GivenStep g ? (g.Instance, g.State, g.Actor) : ((NavigateStep)step).Deconstruct3();
                    if (!CheckInstanceState(model, inst, state, msg => P(step, msg))) return problems;
                    if (actor != null && model.Actor(actor) == null)
                    {
                        P(step, $"unknown actor '{actor}'");
                        return problems;
                    }
                    var path = Planner.To(model, world, inst, state, actor);
                    if (path == null)
                    {
                        P(step, $"the model has no path from here to {inst} {state}{(actor == null ? "" : $" for {actor}")}");
                        return problems;
                    }
                    foreach (var p in path) (world, last) = (Semantics.Apply(model, world, p.Action, p.Instance)!, (p.Action, p.Instance));
                    break;
                case DoStep d:
                    var i = model.IndexOf(d.Instance);
                    if (i < 0)
                    {
                        P(step, $"unknown instance '{d.Instance}'");
                        return problems;
                    }
                    var action = model.Machine(model.Instances[i].Machine).ActionNamed(d.Action);
                    if (action == null)
                    {
                        P(step, $"machine '{model.Instances[i].Machine}' has no action '{d.Action}'");
                        return problems;
                    }
                    if (action.Follows)
                    {
                        P(step, $"nobody performs '{d.Action}': it follows by itself (follows=#true) once its guard holds; expect the state it leads to after the step that brings it about");
                        return problems;
                    }
                    if (model.Actor(d.Actor) == null)
                    {
                        P(step, $"unknown actor '{d.Actor}'");
                        return problems;
                    }
                    if (action.Browser != null && k + 1 < s.Steps.Count && s.Steps[k + 1] is ExpectRefusedStep or ExpectWaitingStep)
                    {
                        P(step, $"'{d.Action}' is a browser step, which nobody refuses or has wait: where the model does not declare it, it is not tried");
                        return problems;
                    }
                    if (BrowserSteps.IsOutOfPlace(action, d.Instance, last?.Action, last?.Instance))
                    {
                        P(step, $"'{d.Action}' goes back to {action.Browser!.Of} and sends it again, so it comes right after {action.Browser.Of} on {d.Instance}");
                        return problems;
                    }
                    foreach (var key in d.Args.Keys.Where(key => action.Params.All(p => p.Name != key)))
                        P(step, $"action '{action.Name}' has no param '{key}'");
                    var reason = Refusals.ReasonFor(model, world, new Step(action, d.Instance, d.Actor), d.Args);
                    var allowed = reason == null;
                    var waitingNext = k + 1 < s.Steps.Count && s.Steps[k + 1] is ExpectWaitingStep;
                    if (reason == Probe.Wait != waitingNext)
                    {
                        P(step, waitingNext
                            ? $"the model does not let {d.Action} on {d.Instance} as {d.Actor} wait here ({world.Describe(model)}), but the next line expects it to"
                            : $"the model lets {d.Action} on {d.Instance} as {d.Actor} wait here ({world.Describe(model)}); follow it with 'Expect waiting'");
                        break;
                    }
                    if (waitingNext) break;
                    var refusedNext = k + 1 < s.Steps.Count && s.Steps[k + 1] is ExpectRefusedStep;
                    if (allowed && refusedNext) P(step, $"the model allows {d.Action} on {d.Instance} as {d.Actor} here ({world.Describe(model)}), but the next line expects a refusal");
                    if (!allowed && action.Browser != null) P(step, $"the model does not declare {d.Action} for {d.Instance} here ({world.Describe(model)})");
                    else if (!allowed && !refusedNext) P(step, $"the model forbids {d.Action} on {d.Instance} as {d.Actor} here ({world.Describe(model)}); follow it with 'Expect refused'");
                    if (allowed) (world, last) = (Semantics.Apply(model, world, model.Bind(action, d.Args, d.Actor)!, d.Instance)!, (action, d.Instance));
                    break;
                case ExpectStateStep e:
                    if (!CheckInstanceState(model, e.Instance, e.State, msg => P(step, msg))) return problems;
                    var actual = world[model.IndexOf(e.Instance)];
                    if (actual != e.State) P(step, $"the model has {e.Instance} in {actual} here, not {e.State}");
                    break;
                case ExpectRefusedStep when k == 0 || s.Steps[k - 1] is not DoStep:
                    P(step, "'Expect refused' must follow a 'Do' line");
                    break;
                case ExpectWaitingStep when k == 0 || s.Steps[k - 1] is not DoStep:
                    P(step, "'Expect waiting' must follow a 'Do' line");
                    break;
                case ExpectWaitingStep when k + 1 < s.Steps.Count:
                    P(s.Steps[k + 1], "nothing can follow 'Expect waiting': the call it leaves open would still act on what comes after");
                    return problems;
            }
        }
        return problems;
    }

    private static (string, string, string?) Deconstruct3(this NavigateStep n) => (n.Instance, n.State, n.Actor);

    private static bool CheckInstanceState(Model.Model model, string instance, string state, Action<string> problem)
    {
        var i = model.IndexOf(instance);
        if (i < 0)
        {
            problem($"unknown instance '{instance}'");
            return false;
        }
        if (!model.MachineOf(instance).HasState(state))
        {
            problem($"machine '{model.Instances[i].Machine}' has no state '{state}'");
            return false;
        }
        return true;
    }
}
