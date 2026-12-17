using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Statewalk.Driver;

/// <summary>
/// The driver protocol (version 1): one JSON object per line over the driver's stdin and stdout.
/// Requests carry <c>id</c> and <c>op</c> (hello, reset, perform, advance, observe, bye); each reply echoes the
/// id and carries <c>result</c>. <c>advance</c> is an environment step that is time passing (the model's
/// <c>clock</c>): the driver moves the system's clock by <c>clockBy</c> or to <c>clockTo</c> and answers once
/// the product has acted on it. It is sent only to a driver whose hello lists the <c>clock</c> capability.
/// A reset may answer <c>unsupported</c> when the build cannot set up the fixture: its scenarios are not checked.
/// <list type="bullet">
/// <item><c>ok</c> for hello, reset and observe (observe adds <c>state</c> and the instance's data as
/// <c>fields</c>: a field it leaves out is not checked);</item>
/// <item><c>done</c>: the product performed the action; its <c>fields</c> carry the values the model
/// declares with <c>report</c> (read as <c>reported.NAME</c>);</item>
/// <item><c>refused</c>: the product refused it, with its <c>code</c> and <c>message</c>; <c>uncoded</c> true
/// when the adapter cannot see the product's code (a disabled control, a page that shows only a sentence),
/// so the code is not checked;</item>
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
    /// <summary>On advance: how far to move the system's clock, an ISO 8601 duration such as <c>P7D</c>.</summary>
    public string? ClockBy { get; init; }
    /// <summary>On advance: the named instant to move the system's clock to (such as <c>deadline</c>), which the driver resolves for its fixture.</summary>
    public string? ClockTo { get; init; }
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
    public List<Artifact>? Artifacts { get; init; }
    public string? Driver { get; init; }
    public List<string>? Adapters { get; init; }
    public List<string>? Capabilities { get; init; }

    public static Reply Fault(string message) => new() { Result = "fault", Message = message };

    public bool Is(string result) => string.Equals(Result, result, StringComparison.Ordinal);
}

public interface IDriver : IAsyncDisposable
{
    Task<Reply> SendAsync(Request request, CancellationToken ct = default);
}
