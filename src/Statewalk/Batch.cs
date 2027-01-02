using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Statewalk;

/// <summary>
/// One command after another in one process, which saves the start of a process for each (docs/cli.md, "Several commands in one
/// process"). A line <c>{"args":[...]}</c> is answered with one line that has the exit code and the output of that command line
/// run as a process of its own. The next line is read only then.
/// <para>
/// It stays on the thread it was called on, the main one, whose stack is the one a command has in a process of its own: a pool
/// thread's can be smaller, and a model that is checked there would overflow here. So a command that awaits something is not for it.
/// </para>
/// </summary>
/// <param name="command">Runs one command line, which writes to <see cref="Console"/>, and gives its exit code.</param>
/// <param name="refuse">Says on <see cref="Console"/> why a command line is not run, and gives its exit code.</param>
internal sealed class Batch(Func<string[], int> command, Func<string[], string, int> refuse)
{
    /// <summary>Those that start other processes or wait for somebody, and batch itself, whose input this is.</summary>
    private static readonly string[] Refused = ["run", "tlc", "serve", "spaces", "batch"];

    /// <summary>What may be left of a command before it is worth collecting: a small check leaves less.</summary>
    private const long Leftover = 64L * 1024 * 1024;

    public void Run(TextReader input, TextWriter output)
    {
        while (input.ReadLine() is { } line)
        {
            output.WriteLine(Answer(line).ToJsonString());
            output.Flush();
            // A search's bound counts what the process holds and, by default, what the machine has free. Checking the bound collects
            // the garbage of earlier commands before it fails one, but the default bound would be smaller for it. This also gives the
            // memory back while the caller has nothing to run.
            if (GC.GetTotalMemory(false) > Leftover) GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        }
    }

    /// <summary>An exception the command line does not turn into an exit code is not caught: it ends the process, as it would have ended the command's own.</summary>
    private JsonObject Answer(string line)
    {
        var (stdout, stderr) = (Console.Out, Console.Error);
        using var said = new StringWriter();
        using var errors = new StringWriter();
        Console.SetOut(said);
        Console.SetError(errors);
        try
        {
            var exit = ArgsOf(line) is not { } args ? refuse([], "batch takes lines like {\"args\":[\"check\",\"model.kdl\"]}, and this is none")
                : args.Length > 0 && Refused.Contains(args[0]) ? refuse(args, $"batch does not run '{args[0]}': run it as a process of its own")
                : command(args);
            return new JsonObject { ["schema"] = "statewalk.batch/1", ["exitCode"] = exit, ["stdout"] = said.ToString(), ["stderr"] = errors.ToString() };
        }
        finally
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
        }
    }

    /// <summary>The command line of a line; null when it has none.</summary>
    private static string[]? ArgsOf(string line)
    {
        try
        {
            using var json = JsonDocument.Parse(line);
            return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("args", out var args) && args.ValueKind == JsonValueKind.Array
                && args.EnumerateArray().All(a => a.ValueKind == JsonValueKind.String) ? [.. args.EnumerateArray().Select(a => a.GetString()!)] : null;
        }
        // The second is a string that is no text: half of a surrogate pair.
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}
