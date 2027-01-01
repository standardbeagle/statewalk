using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Statewalk.Driver;

/// <summary>
/// The driver protocol (version 1): one JSON object per line over the driver's stdin and stdout.
/// Requests carry <c>id</c> and <c>op</c> (hello, reset, perform, advance, observe, ready, save, restore, bye); each reply echoes the
/// id and carries <c>result</c>. <c>advance</c> is an environment step that is time passing (the model's
/// <c>clock</c>): the driver moves the system's clock by <c>clockBy</c> or to <c>clockTo</c> and answers once
/// the product has acted on it. It is sent only to a driver whose hello lists the <c>clock</c> capability.
/// <c>save</c> and <c>restore</c> are sent only to a driver whose hello lists the <c>checkpoint</c> capability.
/// An <c>observe</c> with <c>all</c> looks at several instances at once, and is sent only to a driver whose hello lists <c>observe-all</c>.
/// <c>ready</c> asks which of its own steps the product is about to take, and is sent only to a driver whose hello lists <c>ready</c>.
/// A reset may answer <c>unsupported</c> when the build cannot set up the fixture: its scenarios are not checked.
/// <list type="bullet">
/// <item><c>ok</c> for hello, reset, save (with the <c>checkpoint</c>), restore, ready (with the steps as <c>ready</c>) and observe (observe adds <c>state</c> and the instance's data as
/// <c>fields</c>: a field it leaves out is not checked, and may add a second reading taken inside the product as
/// <c>probe</c>, which is compared with the first and never decides the verdict);</item>
/// <item><c>done</c>: the product performed the action; its <c>fields</c> carry the values the model
/// declares with <c>report</c> (read as <c>reported.NAME</c>);</item>
/// <item><c>refused</c>: the product refused it, with its <c>code</c> and <c>message</c>; <c>uncoded</c> true
/// when the adapter cannot see the product's code (a disabled control, a page that shows only a sentence),
/// so the code is not checked;</item>
/// <item><c>waiting</c>: the product holds the call, and neither performed nor refused it (a lock another holds). The
/// scenario ends there, and the next reset has to end the call;</item>
/// <item><c>unsupported</c>: the binding has no way to attempt this (action, actor) through the adapter, so nothing was tried;</item>
/// <item><c>fault</c>: the driver or the environment failed; nothing can be concluded about the product.</item>
/// </list>
/// Any reply may carry <c>artifacts</c> (a screenshot path, a log) for the failure report.
/// </summary>
public static class Protocol
{
    public const int Version = 1;

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };
}

public sealed record Artifact(string Kind, string Path, string? Note = null);

public sealed record Request
{
    public int Id { get; init; }
    public required string Op { get; init; }
    public int? Protocol { get; init; }
    public string? Model { get; init; }
    public string? Adapter { get; init; }
    public string? Fixture { get; init; }
    public string? Machine { get; init; }
    public string? Action { get; init; }
    public string? Instance { get; init; }
    public string? Actor { get; init; }
    public string? Role { get; init; }
    public Dictionary<string, string>? Args { get; init; }
    /// <summary>The model's prediction for a perform: every instance it expects to change, for a driver that must name what an action creates.</summary>
    public List<PredictedChange>? Expect { get; init; }
    /// <summary>The values this node needs, by the name its binder declares them (<c>self.id</c>); at a reset, all that the parts before gave.</summary>
    public Dictionary<string, JsonNode>? Given { get; init; }
    /// <summary>On reset: who of the product's people plays each actor, by the actor's name.</summary>
    public Dictionary<string, string>? Cast { get; init; }
    /// <summary>On reset: the row of data this pass runs with.</summary>
    public JsonObject? Row { get; init; }
    /// <summary>On advance: how far to move the system's clock, an ISO 8601 duration such as <c>P7D</c>.</summary>
    public string? ClockBy { get; init; }
    /// <summary>On advance: the named instant to move the system's clock to (such as <c>deadline</c>), which the driver resolves for its fixture.</summary>
    public string? ClockTo { get; init; }
    /// <summary>On restore: what the driver answered to a save.</summary>
    public JsonNode? Checkpoint { get; init; }
    /// <summary>On an observe of a driver with the <c>observe-all</c> capability: every instance to look at, in place of <see cref="Machine"/> and <see cref="Instance"/>.</summary>
    public List<Look>? All { get; init; }
}

/// <summary>One of the instances an observe looks at, with what its binder needs for it.</summary>
public sealed record Look(string Machine, string Instance, Dictionary<string, JsonNode>? Given = null);

/// <summary>
/// A step the product is about to take by itself, in the model's words: a thread that stands before it, a job whose turn has come.
/// Leave out the instance or an argument that is not known. A step the model has no name for gets a name of the driver's.
/// </summary>
public sealed record ReadyStep(string Machine, string Action, string? Instance = null, Dictionary<string, string>? Args = null)
{
    public override string ToString() =>
        $"{Machine}.{Action}{(Instance == null ? "" : $" on {Instance}")}{(Args is not { Count: > 0 } ? "" : " with " + string.Join(", ", Args.Select(a => $"{a.Key}={a.Value}")))}";
}

/// <summary>
/// What an instance looks like inside the product: the second reading of an observe. Leave out what was not read. A state
/// is the model's name for it or its <c>observe-as</c>.
/// </summary>
[JsonConverter(typeof(InsideReadingConverter))]
public sealed record InsideReading(string? State = null, Dictionary<string, JsonNode?>? Fields = null)
{
    /// <summary>On the receiving side: the JSON that came as a probe and is none. The reply it came with counts all the same.</summary>
    [JsonIgnore]
    public string? Unreadable { get; init; }
}

/// <summary>Reads a probe of any shape, so that a wrong one never costs the public reading beside it.</summary>
internal sealed class InsideReadingConverter : JsonConverter<InsideReading>
{
    public override InsideReading Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var read = JsonDocument.ParseValue(ref reader);
        var root = read.RootElement;
        var wrong = new InsideReading { Unreadable = root.GetRawText() };
        if (root.ValueKind != JsonValueKind.Object) return wrong;
        string? state = null;
        Dictionary<string, JsonNode?>? fields = null;
        foreach (var p in root.EnumerateObject())
        {
            if (p.Value.ValueKind == JsonValueKind.Null) continue;
            if (p.NameEquals("state"))
            {
                if (p.Value.ValueKind != JsonValueKind.String) return wrong;
                state = p.Value.GetString();
            }
            else if (p.NameEquals("fields"))
            {
                if (p.Value.ValueKind != JsonValueKind.Object) return wrong;
                fields = new(StringComparer.Ordinal);
                foreach (var f in p.Value.EnumerateObject()) fields[f.Name] = JsonNode.Parse(f.Value.GetRawText());
            }
        }
        return new InsideReading(state, fields);
    }

    public override void Write(Utf8JsonWriter writer, InsideReading value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        if (value.State != null) writer.WriteString("state", value.State);
        if (value.Fields != null)
        {
            writer.WriteStartObject("fields");
            foreach (var (name, node) in value.Fields)
            {
                writer.WritePropertyName(name);
                if (node == null) writer.WriteNullValue();
                else node.WriteTo(writer, options);
            }
            writer.WriteEndObject();
        }
        writer.WriteEndObject();
    }
}

public sealed record PredictedChange(string Machine, string Instance, string From, string To);

public sealed record Reply
{
    public int Id { get; init; }
    public required string Result { get; init; }
    public string? Code { get; init; }
    /// <summary>On a refusal: the adapter cannot see the product's code, so the code is not checked (the refusal still is).</summary>
    public bool? Uncoded { get; init; }
    public string? Message { get; init; }
    public string? State { get; init; }
    public Dictionary<string, JsonNode?>? Fields { get; init; }
    /// <summary>On done, and on a reset's ok: what the node gives to those after it, by the name its binder declares (<c>self.id</c>; at a reset <c>ann.session</c>).</summary>
    public Dictionary<string, JsonNode>? Gives { get; init; }
    /// <summary>On an observe: the same instance read inside the product, at the same moment. A difference is reported as a finding and changes no verdict.</summary>
    public InsideReading? Probe { get; init; }
    /// <summary>On an observe of <see cref="Request.All"/>: what an observe of each would be answered, in the order they were asked.</summary>
    public List<Reply>? All { get; init; }
    public List<Artifact>? Artifacts { get; init; }
    public string? Driver { get; init; }
    public List<string>? Adapters { get; init; }
    public List<string>? Capabilities { get; init; }
    /// <summary>On ready: every step of its own the product is about to take, as far as the driver can tell; empty when there is none.</summary>
    public List<ReadyStep>? Ready { get; init; }
    /// <summary>
    /// On hello, from a driver with the <c>ready</c> capability: the actions (<c>Machine.action</c>) it never leaves out of <see cref="Ready"/> when the
    /// product is about to take them, so that their absence means something. It may name actions the model does not have.
    /// </summary>
    public List<string>? ReadyActions { get; init; }
    /// <summary>On hello, from a driver with the <c>checkpoint</c> capability: the format its data is in now, such as the last migration. Data of another format is not restored.</summary>
    public string? DataFormat { get; init; }
    /// <summary>On save: the product's data, or what the driver finds it by. Only a restore reads it.</summary>
    public JsonNode? Checkpoint { get; init; }

    public static Reply Fault(string message) => new() { Result = "fault", Message = message };

    public bool Is(string result) => string.Equals(Result, result, StringComparison.Ordinal);

    /// <summary>On hello: the driver lists the capability.</summary>
    public bool Can(string capability) => Capabilities?.Contains(capability) == true;
}

public interface IDriver : IAsyncDisposable
{
    Task<Reply> SendAsync(Request request, CancellationToken ct = default);
}
