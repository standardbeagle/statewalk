using System.Text;
using System.Text.Json;

namespace Statewalk.Driver;

/// <summary>What a driver implements: the product bindings for one model.</summary>
public interface IDriverHandler
{
    /// <summary>The driver's name, its adapters and its capabilities, for hello.</summary>
    Reply Hello(Request request);

    Task<Reply> ResetAsync(Request request, CancellationToken ct);

    Task<Reply> PerformAsync(Request request, CancellationToken ct);

    Task<Reply> ObserveAsync(Request request, CancellationToken ct);

    /// <summary>
    /// Looks at all the instances of <see cref="Request.All"/> in one request, and answers <c>ok</c> with <see cref="Reply.All"/>. Asked only of a driver that
    /// lists <c>observe-all</c> in its hello capabilities. As it is, it calls <see cref="ObserveAsync"/> for each, which saves the requests;
    /// a driver that can read them all with one question to its product overrides it, and saves those too.
    /// </summary>
    async Task<Reply> ObserveAllAsync(Request request, CancellationToken ct)
    {
        var all = new List<Reply>();
        foreach (var look in request.All!) all.Add(await ObserveAsync(request with { Machine = look.Machine, Instance = look.Instance, Given = look.Given, All = null }, ct));
        return new Reply { Result = "ok", All = all };
    }

    /// <summary>
    /// Says which of its own steps the product is about to take now: answer <c>ok</c> with <see cref="Reply.Ready"/>, empty when there is none. A run
    /// reports one that the model does not have there. Name what the product shows (the pause point a thread stands at), not what the model would
    /// expect. A driver that implements it lists <c>ready</c> in its hello capabilities, and in <see cref="Reply.ReadyActions"/> the actions it never leaves out.
    /// </summary>
    Task<Reply> ReadyAsync(Request request, CancellationToken ct) =>
        Task.FromResult(DriverHost.Unsupported("this driver cannot say which steps are ready"));

    /// <summary>
    /// Time passing (an environment action with a <c>clock</c>): move the system's clock by
    /// <see cref="Request.ClockBy"/> or to <see cref="Request.ClockTo"/> and answer <c>done</c> once the product
    /// has acted on it. A driver that implements it lists <c>clock</c> in its hello capabilities; one whose build
    /// exposes no test clock answers <c>unsupported</c>, and the step is not checked.
    /// </summary>
    Task<Reply> AdvanceAsync(Request request, CancellationToken ct) =>
        Task.FromResult(DriverHost.Unsupported("this driver cannot move the system's clock"));

    /// <summary>
    /// Saves the product's data as it is now: answer <c>ok</c> with <see cref="Reply.Checkpoint"/>, all that <see cref="RestoreAsync"/> needs to
    /// put it back into another reset. A driver that does both lists <c>checkpoint</c> in its hello capabilities and names the format of the data
    /// (<see cref="Reply.DataFormat"/>).
    /// </summary>
    Task<Reply> SaveAsync(Request request, CancellationToken ct) =>
        Task.FromResult(DriverHost.Unsupported("this driver cannot save a checkpoint"));

    /// <summary>Puts back what <see cref="SaveAsync"/> answered (<see cref="Request.Checkpoint"/>), after a reset. The records have the ids they had.</summary>
    Task<Reply> RestoreAsync(Request request, CancellationToken ct) =>
        Task.FromResult(DriverHost.Unsupported("this driver cannot restore a checkpoint"));

    Task ShutdownAsync();
}

/// <summary>
/// The driver side of the protocol: reads one request per line from stdin, answers one reply per line
/// on stdout. An exception from the handler becomes a <c>fault</c> reply; it never ends the loop.
/// Write logs to stderr only: stdout carries protocol lines.
/// </summary>
public static class DriverHost
{
    public static async Task<int> RunAsync(IDriverHandler handler, TextReader? input = null, TextWriter? output = null, CancellationToken ct = default)
    {
        input ??= new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        output ??= new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        try
        {
            string? line;
            while ((line = await input.ReadLineAsync(ct)) != null)
            {
                if (line.Trim().Length == 0) continue;
                Request? request;
                try
                {
                    request = JsonSerializer.Deserialize<Request>(line, Protocol.Json);
                }
                catch (JsonException e)
                {
                    await WriteAsync(output, Reply.Fault($"not a request: {e.Message}"));
                    continue;
                }
                if (request == null) continue;
                Reply reply;
                try
                {
                    reply = request.Op switch
                    {
                        "hello" => request.Protocol == Protocol.Version
                            ? handler.Hello(request)
                            : Reply.Fault($"this driver speaks protocol {Protocol.Version}, not {request.Protocol}"),
                        "reset" => await handler.ResetAsync(request, ct),
                        "perform" => await handler.PerformAsync(request, ct),
                        "advance" => await handler.AdvanceAsync(request, ct),
                        "observe" when request.All != null => await handler.ObserveAllAsync(request, ct),
                        "observe" => await handler.ObserveAsync(request, ct),
                        "ready" => await handler.ReadyAsync(request, ct),
                        "save" => await handler.SaveAsync(request, ct),
                        "restore" => await handler.RestoreAsync(request, ct),
                        "bye" => new Reply { Result = "ok" },
                        _ => Reply.Fault($"unknown op '{request.Op}'"),
                    };
                }
                catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    Console.Error.WriteLine($"driver: {request.Op} failed: {e}");
                    reply = Reply.Fault($"{request.Op}: {e.GetType().Name}: {e.Message}");
                }
                await WriteAsync(output, reply with { Id = request.Id });
                if (request.Op == "bye") break;
            }
        }
        finally
        {
            await handler.ShutdownAsync();
        }
        return 0;
    }

    private static async Task WriteAsync(TextWriter output, Reply reply)
    {
        await output.WriteLineAsync(JsonSerializer.Serialize(reply, Protocol.Json));
        await output.FlushAsync();
    }

    public static Reply Ok(string? state = null) => new() { Result = "ok", State = state };
    public static Reply Done() => new() { Result = "done" };
    public static Reply Refused(string code, string? message = null) => new() { Result = "refused", Code = code, Message = message };

    /// <summary>A refusal whose code the adapter cannot see (a disabled control, a sentence with no code): the refusal is checked, the code is not.</summary>
    public static Reply RefusedUncoded(string code, string? message = null) => new() { Result = "refused", Code = code, Message = message, Uncoded = true };

    /// <summary>
    /// The product holds the call: it neither performed nor refused it. Answer this once that is known (the lock's queue shows
    /// it, the product says so), not after a time that passed without an answer. The next reset has to end the call.
    /// </summary>
    public static Reply Waiting(string? message = null) => new() { Result = "waiting", Message = message };
    public static Reply Unsupported(string message) => new() { Result = "unsupported", Message = message };
}
