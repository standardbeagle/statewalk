using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Statewalk.Driver;
using Statewalk.Engine;
using Statewalk.Runner;

namespace Statewalk.Serve;

/// <summary>A driver that said hello, and what it can do beyond what every driver does.</summary>
public sealed record StartedDriver(IDriver Driver, bool Clock, bool ObserveAll = false, IReadOnlyList<string>? Ready = null);

/// <summary>
/// Serves scenarios over testwalk's driver protocol (JSON lines: hello, list, run, bye), so a test runner can list them, pick,
/// order, cut and resume them. Towards the runner this is the driver; towards the product it runs a statewalk driver.
/// <para>
/// Every scenario stands alone: it starts from a reset, and with refusals on it tries every one on its way, because a ledger
/// shared with others would let a scenario that failed at a refusal pass when it is run again.
/// </para>
/// <para>
/// One product driver is up at a time. It is kept for the scenarios of the same model and replaced when another model's turn
/// comes, or when it answered with a fault: what a driver says after a fault may belong to an earlier request.
/// How a driver ended counts for the request during which it was replaced, and for the exit code when no reply is left to say it.
/// </para>
/// </summary>
public sealed class ScenarioServer(IReadOnlyList<ServedModel> models, RunOptions options, Func<ServedModel, Task<StartedDriver>> start,
    bool parallel = false, Func<string, IReadOnlyList<string>>? repro = null, TextWriter? log = null) : IAsyncDisposable
{
    public const int Version = 1;

    /// <summary>
    /// How many scenarios of a model make a group when several servers may run. A runner never splits a group, so a whole model
    /// in one could not be shared out; with none, scenarios it has no times for yet would each get a server of their own.
    /// </summary>
    public const int PartSize = 50;

    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Passes everything on and remembers a fault.</summary>
    private sealed class Watched(IDriver driver) : IDriver
    {
        private bool _faulted;

        public bool Spent => _faulted || driver is IDriverLifetime { HasExited: true };

        public async Task<Reply> SendAsync(Request request, CancellationToken ct = default)
        {
            // Until it has answered, and when the wait ends without an answer, what it says next may belong to this request.
            var before = _faulted;
            _faulted = true;
            var reply = await driver.SendAsync(request, ct);
            _faulted = before || reply.Is("fault");
            return reply;
        }

        public string? EndFault => (driver as IDriverLifetime)?.EndFault;

        public ValueTask DisposeAsync() => driver.DisposeAsync();
    }

    private (ServedModel Model, Watched Driver, StartedDriver Started)? _up;
    private string _root = Environment.CurrentDirectory;

    /// <summary>A driver ended with a fault, and neither a reply nor the exit code has said so yet.</summary>
    private bool _endFault;

    /// <summary>The refusals the driver could not attempt that were already told.</summary>
    private readonly HashSet<string> _unattempted = new(StringComparer.Ordinal);

    /// <summary>Answers requests until <c>bye</c> or the end of the input. Returns 0, 2 for a line that is no request, or 3 when a driver ended with a fault that no reply told.</summary>
    public async Task<int> ServeAsync(TextReader input, TextWriter output, CancellationToken ct = default)
    {
        async Task Send(JsonObject reply)
        {
            await output.WriteLineAsync(reply.ToJsonString(Json).AsMemory(), ct).WaitAsync(ct);
            await output.FlushAsync(ct).WaitAsync(ct);
        }
        // A read of standard input that has begun does not end by the token.
        while (await input.ReadLineAsync(ct).AsTask().WaitAsync(ct) is { } line)
        {
            if (line.Trim().Length == 0) continue;
            int id;
            string? op;
            JsonObject request;
            try
            {
                request = JsonNode.Parse(line) as JsonObject ?? throw new JsonException("not a JSON object");
                id = request["id"]?.GetValue<int>() ?? throw new JsonException("no id");
                op = request["op"]?.GetValue<string>();
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
            {
                log?.WriteLine($"statewalk serve: a line that is no request ({e.Message})");
                return Program.ExitInput;
            }
            if (op == "bye") break;
            try
            {
                switch (op)
                {
                    case "hello":
                        await Send(Hello(id, request));
                        break;
                    case "list":
                        await Send(List(id));
                        break;
                    case "run":
                        await Send(await RunAsync(id, request, Send, ct));
                        break;
                    default:
                        await Send(new JsonObject { ["id"] = id, ["op"] = "unsupported", ["message"] = $"no op '{op}'" });
                        break;
                }
            }
            // Past the memory bound the process ends, as every command does: asked again, it would search as far again.
            catch (Exception e) when (e is not (OperationCanceledException or SearchBoundException))
            {
                await Send(new JsonObject { ["id"] = id, ["op"] = "error", ["message"] = e.Message });
            }
        }
        return await EndAsync() ? Program.ExitFault : Program.ExitPass;
    }

    private JsonObject Hello(int id, JsonObject request)
    {
        var protocol = request["protocol"]?.GetValue<int>() ?? Version;
        if (protocol != Version) throw new InvalidOperationException($"the test runner speaks protocol {protocol}; statewalk serve speaks {Version}");
        if (request["root"]?.GetValue<string>() is { Length: > 0 } root) _root = root;
        string[] can = parallel ? ["list", "run", "parallel"] : ["list", "run"];
        return new JsonObject
        {
            ["id"] = id,
            ["op"] = "hello",
            ["driver"] = "statewalk",
            ["version"] = Program.Version,
            ["protocol"] = Version,
            ["capabilities"] = new JsonArray([.. can.Select(c => (JsonNode)c)]),
        };
    }

    private JsonObject List(int id) => new()
    {
        ["id"] = id,
        ["op"] = "list",
        ["tests"] = new JsonArray([.. models.SelectMany(Listed)]),
    };

    private IEnumerable<JsonNode> Listed(ServedModel m)
    {
        var tests = m.Scenarios.Select((s, k) => (JsonNode)Listed(m, s, parallel ? $"{m.Name} {k / PartSize + 1}" : m.Name)).ToList();
        foreach (var name in m.LeftOut) log?.WriteLine($"not for binder {m.Binder!.Name}: {name}");
        return tests;
    }

    private JsonObject Listed(ServedModel m, ServedScenario s, string group)
    {
        var o = new JsonObject { ["id"] = s.Id, ["name"] = s.Scenario.Name, ["suite"] = $"{m.Name}/{s.Feature}", ["group"] = group, ["inputs"] = s.Inputs };
        // Relative to the repository, as the runner's list of changed files is; a file outside it is in no such list.
        var file = Path.GetRelativePath(_root, s.File);
        if (!Path.IsPathRooted(file) && file != ".." && !file.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            o["file"] = file.Replace(Path.DirectorySeparatorChar, '/');
        return o;
    }

    private async Task<JsonObject> RunAsync(int id, JsonObject request, Func<JsonObject, Task> send, CancellationToken ct)
    {
        var exit = Program.ExitPass;
        foreach (var test in (request["ids"] as JsonArray ?? throw new InvalidOperationException("run without ids")).Select(x => x!.GetValue<string>()).ToList())
        {
            var e = new JsonObject { ["id"] = id, ["op"] = "event", ["test"] = test };
            if (Find(test) is not { } found)
            {
                // The list was made of other models or scenarios than these: loud, never left out.
                e["outcome"] = "fail";
                e["message"] = "there is no scenario of this id (any more)";
                exit = Program.ExitFailures;
            }
            else
            {
                var (r, text) = await RunOneAsync(found.Model, found.Scenario, ct);
                // A runner shows no message of a pass, so a scenario whose expected refusals the driver could not all attempt is no pass here.
                e["outcome"] = r.Outcome switch { Outcome.Passed when r.NotChecked is not { Count: > 0 } => "pass", Outcome.Passed or Outcome.NotChecked => "skip", _ => "fail" };
                e["seconds"] = Math.Round(r.Duration.TotalSeconds, 3);
                if (Message(r) is { } message) e["message"] = message;
                if (r.Outcome != Outcome.Passed) e["output"] = text;
                if (repro?.Invoke(test) is { } argv) e["repro"] = new JsonArray([.. argv.Select(a => (JsonNode)a)]);
                if (r.Outcome == Outcome.Failed || r.Outcome == Outcome.Error && exit == Program.ExitPass)
                    exit = r.Outcome == Outcome.Failed ? Program.ExitFailures : Program.ExitFault;
            }
            await send(e);
            // Now rather than when the next scenario needs another: how it ends then belongs to the request it failed in.
            if (_up is { Driver.Spent: true }) await EndDriverAsync();
        }
        if (TakeEndFault() && exit == Program.ExitPass) exit = Program.ExitFault;
        return new JsonObject { ["id"] = id, ["op"] = "done", ["exitCode"] = exit };
    }

    /// <summary>The scenario of this id. Only a model whose name the id begins with is asked for its scenarios.</summary>
    public (ServedModel Model, ServedScenario Scenario)? Find(string id)
    {
        foreach (var m in models.Where(m => id.StartsWith(m.Name + "/", StringComparison.Ordinal)))
            if (m.Scenarios.FirstOrDefault(s => s.Id == id) is { } s) return (m, s);
        return null;
    }

    /// <summary>Runs one scenario on the driver that is up, or on a new one; returns its result and what a serial run would have printed.</summary>
    public async Task<(ScenarioResult Result, string Text)> RunOneAsync(ServedModel m, ServedScenario s, CancellationToken ct = default)
    {
        if (_up is { } up && (up.Model != m || up.Driver.Spent)) await EndDriverAsync();
        if (_up == null)
        {
            var started = await start(m);
            _up = (m, new Watched(started.Driver), started);
        }
        var text = new StringWriter();
        var coverage = new Coverage { Adapter = m.Adapter };
        var run = options with { Adapter = m.Adapter, Binder = m.Binder, Clock = _up.Value.Started.Clock, ObserveAll = _up.Value.Started.ObserveAll, Ready = _up.Value.Started.Ready };
        var r = await new ScenarioRunner(m.Model, _up.Value.Driver, run, coverage, text).RunAsync(s.Scenario, ct);
        text.WriteLine(Reports.Text(r));
        foreach (var refusal in coverage.Unsupported.Concat(coverage.WaitsUnsupported).Where(k => _unattempted.Add($"{m.Name}: {k}")).Order(StringComparer.Ordinal))
            log?.WriteLine($"not checked: {m.Name}: the driver cannot attempt {refusal}");
        // The runner shows nothing of a pass, and this finding leaves the verdict alone.
        foreach (var d in r.Disagreements) log?.WriteLine($"{s.Id}: {d}");
        return (r, text.ToString());
    }

    /// <summary>One line that says what differed first, then how to get there; null when there is nothing to say.</summary>
    private static string? Message(ScenarioResult r)
    {
        if (r.Failure is not { } f)
            return r.NotChecked is { Count: > 0 } n ? $"{n.Count} {(r.Performed is [.., var last] && last.Contains("(has to wait)") ? "attempt" : "refusal")}{(n.Count == 1 ? "" : "s")} not checked: {string.Join("; ", n)}" : null;
        var what = f.Mismatches.Count > 0 ? string.Join(", ", f.Mismatches.Select(m => $"{m.Instance} expected {m.Expected}, observed {m.Observed}")) : f.Message;
        var path = r.Outcome == Outcome.Failed && f.ShortestPath.Count > 0 ? f.ShortestPath : f.Path;
        // The protocol has no word for "nothing is known": it fails, and says that the product was not judged.
        return (r.Outcome == Outcome.Error ? "not judged, the driver failed: " : "") + $"{f.Kind}: {what}"
               + (path.Count > 0 ? $"; path: {string.Join(" → ", path)}" : "") + (f.AtStep == null ? "" : $" ({f.AtStep})");
    }

    /// <summary>Ends the driver that is up. Returns whether a driver ended with a fault that no reply has told; the log says which.</summary>
    public async Task<bool> EndAsync()
    {
        await EndDriverAsync();
        return TakeEndFault();
    }

    private async Task EndDriverAsync()
    {
        if (_up is not { } up) return;
        _up = null;
        await up.Driver.DisposeAsync();
        if (up.Driver.EndFault is not { } fault) return;
        _endFault = true;
        log?.WriteLine($"statewalk serve: {up.Model.Name}: {fault}");
    }

    private bool TakeEndFault()
    {
        var was = _endFault;
        _endFault = false;
        return was;
    }

    public async ValueTask DisposeAsync() => await EndDriverAsync();
}
