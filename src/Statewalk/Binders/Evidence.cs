using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Statewalk.Kdl;
using Statewalk.Model;
using Statewalk.Runner;

namespace Statewalk.Binders;

/// <summary>
/// What runs of one binder showed, as its coverage file keeps it (<c>binder</c>). <see cref="Digest"/> is the model's:
/// what was shown of another version of the model shows nothing about this one.
/// </summary>
public sealed class Evidence
{
    public required string Binder { get; init; }
    public required string Digest { get; init; }

    /// <summary>The binder's own (<see cref="BinderDef.Digest"/>): what another driver showed, or one that observed less, does not count.</summary>
    public required string BinderDigest { get; init; }

    /// <summary>Obligations (<see cref="Obligation.Id"/>) a run did and saw come out as the model says.</summary>
    public HashSet<string> Checked { get; init; } = new(StringComparer.Ordinal);

    /// <summary>Obligations a run did and saw come out differently. One failure outweighs any number of passes.</summary>
    public HashSet<string> Failed { get; init; } = new(StringComparer.Ordinal);

    /// <summary>Refusals and waits the driver had no way to attempt.</summary>
    public HashSet<string> Unsupported { get; init; } = new(StringComparer.Ordinal);

    /// <summary>What the driver said of those, where it said something.</summary>
    public Dictionary<string, string> UnsupportedWhy { get; init; } = new(StringComparer.Ordinal);

    /// <summary>Obligations of which a run saw only a part (a code or a field the driver left out), and which part it missed.</summary>
    public Dictionary<string, string> HalfSeen { get; init; } = new(StringComparer.Ordinal);

    /// <summary>Per invariant, the transitions it was judged after.</summary>
    public Dictionary<string, HashSet<string>> Judged { get; init; } = new(StringComparer.Ordinal);

    /// <summary>Comments and layout do not count: the digest is of the model as <c>expand</c> prints it.</summary>
    public static string DigestOf(string modelText, string modelFile, string? variant) => Sha(KdlWriter.Write(ModelLoader.ExpandText(modelText, modelFile, variant)));

    internal static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public static Evidence Of(BinderDef binder, string digest, Coverage c, string? binderDigest = null) => new()
    {
        Binder = binder.Name,
        Digest = digest,
        BinderDigest = binderDigest ?? binder.Digest,
        Checked = [.. c.Held],
        Failed = [.. c.Disagreed],
        Unsupported = [.. c.Unsupported.Select(k => Obligation.IdOf(ObligationKind.Refusal, k)), .. c.WaitsUnsupported.Select(k => Obligation.IdOf(ObligationKind.Wait, k))],
        UnsupportedWhy = new(c.UnsupportedWhy, StringComparer.Ordinal),
        HalfSeen = new(c.HalfSeen, StringComparer.Ordinal),
        Judged = c.Judged.ToDictionary(kv => kv.Key, kv => kv.Value.ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal),
    };

    /// <summary>
    /// What a run in several passes showed. An obligation counts only when each pass that has it saw it come out: with one player the product was right, and
    /// with another nobody could tell.
    /// </summary>
    public static Evidence Of(BinderDef binder, string digest, string binderDigest, IReadOnlyList<(Pass Pass, Placement Placement, BinderSpace At, Coverage Seen)> passes)
    {
        var each = passes.Select(p => (p.Pass, p.At, Has: p.Placement.For(p.At).Select(o => o.Id).ToHashSet(StringComparer.Ordinal), Shown: Of(binder, digest, p.Seen))).ToList();
        var all = Of(binder, digest, new Coverage(), binderDigest);
        foreach (var e in each) all.Add(e.Shown);
        foreach (var id in all.Checked.ToList())
            if (each.Where(e => e.Has.Contains(id) && !e.Shown.Checked.Contains(id)).Select(e => e.Pass.ToString()).ToList() is { Count: > 0 } without)
            {
                all.Checked.Remove(id);
                all.HalfSeen[id] = $"not seen in {(without.Count == 1 ? "the pass" : $"{without.Count} of the {each.Count} passes, first")} where {without[0]}";
            }
        foreach (var (rule, after) in all.Judged)
            after.RemoveWhere(t => each.Any(e => e.At.Invariants.GetValueOrDefault(rule)?.ContainsKey(t) == true && e.Shown.Judged.GetValueOrDefault(rule)?.Contains(t) != true));
        return all;
    }

    /// <summary>Where the product disagreed on something only a row of data asks about, which no list of the model's own obligations has.</summary>
    public IEnumerable<string> BesideTheModel(IEnumerable<Placement> placements) =>
        Failed.Where(id => !id.StartsWith(Obligation.IdOf(ObligationKind.Pair, ""), StringComparison.Ordinal)).Except(placements.SelectMany(p => p.Of.All).Select(o => o.Id)).Order(StringComparer.Ordinal).Select(id => $"binder {Binder}: the product disagreed on what only a row of data asks: {id}");

    public void Add(Evidence other)
    {
        Checked.UnionWith(other.Checked);
        Failed.UnionWith(other.Failed);
        Unsupported.UnionWith(other.Unsupported);
        foreach (var (id, why) in other.UnsupportedWhy) UnsupportedWhy.TryAdd(id, why);
        foreach (var (id, missed) in other.HalfSeen) HalfSeen.TryAdd(id, missed);
        foreach (var (rule, after) in other.Judged)
            if (Judged.TryGetValue(rule, out var mine)) mine.UnionWith(after);
            else Judged[rule] = [.. after];
    }

    public JsonObject ToJson()
    {
        static JsonArray Arr(IEnumerable<string> xs) => new(xs.Order(StringComparer.Ordinal).Select(x => (JsonNode?)x).ToArray());
        static JsonObject Words(Dictionary<string, string> of) => new(of.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value)));
        return new JsonObject
        {
            ["name"] = Binder,
            ["modelDigest"] = Digest,
            ["binderDigest"] = BinderDigest,
            ["checked"] = Arr(Checked),
            ["failed"] = Arr(Failed),
            ["unsupported"] = Arr(Unsupported),
            ["unsupportedWhy"] = Words(UnsupportedWhy),
            ["halfSeen"] = Words(HalfSeen),
            ["judged"] = new JsonObject(Judged.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)Arr(kv.Value)))),
        };
    }

    /// <summary>The coverage file of a run through all levels: what <see cref="ReadAll"/> takes apart.</summary>
    public static JsonObject OfLevels(IEnumerable<(string Level, JsonObject Coverage)> levels) => new() { ["levels"] = new JsonObject(levels.Select(l => KeyValuePair.Create(l.Level, (JsonNode?)l.Coverage))) };

    /// <summary>The evidence in a coverage file: one for a binder's run, one for each level of a run through all; none when it is the coverage of neither.</summary>
    public static IReadOnlyList<Evidence> ReadAll(string text)
    {
        try
        {
            if (JsonNode.Parse(text) is JsonObject o && o["levels"] is JsonObject levels) return [.. levels.Select(l => Read(l.Value!.ToJsonString())).OfType<Evidence>()];
        }
        catch (Exception e) when (e is JsonException or NullReferenceException)
        {
            return [];
        }
        return Read(text) is { } one ? [one] : [];
    }

    /// <summary>The evidence in a coverage file, or null when the text is not the coverage of a binder's run.</summary>
    public static Evidence? Read(string text)
    {
        static Dictionary<string, string> Words(JsonNode? n) => n!.AsObject().ToDictionary(kv => kv.Key, kv => kv.Value!.GetValue<string>(), StringComparer.Ordinal);
        static HashSet<string> Set(JsonNode? n) => n!.AsArray().Select(x => x!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        try
        {
            if (JsonNode.Parse(text) is not JsonObject o || o["binder"] is not JsonObject b) return null;
            return new Evidence
            {
                Binder = b["name"]!.GetValue<string>(),
                Digest = b["modelDigest"]!.GetValue<string>(),
                BinderDigest = b["binderDigest"]!.GetValue<string>(),
                Checked = Set(b["checked"]),
                Failed = Set(b["failed"]),
                Unsupported = Set(b["unsupported"]),
                // Files written before 1.10 do not have it.
                UnsupportedWhy = b["unsupportedWhy"] is { } why ? Words(why) : new(StringComparer.Ordinal),
                HalfSeen = Words(b["halfSeen"]),
                Judged = b["judged"]!.AsObject().ToDictionary(kv => kv.Key, kv => Set(kv.Value), StringComparer.Ordinal),
            };
        }
        catch (Exception e) when (e is JsonException or NullReferenceException or InvalidOperationException)
        {
            return null;
        }
    }
}

/// <summary>One line of the report: an obligation, the binder it is placed at and where it stands.</summary>
public sealed record PlaceRow(string Status, string? Binder, string Kind, string What, string? Note, bool Wiring = false);

public static class PlaceReport
{
    public const string Checked = "checked", NotChecked = "not checked", NotBindable = "not bindable";

    /// <summary>The note on what a binder can do and no run of it did.</summary>
    public const string NotDone = "no run did it";

    public static IReadOnlyList<PlaceRow> Rows(Placement placement, IReadOnlyDictionary<string, Evidence> evidence)
    {
        var rows = new List<PlaceRow>();
        // A level answers for itself, for what it cannot reach too, and what another level showed says nothing about it.
        var alone = placement.Level == null ? null : placement.Binders[0].Binder.Name;
        if (alone != null) evidence = evidence.Where(e => e.Key == alone).ToDictionary(e => e.Key, e => e.Value);
        // A disagreement anywhere outweighs a pass where the obligation is placed: the cheaper binder did not see it.
        string? Elsewhere(Obligation o, string? at) =>
            evidence.Values.Where(e => e.Binder != at && e.Failed.Contains(o.Id)).Select(e => e.Binder).Order(StringComparer.Ordinal).ToList() is { Count: > 0 } names
                ? $"the product disagreed at {string.Join(", ", names)}" : null;
        foreach (var p in placement.Obligations)
        {
            if (p.At == null)
            {
                rows.Add(new PlaceRow(NotBindable, alone, p.Obligation.KindName, p.Obligation.Key, Elsewhere(p.Obligation, null) is { } bad ? $"{p.Why}; {bad}" : p.Why));
                continue;
            }
            var (status, note) = Stand(p.At, p.Obligation, evidence.GetValueOrDefault(p.At.Binder.Name));
            if (Elsewhere(p.Obligation, p.At.Binder.Name) is { } worse) (status, note) = (NotChecked, note == null ? worse : $"{note}; {worse}");
            rows.Add(new PlaceRow(status, p.At.Binder.Name, p.Obligation.KindName, p.Obligation.Key, note));
        }
        foreach (var w in placement.Wirings)
        {
            var what = $"{w.Action} {(w.Refused ? "refused" : "allowed")} once";
            if (w.Obligation == null)
            {
                rows.Add(new PlaceRow(NotBindable, w.At.Binder.Name, "wiring", what, "the binder performs nothing that gets to a state where it is allowed, or does not observe all it changes", true));
                continue;
            }
            var (status, note) = Stand(w.At, w.Obligation, evidence.GetValueOrDefault(w.At.Binder.Name));
            rows.Add(new PlaceRow(status, w.At.Binder.Name, "wiring", $"{what}: {w.Obligation.Key}", note, true));
        }
        return rows;
    }

    private static (string Status, string? Note) Stand(BinderSpace at, Obligation o, Evidence? e)
    {
        if (e == null) return (NotChecked, "no run");
        if (e.Failed.Contains(o.Id)) return (NotChecked, "the product disagreed here");
        if (e.Checked.Contains(o.Id)) return (Checked, null);
        if (e.Unsupported.Contains(o.Id)) return (NotChecked, $"the driver answered unsupported{(e.UnsupportedWhy.TryGetValue(o.Id, out var why) ? $": {why}" : "")}");
        if (e.HalfSeen.TryGetValue(o.Id, out var missed)) return (NotChecked, missed);
        if (o.Kind != ObligationKind.Invariant) return (NotChecked, NotDone);
        var after = at.Invariants[o.Key];
        var judged = e.Judged.TryGetValue(o.Key, out var j) ? after.Keys.Count(j.Contains) : 0;
        return judged == after.Count ? (Checked, null) : (NotChecked, $"judged after {judged} of the {after.Count} transitions that touch what it reads");
    }
}
