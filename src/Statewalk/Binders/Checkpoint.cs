using System.Text.Json;
using System.Text.Json.Nodes;

namespace Statewalk.Binders;

/// <summary>
/// What a checkpoint was made from: the model's text, the binder that walked there, what the application is built to and the format of its
/// data. When one of them is another now, the state it holds may be one the application no longer gets into by itself.
/// </summary>
public sealed record CheckpointSource(string Model, string Binder, string Build, string DataFormat)
{
    /// <summary>What has changed since, in words; empty when nothing has.</summary>
    public IReadOnlyList<string> ChangedIn(CheckpointSource now) =>
    [
        .. Model == now.Model ? [] : new[] { "the model" },
        .. Binder == now.Binder ? [] : new[] { "the binder that made it" },
        .. Build == now.Build ? [] : new[] { "the application's build" },
        .. DataFormat == now.DataFormat ? [] : new[] { $"the format of the data (it was '{DataFormat}' and is '{now.DataFormat}')" },
    ];
}

/// <summary>The product's data in one state, as its driver saved it, and the identities of its records (<c>o1.id</c>).</summary>
public sealed record SavedState(JsonNode Data, IReadOnlyDictionary<string, JsonNode> Given);

/// <summary>The states a page starts from, each saved after the flow was walked there. Written by a run alone: a file changed since is not read.</summary>
public sealed record Checkpoint(CheckpointSource Source, IReadOnlyDictionary<string, SavedState> States)
{
    private const string Schema = "statewalk.checkpoint/1";

    public string Write()
    {
        var body = Body();
        return new JsonObject { ["schema"] = Schema, ["digest"] = Evidence.Sha(body.ToJsonString()), ["body"] = body }.ToJsonString();
    }

    private JsonObject Body() => new()
    {
        ["source"] = JsonSerializer.SerializeToNode(Source),
        ["states"] = new JsonObject(States.Select(s => KeyValuePair.Create(s.Key, (JsonNode?)new JsonObject
        {
            ["data"] = s.Value.Data.DeepClone(),
            ["given"] = new JsonObject(s.Value.Given.Select(g => KeyValuePair.Create(g.Key, (JsonNode?)g.Value.DeepClone()))),
        }))),
    };

    /// <summary>The checkpoint in a text, or null when it is none, or not as a run wrote it.</summary>
    public static Checkpoint? Read(string text)
    {
        try
        {
            if (JsonNode.Parse(text) is not JsonObject o || o["schema"]?.GetValue<string>() != Schema || o["body"] is not JsonObject body) return null;
            if (o["digest"]?.GetValue<string>() != Evidence.Sha(body.ToJsonString())) return null;
            return new Checkpoint(body["source"].Deserialize<CheckpointSource>()!, body["states"]!.AsObject().ToDictionary(s => s.Key,
                s => new SavedState(s.Value!["data"]!, s.Value["given"]!.AsObject().ToDictionary(g => g.Key, g => g.Value!, StringComparer.Ordinal)), StringComparer.Ordinal));
        }
        catch (Exception e) when (e is JsonException or NullReferenceException or InvalidOperationException)
        {
            return null;
        }
    }
}
