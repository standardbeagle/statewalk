using System.Globalization;
using System.Text.Json.Nodes;
using Statewalk.Runner;

namespace Statewalk.Spaces;

/// <summary>What is known of a project's spaces, kind by kind. The kinds are never added up: a proof and a walk are no parts of one number.</summary>
public static class SpaceReport
{
    private static readonly IReadOnlyDictionary<EvidenceKind, string> Means = new Dictionary<EvidenceKind, string>
    {
        [EvidenceKind.Complete] = "every reachable state, move and refusal, driven against the product",
        [EvidenceKind.Partial] = "chosen moves, pairs and refusals, driven against the product; the rest is not known",
        [EvidenceKind.Fuzzed] = "seeded random walks, driven against the product; finding nothing is not complete",
        [EvidenceKind.Proved] = "about the model, for every value and every length of path; about the product only what was driven",
        [EvidenceKind.Concept] = "a design; nothing here tests the application",
    };

    public static void Write(TextWriter o, SpacesResult r, bool estimate)
    {
        foreach (var kind in r.Spaces.GroupBy(s => s.Def.Evidence).OrderBy(g => g.Key))
        {
            o.WriteLine($"{kind.Key.ToString().ToUpperInvariant()}: {Means[kind.Key]}");
            foreach (var s in kind)
            {
                o.WriteLine($"  {(estimate ? "" : s.Fault != null ? "FAULT " : s.Ok ? "ok " : "FAILED ")}{s.Def.Name} ({s.Def.Covers})");
                foreach (var line in Sized(s)) o.WriteLine($"    {line}");
                if (estimate) continue;
                if (s.Proof is { Proved: true }) o.WriteLine($"    proved: {string.Join(", ", s.Model.Invariants.Select(i => i.Name))}, for {ProofScope.Describe(s.Model)}");
                if (s.Run != null) o.WriteLine($"    {Ran(s)}");
                else if (s.Def.Evidence == EvidenceKind.Proved && s.Def.Driver == null) o.WriteLine("    model only: no driver is named, so this says nothing about the product yet");
                foreach (var l in s.LeftOut) o.WriteLine($"    left out: {l}");
                if (s.NotScouted.Count > 0) o.WriteLine($"    the scout does not know, walks alone look at: {string.Join(", ", s.NotScouted)}");
                foreach (var p in s.Problems) o.WriteLine($"    {p}");
                if (s.Fault != null) o.WriteLine($"    {s.Fault}");
                foreach (var f in s.Files) o.WriteLine($"    wrote {f}");
            }
            o.WriteLine();
        }
        if (r.Rules.Count > 0) o.WriteLine("RULES THAT SPAN SPACES");
        foreach (var rule in r.Rules)
        {
            o.WriteLine($"  {(rule.Ok ? "ok" : "FAILED")} {rule.Rule.Name} (spans {string.Join(", ", rule.Rule.Spans)}; home {rule.Rule.Home ?? "none"})");
            foreach (var p in rule.Problems) o.WriteLine($"    {p}");
            foreach (var (space, moves, all) in rule.Check.Looked) o.WriteLine($"    the home was held against {moves} moves of {space}{(all ? "" : ", of more")}");
            if (rule.Ok) o.WriteLine(rule.JudgedIn == 0 ? "    holds for the model only: no driven run has gone through every flow it spans" : $"    holds in the model, and on the product in {rule.JudgedIn} driven scenarios that go through every flow it spans");
        }
        if (r.RulesLeftOut) o.WriteLine("the rules that span spaces were not judged: that takes a run of all spaces");
    }

    /// <summary>How large a space is, and what is suggested when that does not go with what it claims.</summary>
    internal static IEnumerable<string> Sized(SpaceResult s)
    {
        yield return Size(s);
        if (s.Def.Evidence == EvidenceKind.Proved) yield break;
        if (s.Size.Suggested != s.Def.Evidence) yield return $"suggested: {s.Size.Suggested.ToString().ToLowerInvariant()}; the space claims {s.Def.Word}, and that stays";
        if (s.Size.Split != null) yield return $"smaller spaces: {s.Size.Split}";
    }

    private static string Size(SpaceResult s)
    {
        var z = s.Size;
        if (s.Def.Evidence == EvidenceKind.Proved) return "size: does not matter to a proof";
        var least = z.CutOff ? "more than " : "";
        return string.Create(CultureInfo.InvariantCulture, $"size: {least}{z.States:N0} states, {least}{z.Moves:N0} moves, {(z.CutOff ? "more than " : "")}{z.Refusals:N0} refusals{(s.Def.Evidence == EvidenceKind.Concept ? "" : $"; {least}{z.Requests:N0} requests to drive them all")}");
    }

    private static string Ran(SpaceResult s)
    {
        var run = s.Run!;
        var ms = run.Requests == 0 ? 0 : run.Took.TotalMilliseconds / run.Requests;
        var what = run.Scenarios.Count(d => d.From == null) is > 0 and var own ? $"{own} scenarios" : string.Join(" and ", new[] { (N: run.Scenarios.Count(d => d.From == "scout"), What: "scouted paths"), (N: run.Walks, What: $"walks of seed {s.Def.Seed}") }.Where(x => x.N > 0).Select(x => $"{x.N} {x.What}"));
        var found = run.Failure != null || !s.Ok ? "" : s.Def.Evidence == EvidenceKind.Complete ? "" : "; found nothing, which is not complete";
        return string.Create(CultureInfo.InvariantCulture, $"driven: {what}, {run.Requests:N0} requests ({ms:0.##} ms each), {run.Reach.States:N0} states, {run.Reach.Moves:N0} moves, {run.Reach.Refusals:N0} refusals{found}");
    }

    private static JsonArray Strings(IEnumerable<string> xs) => new([.. xs.Select(x => (JsonNode?)x)]);

    /// <summary>By kind, as the text has it. No field holds a sum over kinds.</summary>
    public static JsonObject ToJson(SpacesResult r, bool estimate, int exit) => new()
    {
        ["schema"] = "statewalk.spaces/1",
        ["ok"] = exit == Program.ExitPass,
        ["exitCode"] = exit,
        ["estimate"] = estimate,
        ["evidence"] = new JsonObject(r.Spaces.GroupBy(s => s.Def.Evidence).OrderBy(g => g.Key).Select(g => KeyValuePair.Create(g.Key.ToString().ToLowerInvariant(), (JsonNode?)new JsonArray([.. g.Select(s => (JsonNode?)ToJson(s, estimate))])))),
        ["rules"] = new JsonArray([.. r.Rules.Select(x => (JsonNode?)new JsonObject
        {
            ["name"] = x.Rule.Name,
            ["ok"] = x.Ok,
            ["home"] = x.Rule.Home,
            ["spans"] = Strings(x.Rule.Spans),
            ["holdsFor"] = !x.Ok ? null : x.JudgedIn > 0 ? "model and product" : "model",
            ["judgedIn"] = x.JudgedIn,
            ["comparedWith"] = new JsonArray([.. x.Check.Looked.Select(l => (JsonNode?)new JsonObject { ["space"] = l.Space, ["moves"] = l.Moves, ["all"] = l.All })]),
            ["problems"] = Strings(x.Problems),
        })]),
        ["rulesLeftOut"] = r.RulesLeftOut,
    };

    private static JsonObject ToJson(SpaceResult s, bool estimate) => new()
    {
        ["name"] = s.Def.Name,
        ["ok"] = estimate ? null : s.Ok,
        ["evidence"] = s.Def.Word,
        ["covers"] = s.Def.Covers,
        ["model"] = s.Model.Name,
        ["size"] = new JsonObject
        {
            ["states"] = s.Size.States,
            ["moves"] = s.Size.Moves,
            ["refusals"] = s.Size.Refusals,
            ["requests"] = s.Size.Requests,
            ["cutOff"] = s.Size.CutOff,
            ["suggested"] = s.Size.Suggested.ToString().ToLowerInvariant(),
            ["split"] = s.Size.Split,
        },
        ["product"] = estimate ? null : s.Run == null ? "not driven" : "driven",
        ["proof"] = s.Proof == null ? null : new JsonObject
        {
            ["proved"] = s.Proof.Proved,
            ["rules"] = Strings(s.Model.Invariants.Select(i => i.Name)),
            ["for"] = ProofScope.Describe(s.Model),
            ["output"] = s.Proof.Output,
        },
        ["run"] = s.Run is not { } run ? null : new JsonObject
        {
            ["driver"] = run.DriverName,
            ["requests"] = run.Requests,
            ["ms"] = (long)run.Took.TotalMilliseconds,
            ["scenarios"] = run.Scenarios.Count,
            ["scouted"] = run.Scenarios.Count(d => d.From == "scout"),
            ["walks"] = run.Walks,
            ["seed"] = run.Walks == 0 ? null : s.Def.Seed,
            ["states"] = run.Reach.States,
            ["moves"] = run.Reach.Moves,
            ["refusals"] = run.Reach.Refusals,
            ["endedBy"] = run.EndedBy,
            ["notRun"] = Strings(run.NotRun),
            ["failure"] = run.Failure is not { } bad ? null : new JsonObject
            {
                ["scenario"] = bad.Scenario.Name,
                ["from"] = bad.From,
                ["walk"] = bad.From == "walk" ? int.Parse(bad.Scenario.Name.Split(' ')[^1], CultureInfo.InvariantCulture) : null,
                ["kind"] = bad.Result.Failure!.Kind,
                ["message"] = bad.Result.Failure.Message,
                ["shortestPath"] = Strings(bad.Result.Failure.ShortestPath),
            },
        },
        ["scout"] = s.Scouted == null ? null : new JsonObject
        {
            ["space"] = s.Def.Scout!.Space,
            ["paths"] = new JsonArray([.. s.Scouted.Select(p => (JsonNode?)new JsonObject
            {
                ["rank"] = p.Rank,
                ["reason"] = p.Reason,
                ["why"] = p.Why,
                ["steps"] = Strings(p.Steps),
                ["ran"] = p.Scenario != null && s.Run?.Scenarios.Any(d => ReferenceEquals(d.Scenario, p.Scenario)) == true,
                ["unmapped"] = p.Unmapped,
            })]),
            ["notScouted"] = Strings(s.NotScouted),
        },
        ["leftOut"] = Strings(s.LeftOut),
        ["problems"] = Strings(s.Problems),
        ["fault"] = s.Fault,
        ["files"] = Strings(s.Files),
    };
}
