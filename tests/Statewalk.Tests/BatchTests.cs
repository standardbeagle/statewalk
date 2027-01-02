using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace Statewalk.Tests;

/// <summary>`statewalk batch` as a caller has it: a real process, and the same command lines each in a process of its own.</summary>
public sealed class BatchTests : IDisposable
{
    private sealed record Answer(int Exit, string Out, string Err);

    private readonly string _dir = Directory.CreateTempSubdirectory("statewalk-batch-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Write(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>What a command by itself writes in: on Windows the console's code page, which has no dash as long as the one in the usage text.</summary>
    private static readonly Encoding Alones = Console.OutputEncoding;

    private static Process Start(Encoding output, params string[] args)
    {
        var tool = Path.Combine(Models.RepoRoot, "src", "Statewalk", "bin", AppContext.BaseDirectory.Contains("Release") ? "Release" : "Debug", "net10.0", "Statewalk.dll");
        return Process.Start(new ProcessStartInfo("dotnet", [tool, .. args])
        {
            WorkingDirectory = Models.RepoRoot, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = output, StandardErrorEncoding = output,
        })!;
    }

    private static async Task<Answer> Alone(params string[] args)
    {
        using var p = Start(Alones, args);
        p.StandardInput.Close();
        var (o, e) = (p.StandardOutput.ReadToEndAsync(), p.StandardError.ReadToEndAsync());
        await p.WaitForExitAsync();
        return new(p.ExitCode, await o, await e);
    }

    private static string Line(params string[] args) => new JsonObject { ["args"] = new JsonArray([.. args.Select(a => (JsonNode)a)]) }.ToJsonString();

    /// <summary>Sends each line only when the one before it is answered, so an answer that is held back fails the test.</summary>
    private static async Task<List<Answer>> Batch(params string[] lines)
    {
        using var p = Start(Encoding.UTF8, "batch");
        try
        {
            var errors = p.StandardError.ReadToEndAsync();
            var answers = new List<Answer>();
            foreach (var line in lines)
            {
                await p.StandardInput.WriteLineAsync(line);
                await p.StandardInput.FlushAsync();
                var said = await p.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromMinutes(1));
                Assert.True(said != null, $"no answer to {line}");
                var j = JsonNode.Parse(said)!;
                Assert.Equal("statewalk.batch/1", j["schema"]!.GetValue<string>());
                answers.Add(new(j["exitCode"]!.GetValue<int>(), j["stdout"]!.GetValue<string>(), j["stderr"]!.GetValue<string>()));
            }
            p.StandardInput.Close();
            Assert.Equal("", await p.StandardOutput.ReadToEndAsync());
            await p.WaitForExitAsync();
            Assert.Equal((0, ""), (p.ExitCode, await errors));
            return answers;
        }
        finally
        {
            if (!p.HasExited) p.Kill();
        }
    }

    [Fact]
    public async Task Each_answer_is_that_of_a_process_of_its_own()
    {
        var passing = Write("timer.kdl", Timer.Text);
        var violating = Write("violating.kdl", Models.Invitation.Replace("count(Invitation, Current) <= 1", "count(Invitation, Current) <= 0"));
        var unreadable = Write("unreadable.kdl", "model \"é\" {{{");
        var (made, features) = (Path.Combine(_dir, "made"), Path.Combine(_dir, "features"));
        // A command with --json goes before one without it, and one that fails before one that does not.
        (int Exit, string[] Args)[] commands =
        [
            (0, ["check", passing, "--out", made, "--json"]),
            (0, ["check", passing, "--out", made]),
            (1, ["check", violating, "--out", made, "--json"]),
            (1, ["check", violating, "--out", made]),
            (2, ["check", unreadable, "--out", made, "--json"]),
            (2, ["check", unreadable, "--out", made]),
            (0, ["gen", passing, "--out", features, "--json"]),
            (0, ["gen", passing, "--out", features]),
            (2, ["check", Path.Combine(_dir, "missing.kdl")]),
            (2, ["check", passing, "--no-such-option"]),
            (3, ["check", passing, "--out", passing]),
            (0, ["contract", "samples/order/order.kdl"]),
            (0, ["--version"]),
            (2, ["no-such-command"]),
            (2, []),
            (0, ["check", passing, "--out", made]),
        ];

        var alone = new List<Answer>();
        foreach (var (exit, args) in commands)
        {
            alone.Add(await Alone(args));
            Assert.True(exit == alone[^1].Exit, $"{string.Join(' ', args)}: exit {alone[^1].Exit}\n{alone[^1].Err}");
        }
        var files = Files();
        Directory.Delete(made, true);
        Directory.Delete(features, true);

        var together = await Batch([.. commands.Select(c => Line(c.Args))]);
        Assert.Equal(alone, together.Select(a => new Answer(a.Exit, AsAlone(a.Out), AsAlone(a.Err))));
        Assert.Equal(files, Files());

        static string AsAlone(string text) => Alones.GetString(Alones.GetBytes(text));
        List<(string, string)> Files() => [.. new[] { made, features }.SelectMany(d => Directory.GetFiles(d)).Order(StringComparer.Ordinal).Select(f => (f, File.ReadAllText(f)))];
    }

    [Fact]
    public async Task What_it_does_not_run_is_answered_with_2_and_the_next_command_runs()
    {
        string[] others = ["run", "tlc", "serve", "spaces", "batch"];
        string[] bad = ["", "check", "[]", "null", "{}", """{"args":"check"}""", """{"args":["check",1]}""", """{"args":["\ud800"]}"""];
        var answers = await Batch([.. others.Select(c => Line(c, "model.kdl")), .. bad, Line("run", "model.kdl", "--json"), Line("--version")]);

        foreach (var (command, answer) in others.Zip(answers)) Assert.Equal(new(2, "", $"statewalk: batch does not run '{command}': run it as a process of its own{Environment.NewLine}"), answer);
        foreach (var answer in answers.Skip(others.Length).Take(bad.Length))
        {
            Assert.Equal((2, ""), (answer.Exit, answer.Out));
            Assert.StartsWith("statewalk: batch takes lines like ", answer.Err);
        }
        var error = JsonNode.Parse(answers[^2].Out)!;
        Assert.Equal(("statewalk.error/1", "usage"), (error["schema"]!.GetValue<string>(), error["kind"]!.GetValue<string>()));
        Assert.Equal(await Alone("--version"), answers[^1]);
    }

    /// <summary>--memory bounds the whole process, and here that is one that has held more than the bound for somebody else.</summary>
    [Fact]
    public async Task What_an_earlier_command_held_does_not_count_against_the_memory_of_the_next()
    {
        // 4^8 states: more than the small check may hold, all of it garbage by then.
        var large = Write("large.kdl", "model \"large\"\nfixture \"f\"\nactor \"a\" role=\"r\"\nmachine \"M\" {\n  state \"A\" initial=#true\n  state \"B\"\n  state \"C\"\n  state \"D\"\n"
            + string.Concat("ABCD".Select((s, i) => $"  action \"to{i}\" {{\n    move from=\"{s}\" to=\"{"BCDA"[i]}\"\n    roles \"r\"\n  }}\n"))
            + string.Concat(Enumerable.Range(0, 8).Select(i => $"  instance \"i{i}\"\n")) + "}\n");
        var small = Line("check", Write("timer.kdl", Timer.Text), "--out", _dir, "--memory", "16m");

        var answers = await Batch(Line("check", large, "--out", _dir), Line("check", large, "--out", _dir, "--memory", "16m"), small);

        Assert.Equal([0, 4, 0], answers.Select(a => a.Exit));
    }

    [Fact]
    public async Task A_command_over_its_memory_bound_fails_alone()
    {
        var (timer, order, binders) = (Write("timer.kdl", Timer.Text), "samples/order/order.kdl", "samples/order/binders.kdl");
        var grid = Write("grid.kdl", SameOutputTests.Grid(9));
        var plan = Path.Combine(_dir, "plan.json");

        var answers = await Batch(Line("plan", grid, "--out", plan, "--memory", "64m"), Line("plan", timer, "--out", plan), Line("gen", grid, "--out", _dir, "--memory", "64m", "--json"),
            Line("place", order, "--binders", binders), Line("check", timer, "--out", _dir));

        // No binder of the sample has run, which place reports as a failure.
        Assert.Equal([4, 0, 4, 1, 0], answers.Select(a => a.Exit));
        Assert.StartsWith("statewalk: grid: the search needs more memory than its bound of 64 MB; ", answers[0].Err);
        Assert.Equal("memory", JsonNode.Parse(answers[2].Out)!["kind"]!.GetValue<string>());
    }

    [Fact]
    public async Task It_takes_no_command_of_its_own_command_line()
    {
        var answer = await Alone("batch", "check");
        Assert.Equal((2, ""), (answer.Exit, answer.Out));
        Assert.Contains("stdin", answer.Err);
    }
}
