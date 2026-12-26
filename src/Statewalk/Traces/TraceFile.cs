using System.Text.Json;
using System.Text.Json.Nodes;
using Statewalk.Binders;
using Statewalk.Model;

namespace Statewalk.Traces;

public sealed class TraceException(IReadOnlyList<string> problems) : Exception(string.Join("\n", problems))
{
    public IReadOnlyList<string> Problems { get; } = problems;
}

/// <summary>What was seen of one instance: its state and, when they were read, some of its fields.</summary>
public sealed record Sighting(MachineDef Machine, string? Id, string State, IReadOnlyDictionary<string, object> Fields)
{
    /// <summary>The model's states that look like the one seen: by name, or by the name the product shows (<c>observe-as</c>).</summary>
    public IEnumerable<StateDef> Matches => Machine.States.Where(s => s.Name == State || s.ObserveAs == State);

    public override string ToString() =>
        $"{Id ?? Machine.Name} is {State}" + (Fields.Count == 0 ? "" : $" ({string.Join(", ", Fields.Select(f => $"{f.Key}={Values.Format(f.Value)}"))})");
}

/// <summary>
/// One line of a trace: an action somebody took, or what was seen at one moment (<see cref="Sightings"/>). It took effect
/// at some moment from <see cref="Begin"/> to <see cref="End"/>. An action whose reply was lost
/// (<see cref="Outcome"/> <c>unknown</c>) has no end, and may never have happened.
/// </summary>
public sealed record TraceEvent(int Line, decimal Begin, decimal End)
{
    public ActionDef? Action { get; init; }
    public string? Id { get; init; }
    public string? Role { get; init; }
    public IReadOnlyDictionary<string, string> Args { get; init; } = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, object> Reported { get; init; } = new Dictionary<string, object>();
    public string Outcome { get; init; } = "done";
    public string? Code { get; init; }
    public IReadOnlyList<Sighting> Sightings { get; init; } = [];

    public bool Pending => Outcome == "unknown";

    /// <summary>The machine and id of everything the event names.</summary>
    public IEnumerable<(string Machine, string? Id)> Subjects =>
        Action != null ? [(Action.Machine, Id)] : Sightings.Select(s => (s.Machine.Name, s.Id));

    public override string ToString() => Action == null
        ? string.Join(", ", Sightings)
        : $"{Action.Name}{(Id == null ? "" : $" on {Id}")}{(Role == null ? "" : $" by {Role}")}" + Outcome switch
        {
            "refused" => $" refused{(Code == null ? "" : $" ({Code})")}",
            "unknown" => " (no reply)",
            _ => "",
        };
}

/// <summary>
/// One execution. <see cref="Seen"/> are the actions whose every use is in the trace: any other action may have happened
/// between its events without a line of its own.
/// </summary>
public sealed record Trace(string Name, IReadOnlySet<ActionDef> Seen, IReadOnlyList<TraceEvent> Events);

/// <summary>Reads traces: JSON lines, where a line with <c>sees</c> begins a trace and the lines after it are its events.</summary>
public static class TraceFile
{
    private sealed class LineException(string message) : Exception(message);

    public static IReadOnlyList<Trace> Read(Model.Model model, string file) => Parse(model, File.ReadAllText(file), file);

    public static IReadOnlyList<Trace> Parse(Model.Model model, string text, string file)
    {
        var problems = new List<string>();
        var traces = new List<Trace>();
        Header? header = null;
        var events = new List<TraceEvent>();
        void Close()
        {
            if (header != null) traces.Add(new Trace(header.Name, header.Actions, events));
            events = [];
        }
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            try
            {
                if (JsonNode.Parse(lines[i]) is not JsonObject o) throw new LineException("a line is one JSON object");
                if (o.ContainsKey("sees"))
                {
                    var next = ReadHeader(model, o, $"{Path.GetFileName(file)}:{i + 1}");
                    Close();
                    header = next;
                }
                else if (header == null) throw new LineException("""the first line says what the trace sees: {"sees": ["Machine.*", "Machine"]}""");
                else events.Add(ReadEvent(model, header, o, i + 1));
            }
            catch (Exception e) when (e is LineException or JsonException or ArgumentException or InvalidOperationException or FormatException)
            {
                problems.Add($"{file}:{i + 1}: {e.Message}");
            }
        }
        Close();
        if (traces.Count == 0 && problems.Count == 0) problems.Add($"{file}: no trace in it");
        if (problems.Count > 0) throw new TraceException(problems);
        return traces;
    }

    private sealed record Header(string Name, HashSet<ActionDef> Actions, HashSet<string> Machines)
    {
        /// <summary>Whether this trace's events say when they happened; null until the first one. Without times, their lines are their order.</summary>
        public bool? Timed { get; set; }
    }

    /// <summary>A property that would be passed over is one somebody misspelled.</summary>
    private static void Known(JsonObject o, params string[] known)
    {
        foreach (var (k, _) in o)
            if (k != "note" && !known.Contains(k)) throw new LineException($"unknown property '{k}' (expected {string.Join(", ", known)} or note)");
    }

    private static string? Text(JsonObject o, string key) => o[key] switch
    {
        null => null,
        JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>(),
        JsonValue v when v.GetValueKind() == JsonValueKind.Number => v.ToJsonString(),
        _ => throw new LineException($"'{key}' is a text"),
    };

    private static Header ReadHeader(Model.Model model, JsonObject o, string place)
    {
        Known(o, "sees", "name");
        if (o["sees"] is not JsonArray sees) throw new LineException("'sees' is a list of Machine.action, Machine.* and Machine");
        var actions = new HashSet<ActionDef>(ReferenceEqualityComparer.Instance);
        var machines = new HashSet<string>(StringComparer.Ordinal);
        foreach (var n in sees)
        {
            var name = n?.GetValue<string>() ?? "";
            var named = model.Actions.Where(a => BinderDef.Names(name, a)).ToList();
            if (named.Count > 0 && named.All(a => a.Follows) && !name.EndsWith(".*", StringComparison.Ordinal)) throw new LineException(Following(named[0]));
            actions.UnionWith(named.Where(a => !a.Follows));
            if (model.Machines.Any(m => m.Name == name)) machines.Add(name);
            else if (named.Count == 0) throw new LineException($"the trace sees '{name}', which names no action (Machine.action, Machine.*) and no machine of the model");
        }
        return new Header(Text(o, "name") ?? place, actions, machines);
    }

    private static TraceEvent ReadEvent(Model.Model model, Header header, JsonObject o, int line)
    {
        var kinds = new[] { "action", "state", "states" }.Where(o.ContainsKey).ToList();
        if (kinds.Count != 1) throw new LineException("an event has one of action, state and states");
        if (kinds[0] == "action")
        {
            Known(o, "action", "machine", "id", "actor", "role", "args", "reported", "outcome", "code", "at", "begin", "end");
            var action = ActionOf(model, Text(o, "action")!, Text(o, "machine"));
            if (action.Follows) throw new LineException(Following(action));
            if (!header.Actions.Contains(action)) throw new LineException($"the trace has {action.Machine}.{action.Name}, which its 'sees' leaves out");
            var outcome = Text(o, "outcome") ?? "done";
            if (outcome is not ("done" or "refused" or "unknown")) throw new LineException($"outcome '{outcome}' is not done, refused or unknown");
            if (o.ContainsKey("code") && outcome != "refused") throw new LineException("only a refused action has a code");
            var (begin, end) = Times(header, o, line, outcome == "unknown");
            return new TraceEvent(line, begin, end)
            {
                Action = action,
                Id = Text(o, "id"),
                Role = RoleOf(model, o),
                Args = ArgsOf(action, o),
                Reported = ReportedOf(action, o),
                Outcome = outcome,
                Code = Text(o, "code"),
            };
        }
        var sightings = new List<Sighting>();
        if (kinds[0] == "state")
        {
            Known(o, "state", "machine", "id", "fields", "at", "begin", "end");
            sightings.Add(SightingOf(model, header, o));
        }
        else
        {
            Known(o, "states", "at", "begin", "end");
            if (o["states"] is not JsonArray { Count: > 0 } all) throw new LineException("'states' is a list of what was seen at one moment");
            foreach (var n in all)
            {
                if (n is not JsonObject s) throw new LineException("each of 'states' has a machine, an id and a state");
                Known(s, "state", "machine", "id", "fields");
                sightings.Add(SightingOf(model, header, s));
            }
            foreach (var twice in sightings.Where(s => s.Id != null).GroupBy(s => (s.Machine.Name, s.Id)).Where(g => g.Count() > 1))
                throw new LineException($"'states' has {twice.Key.Id} twice");
            if (sightings.GroupBy(s => s.Machine.Name).FirstOrDefault(g => g.Count() > 1 && g.Any(s => s.Id == null)) is { } several)
                throw new LineException($"'states' has several of {several.Key}: each needs its id");
        }
        var (from, to) = Times(header, o, line, false);
        return new TraceEvent(line, from, to) { Sightings = sightings };
    }

    private static (decimal Begin, decimal End) Times(Header header, JsonObject o, int line, bool pending)
    {
        decimal? Time(string key) => o[key] is not { } n ? null
            : n is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<decimal>(out var d) ? d
            : throw new LineException($"'{key}' is a number");
        var (at, begin, end) = (Time("at"), Time("begin"), Time("end"));
        if (at != null && (begin != null || end != null)) throw new LineException("an event has 'at', or 'begin' and 'end'");
        if (begin == null && end != null) throw new LineException("an event with an 'end' has a 'begin'");
        var timed = (at ?? begin) != null;
        if ((header.Timed ??= timed) != timed) throw new LineException("in one trace every event says when it happened, or none does");
        if (pending)
        {
            if (end != null) throw new LineException("an action of unknown outcome has no 'end': nobody saw it");
            return (at ?? begin ?? line, decimal.MaxValue);
        }
        if (!timed) return (line, line);
        if (at != null) return (at.Value, at.Value);
        if (end == null) throw new LineException("""an event with a 'begin' has an 'end', or "outcome": "unknown" when its reply was lost""");
        if (end < begin) throw new LineException("the event ends before it begins");
        return (begin!.Value, end.Value);
    }

    private static string Following(ActionDef a) =>
        $"{a.Machine}.{a.Name} follows by itself in the model (follows=#true), so it is no event: record the state it leads to";

    private static ActionDef ActionOf(Model.Model model, string name, string? machine)
    {
        var found = model.Actions.Where(a => machine == null ? a.Name == name || $"{a.Machine}.{a.Name}" == name : a.Machine == machine && a.Name == name).ToList();
        return found.Count switch
        {
            1 => found[0],
            0 => throw new LineException($"the model has no action '{(machine == null ? "" : machine + ".")}{name}'"),
            _ => throw new LineException($"action '{name}' is of several machines: name one ({string.Join(", ", found.Select(a => $"{a.Machine}.{a.Name}"))})"),
        };
    }

    private static string? RoleOf(Model.Model model, JsonObject o)
    {
        var role = Text(o, "role");
        if (role != null && model.Actors.All(a => a.Role != role)) throw new LineException($"no actor of the model has the role '{role}'");
        if (Text(o, "actor") is not { } actor) return role;
        // Who the product names is seldom an actor of the model: then the role says what they may do.
        if (model.Actor(actor) is not { } known) return role ?? throw new LineException($"the model has no actor '{actor}': give the 'role' they act in");
        if (role != null && role != known.Role) throw new LineException($"actor '{actor}' has the role '{known.Role}' in the model, not '{role}'");
        return known.Role;
    }

    private static Dictionary<string, string> ArgsOf(ActionDef action, JsonObject o)
    {
        var args = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in Object(o, "args"))
        {
            if (action.Params.All(p => p.Name != name)) throw new LineException($"action '{action.Name}' has no parameter '{name}'");
            args[name] = value is not JsonValue v ? throw new LineException($"parameter '{name}' has no plain value")
                : v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : v.ToJsonString();
        }
        return args;
    }

    private static Dictionary<string, object> ReportedOf(ActionDef action, JsonObject o)
    {
        var reported = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var (name, value) in Object(o, "reported"))
        {
            if (action.Reports.FirstOrDefault(r => r.Name == name) is not { } def) throw new LineException($"action '{action.Name}' reports no '{name}'");
            reported[name] = Values.FromJson(def.Type, value) ?? throw new LineException($"reported '{name}' is no {def.Type}");
        }
        return reported;
    }

    private static Sighting SightingOf(Model.Model model, Header header, JsonObject o)
    {
        var name = Text(o, "machine") ?? (model.Machines.Count == 1 ? model.Machines[0].Name : throw new LineException("a state needs its 'machine'"));
        if (model.Machines.FirstOrDefault(m => m.Name == name) is not { } machine) throw new LineException($"the model has no machine '{name}'");
        if (!header.Machines.Contains(name)) throw new LineException($"the trace has a state of {name}, which its 'sees' leaves out");
        var fields = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var (field, value) in Object(o, "fields"))
        {
            if (machine.Field(field) is not { } def) throw new LineException($"machine '{name}' has no field '{field}'");
            fields[field] = Values.FromJson(def.Type, value) ?? throw new LineException($"field '{field}' is no {def.Type}");
        }
        // A state the model does not know is no mistake of the trace: it is something the model cannot explain.
        return new Sighting(machine, Text(o, "id"), Text(o, "state") ?? throw new LineException("a state has a name"), fields);
    }

    private static IEnumerable<KeyValuePair<string, JsonNode?>> Object(JsonObject o, string key) => o[key] switch
    {
        null => [],
        JsonObject inner => inner,
        _ => throw new LineException($"'{key}' is an object of names and values"),
    };
}
