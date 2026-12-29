using System.Text.Json.Nodes;
using Statewalk.Model;

namespace Statewalk.Binders;

/// <summary>
/// What ran at one level (<see cref="Level"/>) and what did not: a row for all the model asks there, with the reason where nothing
/// checked it.
/// </summary>
public sealed record LevelReport(string Level, string Binder, string Outcome, string? Message, IReadOnlyList<PlaceRow> Rows)
{
    /// <summary>Incomplete: nothing disagreed, but something that can be done there has not been.</summary>
    public const string Passed = "pass", Failed = "fail", Error = "error", Incomplete = "incomplete";

    /// <param name="outcome">What is known of it from elsewhere; null to judge by what was shown.</param>
    /// <param name="partial">Somebody chose what to run, so what was not done is no gap.</param>
    public static LevelReport Of(Placement at, Evidence? shown, string? outcome = null, string? message = null, bool partial = false)
    {
        var binder = at.Binders[0].Binder.Name;
        var rows = PlaceReport.Rows(at, shown == null ? new Dictionary<string, Evidence>() : new Dictionary<string, Evidence> { [binder] = shown });
        if (outcome == null)
            (outcome, message) = shown == null ? (Incomplete, "nothing ran here")
                : shown.Failed.Count > 0 ? (Failed, null)
                : !partial && rows.Count(r => r.Note == PlaceReport.NotDone) is > 0 and var gaps ? (Incomplete, $"no run did {gaps} of what can be done here")
                : !partial && rows.All(r => r.Status != PlaceReport.Checked) ? (Incomplete, "nothing could be checked here")
                : (Passed, message);
        return new LevelReport(at.Level!, binder, outcome, message, rows);
    }

    private IEnumerable<(string Kind, int Checked, int Total)> Counts => Obligation.KindNames.Select(k => (k, Rows.Count(r => r.Kind == k && r.Status == PlaceReport.Checked), Rows.Count(r => r.Kind == k))).Where(c => c.Item3 > 0);

    private string Summary => string.Join(", ", Counts.Select(c => $"{c.Kind}s {c.Checked}/{c.Total}"));

    /// <summary>The level with all that did not run there, each with its reason.</summary>
    public void Write(TextWriter o)
    {
        o.WriteLine($"level {Level} (binder {Binder}): checked {Summary}");
        foreach (var r in Rows.Where(r => r.Status != PlaceReport.Checked)) o.WriteLine($"  {r.Status}: {r.Kind} {r.What} ({r.Note})");
    }

    /// <summary>The lowest level at which the product differs from the model: those above are built on it, so the fault is looked for there first.</summary>
    public static LevelReport? FirstFailed(IEnumerable<LevelReport> levels) => levels.FirstOrDefault(l => l.Outcome == Failed);

    public static void WriteAll(TextWriter o, IReadOnlyList<LevelReport> levels)
    {
        foreach (var l in levels)
            o.WriteLine($"level {l.Level,-7}  {l.Outcome.ToUpperInvariant(),-10}  {l.Summary}{(l.Message == null ? "" : $"  ({l.Message})")}");
        if (FirstFailed(levels) is not { } first) return;
        var below = levels.TakeWhile(l => l != first).Where(l => l.Outcome == Passed).Select(l => l.Level).ToList();
        o.WriteLine($"the product first differs from the model at level {first.Level}{(below.Count == 0 ? "" : $"; it agrees at {string.Join(" and ", below)}")}");
    }

    public JsonObject ToJson() => new()
    {
        ["level"] = Level,
        ["binder"] = Binder,
        ["outcome"] = Outcome,
        ["message"] = Message,
        ["depth"] = Model.Level.Depth(Level),
        ["counts"] = new JsonObject(Counts.Select(c => KeyValuePair.Create(c.Kind + "s", (JsonNode?)new JsonObject { ["checked"] = c.Checked, ["total"] = c.Total }))),
        ["rows"] = new JsonArray(Rows.Select(r => (JsonNode?)new JsonObject { ["status"] = r.Status.Replace(' ', '_'), ["kind"] = r.Kind, ["obligation"] = r.What, ["note"] = r.Note }).ToArray()),
    };
}
