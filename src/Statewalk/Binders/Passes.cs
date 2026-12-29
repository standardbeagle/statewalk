using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Statewalk.Driver;
using Statewalk.Kdl;
using Statewalk.Model;

namespace Statewalk.Binders;

/// <summary>One time through the scenarios: who plays each actor, and the row of data it runs with.</summary>
public sealed record Pass(IReadOnlyDictionary<string, string> Cast, int Row, JsonObject? Data)
{
    public static readonly Pass Only = new(new Dictionary<string, string>(), 0, null);

    public override string ToString() => string.Join(", ", Cast.Select(c => $"{c.Key} is {c.Value}").Concat(Data == null ? [] : [$"row {Row}"]));

    /// <summary>
    /// The model as this row has it: <c>"w1.hours": 45</c> is what a record starts with, <c>"Week.submit.hours": 45</c> a parameter's
    /// default. The model then says what follows from it. Any other name is the driver's, and changes nothing the model says.
    /// </summary>
    public Model.Model Of(Model.Model model)
    {
        if (Data == null) return model;
        var problems = new List<string>();
        string Where(string name) => $"row {Row}: '{name}'";
        var machines = model.Machines.Select(m => m with
        {
            Instances = [.. m.Instances.Select(i =>
            {
                var starts = new Dictionary<string, object>(i.Initials);
                foreach (var f in m.Fields)
                    if (Data.TryGetPropertyValue($"{i.Name}.{f.Name}", out var node))
                    {
                        if (node == null || Values.FromJson(f.Type, node) is not { } v || !f.Takes(v)) problems.Add($"{Where($"{i.Name}.{f.Name}")} is {node?.ToJsonString() ?? "null"}, which the field does not take");
                        else starts[f.Name] = v;
                    }
                return i with { Initials = starts };
            })],
            Actions = [.. m.Actions.Select(a => a with
            {
                Params = [.. a.Params.Select(p =>
                {
                    if (!Data.TryGetPropertyValue($"{m.Name}.{a.Name}.{p.Name}", out var node)) return p;
                    var text = node is JsonValue v && v.TryGetValue(out string? s) ? s : node?.ToJsonString();
                    if (text != null && Params.InDomain(p, text)) return p with { Default = text };
                    problems.Add($"{Where($"{m.Name}.{a.Name}.{p.Name}")} is {node?.ToJsonString() ?? "null"}, which the param does not take");
                    return p;
                })],
            })],
        }).ToList();
        // A name with a dot speaks of the model, so one that fits nothing there is a slip and not the driver's.
        foreach (var name in Data.Select(d => d.Key).Where(k => k.Contains('.')))
        {
            var (head, rest) = (name[..name.IndexOf('.')], name[(name.IndexOf('.') + 1)..]);
            if (model.IndexOf(head) >= 0 ? model.MachineOf(head).Field(rest) == null : model.Machines.FirstOrDefault(m => m.Name == head) is not { } m || !m.Actions.Any(a => a.Params.Any(p => $"{a.Name}.{p.Name}" == rest)))
                problems.Add($"{Where(name)}: the model has no such field or param (a name for the driver alone has no dot)");
        }
        if (problems.Count > 0) throw new ModelException(problems);
        var made = new Model.Model(model.Name, model.Fixture, machines, model.Actors, model.Invariants, model.SourceFile) { Kind = model.Kind, Levels = model.Levels, Eventually = model.Eventually, Variants = model.Variants };
        // What a record starts with can make data decide that did not before, so the row's model is held to all that a model read from a file is.
        return ModelLoader.ProblemsOf(made) is { Count: > 0 } wrong ? throw new ModelException([.. wrong.Select(p => $"row {Row}: {p}")]) : made;
    }

    /// <summary>A driver told with every reset who plays whom, and the row.</summary>
    public IDriver On(IDriver driver) => Cast.Count == 0 && Data == null ? driver : new Told(this, driver);

    private sealed class Told(Pass pass, IDriver driver) : IDriver, IDriverLifetime
    {
        public bool HasExited => driver is IDriverLifetime { HasExited: true };

        public Task<Reply> SendAsync(Request request, CancellationToken ct = default) =>
            driver.SendAsync(request.Op != "reset" ? request : request with { Cast = pass.Cast.Count == 0 ? null : new(pass.Cast), Row = pass.Data }, ct);

        public ValueTask DisposeAsync() => driver.DisposeAsync();
    }
}

/// <summary>
/// The passes of a file's casts and rows: every row and every player at least once, and every two of them together once. That
/// finds what one of them, or two together, make go wrong, without running all with all; what is left out is told.
/// </summary>
public static class Passes
{
    public static (IReadOnlyList<Pass> Run, long LeftOut) Of(BinderFile file)
    {
        var sizes = file.Casts.Select(c => c.Players.Count).Append(Math.Max(1, file.Rows.Count)).ToArray();
        var pairs = new HashSet<(int A, int X, int B, int Y)>();
        for (var a = 0; a < sizes.Length; a++)
        for (var b = a + 1; b < sizes.Length; b++)
        for (var x = 0; x < sizes[a]; x++)
        for (var y = 0; y < sizes[b]; y++) pairs.Add((a, x, b, y));
        var runs = new List<int[]>();
        // Without a cast there is no pair, only the rows.
        if (sizes.Length == 1) runs.AddRange(Enumerable.Range(0, sizes[0]).Select(r => new[] { r }));
        while (pairs.Count > 0)
        {
            var first = pairs.Order().First();
            var run = new int?[sizes.Length];
            (run[first.A], run[first.B]) = (first.X, first.Y);
            for (var k = 0; k < sizes.Length; k++)
                // Each in turn the one that covers most of what is left with those chosen.
                run[k] ??= Enumerable.Range(0, sizes[k]).MaxBy(v => Enumerable.Range(0, sizes.Length).Count(o => run[o] is { } w && pairs.Contains(o < k ? (o, w, k, v) : (k, v, o, w))));
            var chosen = run.Select(v => v!.Value).ToArray();
            pairs.RemoveWhere(p => chosen[p.A] == p.X && chosen[p.B] == p.Y);
            runs.Add(chosen);
        }
        var all = sizes.Aggregate(1L, (n, s) => n * s);
        return ([.. runs.Select(r => new Pass(file.Casts.Select((c, i) => (c.Actor, Player: c.Players[r[i]])).ToDictionary(c => c.Actor, c => c.Player, StringComparer.Ordinal), file.Rows.Count == 0 ? 0 : r[^1] + 1, file.Rows.Count == 0 ? null : file.Rows[r[^1]]))], all - runs.Count);
    }

    /// <summary><c>data "weeks.json"</c>, a list of objects beside the binders file, each a row.</summary>
    internal static IEnumerable<JsonObject> ReadRows(KdlNode n, string file, Action<KdlNode, string> problem)
    {
        if (n.Arg(0) is not { Length: > 0 } name || n.Args.Count > 1 || n.Props.Count > 0 || n.Children.Count > 0)
        {
            problem(n, "data takes one file with a list of objects: data \"weeks.json\"");
            return [];
        }
        var path = Path.Combine(Path.GetDirectoryName(file) ?? "", name);
        if (!File.Exists(path))
        {
            problem(n, $"data: there is no file '{path}'");
            return [];
        }
        try
        {
            if (JsonNode.Parse(File.ReadAllText(path), null, new JsonDocumentOptions { AllowDuplicateProperties = false }) is JsonArray { Count: > 0 } list && list.All(x => x is JsonObject)) return [.. list.Select(x => x!.AsObject())];
            problem(n, $"data: '{path}' is not a list of objects with one in it at least");
        }
        catch (JsonException e)
        {
            problem(n, string.Create(CultureInfo.InvariantCulture, $"data: '{path}' is not JSON: {e.Message}"));
        }
        return [];
    }
}
