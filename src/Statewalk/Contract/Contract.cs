using System.Text;
using System.Text.Json.Nodes;
using Statewalk.Model;

namespace Statewalk.Contract;

/// <summary>
/// The public contract a model states, per machine: what each state looks like to a person or a client
/// (<c>observe</c>), the data each instance carries, each action's refusal codes and parameters, the
/// accessible controls a person uses for it, and the roles that have no route to it at all. A driver author
/// or a product builder reads it; the runner checks every part of it the driver can see.
/// </summary>
public static class ContractView
{
    public const string Schema = "statewalk.contract/1";

    public static string Text(Model.Model model)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"contract: {model.Name}{(model.Fixture == null ? "" : $" (fixture {model.Fixture})")}");
        sb.AppendLine($"kind: {model.KindName}");
        if (model.Levels.Count > 0) sb.AppendLine($"levels: {string.Join(", ", model.Levels)}");
        if (model.Actors.Count > 0) sb.AppendLine($"actors: {string.Join(", ", model.Actors.Select(a => $"{a.Name} ({a.Role})"))}");
        foreach (var m in model.Machines)
        {
            sb.AppendLine();
            sb.AppendLine($"machine {m.Name} (instances {string.Join(", ", m.Instances.Select(i => i.Name))})");
            sb.AppendLine("  observable states:");
            foreach (var s in m.States)
            {
                var tags = new List<string>();
                if (s.Unborn) tags.Add("not created yet");
                if (s.Terminal) tags.Add("terminal");
                if (s.ObserveAs != s.Name) tags.Add($"observed as {s.ObserveAs}");
                sb.AppendLine($"    {s.Name}{(tags.Count == 0 ? "" : $" [{string.Join(", ", tags)}]")}: {s.Observe ?? Missing}");
            }
            if (m.Fields.Count > 0)
            {
                sb.AppendLine("  data:");
                foreach (var f in m.Fields)
                    sb.AppendLine($"    {f.Name} ({f.Type}{(f.Tolerance > 0 ? $", ±{f.Tolerance}" : "")}, initially {Values.Format(f.Initial)}): {f.Observe ?? Missing}");
            }
            var machineInvariants = model.Invariants.Where(i => i.Machine == m.Name).ToList();
            foreach (var inv in machineInvariants) sb.AppendLine($"  rule {inv.Name}: {inv.Text}");
            sb.AppendLine("  actions:");
            foreach (var a in m.Actions.Concat(m.BrowserSteps))
            {
                if (a.Browser is { } b)
                {
                    sb.AppendLine($"    {a.Name} [browser step]: {(b.Of == null ? string.Join("; ", a.Moves.Select(mv => $"in {mv.From}{(mv.Keeps.Count > 0 ? $", keeps {string.Join(", ", mv.Keeps)}" : "")}")) : b.Step == BrowserSteps.Twice ? $"{b.Of}, pressed twice before the first is answered: done once" : $"right after {b.Of}, go back and send it again: nothing changes")}");
                    continue;
                }
                var head = $"    {a.Name}";
                if (a.Roles.Count > 0) head += $" (by {string.Join(", ", a.Roles)})";
                if (a.Environment) head += " [environment]";
                if (a.Follows) head += " [follows by itself]";
                if (a.Fault) head += " [fault]";
                if (a.Fair != Fairness.None) head += $" [{FairText(a)} fairness]";
                sb.AppendLine(head + (a.Description == null ? "" : $": {a.Description}"));
                if (a.Cases.Count == 0) sb.AppendLine($"      moves: {string.Join("; ", a.Moves.Select(mv => $"{mv.From} -> {mv.To}"))}");
                foreach (var c in a.Cases)
                    sb.AppendLine($"      {CaseText(c)}");
                if (a.RequiresText != null) sb.AppendLine($"      {(a.RequiresWaits ? "waits until" : "requires")}: {a.RequiresText}");
                foreach (var p in a.Params) sb.AppendLine($"      param {p.Name}: {Domain(p)}{(p.Refusal == null ? "" : $"; outside it: refused {p.Refusal}")}");
                foreach (var op in a.DataOps.Where(o => o.When == null)) sb.AppendLine($"      data: {op}");
                foreach (var mv in a.Moves)
                    foreach (var op in mv.DataOps) sb.AppendLine($"      data on {mv.From} -> {mv.To}: {op}");
                foreach (var e in a.Effects.Where(e => e.When == null)) sb.AppendLine($"      effect: {EffectText(e)}");
                foreach (var c in a.Changes) sb.AppendLine($"      {c}");
                foreach (var mv in a.Moves)
                {
                    foreach (var e in mv.Effects) sb.AppendLine($"      effect on {mv.From} -> {mv.To}: {EffectText(e)}");
                    if (mv.Surface != null) sb.AppendLine($"      surface of {mv.From} -> {mv.To}: {string.Join(", ", mv.Surface)} only");
                }
                if (a.Clock != null) sb.AppendLine($"      clock: {ClockText(a.Clock)}");
                if (a.RefusalCodes.Count == 0 && !a.Environment && !a.Follows) sb.AppendLine($"      refusals: {Missing}");
                foreach (var r in a.RefusalCodes) sb.AppendLine($"      refusal {r.Code}: {When(r)}{(r.Text == null ? "" : $" — \"{r.Text}\"")}");
                if (a.Controls.Count == 0 && !a.Environment && !a.Follows) sb.AppendLine($"      controls: {Missing}");
                foreach (var c in a.Controls)
                    sb.AppendLine($"      control: {string.Join(" → ", c.Names.Select(n => $"\"{n}\""))}{Scope(c)}");
                if (a.NoRoute.Count > 0) sb.AppendLine($"      no route for: {string.Join(", ", a.NoRoute)}");
            }
            var noRoute = NoRoute(m);
            if (noRoute.Count > 0)
            {
                sb.AppendLine("  roles with no route:");
                foreach (var (role, actions) in noRoute) sb.AppendLine($"    {role}: {string.Join(", ", actions)}");
            }
        }
        var top = model.Invariants.Where(i => i.Machine == null).ToList();
        if (top.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("rules:");
            foreach (var inv in top) sb.AppendLine($"  {inv.Name}: {inv.Text}");
        }
        if (model.Eventually.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("in the end, once no fault happens any more:");
            foreach (var e in model.Eventually) sb.AppendLine($"  {e.Name}: {e.Text}, {(e.Within == null ? "with no bound" : $"in at most {e.Within} step{(e.Within == 1 ? "" : "s")}")}");
            if (Engine.ModelCheck.Assumed(model) is { } assumed) sb.AppendLine($"  assumed for {assumed}");
        }
        return sb.ToString();
    }

    private const string Missing = "(not stated in the model)";

    private static string CaseText(CaseDef c) =>
        $"{(c.WhenText == null ? "else" : $"case {c.WhenText}")}: {string.Join("; ", new[] { c.To == null ? null : $"to {c.To}" }.OfType<string>().Concat(c.DataOps.Where(o => o.When == null).Select(o => o.ToString())).Concat(c.Effects.Where(e => e.When == null).Select(EffectText)).Concat(c.Changes.Select(x => x.ToString())).DefaultIfEmpty("changes nothing"))}";

    private static string EffectText(Effect e) =>
        e.Instance != null ? $"{e.Instance} {e.From} -> {e.To}" : $"every other {e.Machine} in {e.From} -> {e.To}";

    private static string ClockText(ClockDef c) =>
        c.By != null ? $"advance by {c.By}" : c.To != null ? $"advance to {c.To}" : "advance as far as the driver knows the action needs";

    /// <summary>Says that the guard waits, or that the action follows; any other action keeps the shape it always had.</summary>
    private static JsonObject Marked(ActionDef a, JsonObject action)
    {
        if (a.RequiresWaits) action["waits"] = true;
        if (a.Follows) action["follows"] = true;
        if (a.Fault) action["fault"] = true;
        if (a.Fair != Fairness.None) action["fair"] = FairText(a);
        return action;
    }

    private static string FairText(ActionDef a) => a.Fair == Fairness.Strong ? "strong" : "weak";

    private static string When(RefusalDef r)
    {
        var parts = new List<string>();
        if (r.From.Count > 0) parts.Add($"from {string.Join(", ", r.From)}");
        if (r.Reason != null) parts.Add($"reason {r.Reason}");
        if (r.Role != null) parts.Add($"role {r.Role}");
        return parts.Count == 0 ? "any refusal" : string.Join(", ", parts);
    }

    private static string Scope(ControlDef c)
    {
        var parts = new List<string>();
        if (c.Adapter != null) parts.Add($"adapter {c.Adapter}");
        if (c.From.Count > 0) parts.Add($"from {string.Join(", ", c.From)}");
        return (parts.Count == 0 ? "" : $" ({string.Join("; ", parts)})") + (c.Description == null ? "" : $": {c.Description}");
    }

    public static string Domain(ParamDef p) => p.Type switch
    {
        "int" or "minutes" => $"{p.Type} {(p.Min?.ToString() ?? "…")}..{(p.Max?.ToString() ?? "…")}, default {p.Default}",
        "choice" => $"one of {string.Join(", ", p.Choices)}, default {p.Default}",
        "bool" => $"bool, default {p.Default}",
        _ => $"string{(p.MinLength != null || p.MaxLength != null ? $" of {p.MinLength ?? 0}..{(p.MaxLength?.ToString() ?? "…")} chars" : "")}, default '{p.Default}'",
    };

    /// <summary>The roles that have no route to an action of the machine, with the actions.</summary>
    public static IReadOnlyList<(string Role, IReadOnlyList<string> Actions)> NoRoute(MachineDef m) =>
        m.Actions.SelectMany(a => a.NoRoute.Select(r => (Role: r, Action: a.Name)))
            .GroupBy(x => x.Role).Select(g => (g.Key, (IReadOnlyList<string>)g.Select(x => x.Action).ToList())).ToList();

    public static JsonObject Json(Model.Model model)
    {
        static JsonArray Arr(IEnumerable<string> xs) => new(xs.Select(x => (JsonNode?)x).ToArray());
        var machines = new JsonArray();
        foreach (var m in model.Machines)
        {
            machines.Add(new JsonObject
            {
                ["name"] = m.Name,
                ["instances"] = Arr(m.Instances.Select(i => i.Name)),
                ["states"] = new JsonArray(m.States.Select(s => (JsonNode?)new JsonObject
                {
                    ["name"] = s.Name,
                    ["observeAs"] = s.ObserveAs,
                    ["observe"] = s.Observe,
                    ["unborn"] = s.Unborn,
                    ["terminal"] = s.Terminal,
                    ["description"] = s.Description,
                }).ToArray()),
                ["fields"] = new JsonArray(m.Fields.Select(f => (JsonNode?)new JsonObject
                {
                    ["name"] = f.Name,
                    ["type"] = f.Type,
                    ["initial"] = Values.ToJson(f.Initial),
                    ["tolerance"] = f.Tolerance,
                    ["bound"] = f.Bound,
                    ["observe"] = f.Observe,
                }).ToArray()),
                ["invariants"] = new JsonArray(model.Invariants.Where(i => i.Machine == m.Name)
                    .Select(i => (JsonNode?)new JsonObject { ["name"] = i.Name, ["text"] = i.Text }).ToArray()),
                ["actions"] = new JsonArray(m.Actions.Select(a => (JsonNode?)Marked(a, new JsonObject
                {
                    ["name"] = a.Name,
                    ["description"] = a.Description,
                    ["roles"] = Arr(a.Roles),
                    ["environment"] = a.Environment,
                    ["creates"] = a.Creates,
                    ["moves"] = new JsonArray(a.Moves.Select(mv => (JsonNode?)new JsonObject
                    {
                        ["from"] = mv.From,
                        ["to"] = mv.To,
                        ["effects"] = Arr(mv.Effects.Select(EffectText)),
                        ["surface"] = mv.Surface == null ? null : Arr(mv.Surface),
                    }).ToArray()),
                    ["cases"] = a.Cases.Count == 0 ? null : Arr(a.Cases.Select(CaseText)),
                    ["effects"] = Arr(a.Effects.Where(e => e.When == null).Select(EffectText)),
                    ["clock"] = a.Clock == null ? null : new JsonObject { ["by"] = a.Clock.By, ["to"] = a.Clock.To },
                    ["requires"] = a.RequiresText,
                    ["params"] = new JsonArray(a.Params.Select(p => (JsonNode?)new JsonObject
                    {
                        ["name"] = p.Name,
                        ["type"] = p.Type,
                        ["default"] = p.Default,
                        ["min"] = p.Min,
                        ["max"] = p.Max,
                        ["minLength"] = p.MinLength,
                        ["maxLength"] = p.MaxLength,
                        ["choices"] = p.Type == "choice" ? Arr(p.Choices) : null,
                        ["refusal"] = p.Refusal,
                    }).ToArray()),
                    ["data"] = Arr(a.AllDataOps.Where(o => o.When == null).Select(o => o.ToString()).Concat(a.Changes.Select(c => c.ToString()))),
                    ["refusals"] = new JsonArray(a.RefusalCodes.Select(r => (JsonNode?)new JsonObject
                    {
                        ["code"] = r.Code,
                        ["from"] = Arr(r.From),
                        ["reason"] = r.Reason,
                        ["role"] = r.Role,
                        ["text"] = r.Text,
                    }).ToArray()),
                    ["controls"] = new JsonArray(a.Controls.Select(c => (JsonNode?)new JsonObject
                    {
                        ["names"] = Arr(c.Names),
                        ["adapter"] = c.Adapter,
                        ["from"] = Arr(c.From),
                        ["description"] = c.Description,
                    }).ToArray()),
                    ["noRoute"] = Arr(a.NoRoute),
                })).ToArray()),
                ["noRoute"] = new JsonArray(NoRoute(m).Select(x => (JsonNode?)new JsonObject { ["role"] = x.Role, ["actions"] = Arr(x.Actions) }).ToArray()),
            });
            if (m.BrowserSteps.Count > 0)
                machines[^1]!["browserSteps"] = new JsonArray(m.BrowserSteps.Select(a => (JsonNode?)new JsonObject
                {
                    ["name"] = a.Name, ["step"] = a.Browser!.Step, ["of"] = a.Browser.Of,
                    ["states"] = a.Browser.IsOfState ? new JsonArray(a.Moves.Select(mv => (JsonNode?)new JsonObject { ["state"] = mv.From, ["keeps"] = Arr(mv.Keeps) }).ToArray()) : null,
                }).ToArray());
        }
        var contract = new JsonObject
        {
            ["schema"] = Schema,
            ["model"] = model.Name,
            ["kind"] = model.KindName,
            ["fixture"] = model.Fixture,
            ["actors"] = new JsonArray(model.Actors.Select(a => (JsonNode?)new JsonObject { ["name"] = a.Name, ["role"] = a.Role }).ToArray()),
            ["machines"] = machines,
            ["invariants"] = new JsonArray(model.Invariants.Where(i => i.Machine == null)
                .Select(i => (JsonNode?)new JsonObject { ["name"] = i.Name, ["text"] = i.Text }).ToArray()),
        };
        // Only where there is one: any other contract keeps the shape it always had.
        if (model.Levels.Count > 0) contract["levels"] = Arr(model.Levels);
        if (model.Eventually.Count > 0)
            contract["eventually"] = new JsonArray(model.Eventually.Select(e => (JsonNode?)new JsonObject { ["name"] = e.Name, ["text"] = e.Text, ["within"] = e.Within }).ToArray());
        return contract;
    }
}
