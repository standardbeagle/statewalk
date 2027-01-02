using System.Text.Json.Nodes;
using Statewalk.Binders;
using Statewalk.Engine;
using Statewalk.Gen;
using Statewalk.Traces;

namespace Statewalk.Tests;

[CollectionDefinition("console", DisableParallelization = true)]
public class ConsoleCollection;

/// <summary>The command line's stable surface: exit codes 0/1/2/3/4 and one JSON object per --json command.</summary>
[Collection("console")]
public class CliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("statewalk-cli-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Write(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    internal static async Task<(int Exit, string Out)> Cli(params string[] args)
    {
        var stdout = Console.Out;
        var stderr = Console.Error;
        var o = new StringWriter();
        Console.SetOut(o);
        Console.SetError(new StringWriter());
        try
        {
            return (await Program.Main(args), o.ToString());
        }
        finally
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
        }
    }

    private static JsonNode Json(string text) => JsonNode.Parse(text) ?? throw new InvalidOperationException("no JSON");

    [Fact]
    public async Task Version_and_help()
    {
        var (exit, text) = await Cli("--version");
        Assert.Equal(0, exit);
        Assert.StartsWith("statewalk 1.", text);
        var (jexit, json) = await Cli("--version", "--json");
        Assert.Equal(0, jexit);
        Assert.Equal("statewalk.version/1", Json(json)["schema"]!.GetValue<string>());
        Assert.Equal(2, (await Cli()).Exit);
    }

    [Fact]
    public async Task Check_passes_0_and_reports_data_exploration_in_json()
    {
        var model = Write("timer.kdl", Timer.Text);
        var (exit, text) = await Cli("check", model, "--out", Path.Combine(_dir, "out"), "--json");
        Assert.Equal(0, exit);
        var j = Json(text);
        Assert.Equal("statewalk.check/1", j["schema"]!.GetValue<string>());
        Assert.True(j["ok"]!.GetValue<bool>());
        Assert.True(j["data"]!["states"]!.GetValue<int>() > j["states"]!.GetValue<int>());
        Assert.Equal(5 + 3 + 5, j["targets"]!["params"]!.GetValue<int>());
        Assert.True(File.Exists(Path.Combine(_dir, "out", "timer.tla")));
    }

    [Fact]
    public async Task Check_without_out_writes_to_the_cache_and_nothing_to_the_current_folder()
    {
        var here = Directory.GetCurrentDirectory();
        var xdg = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        var checkout = Directory.CreateDirectory(Path.Combine(_dir, "checkout")).FullName;
        var other = Directory.CreateDirectory(Path.Combine(_dir, "other")).FullName;
        foreach (var d in new[] { checkout, other }) File.WriteAllText(Path.Combine(d, "timer.kdl"), Timer.Text);
        try
        {
            Environment.SetEnvironmentVariable("XDG_CACHE_HOME", Path.Combine(_dir, "cache"));
            var folders = new HashSet<string>();
            foreach (var d in new[] { checkout, other })
            {
                Directory.SetCurrentDirectory(d);
                var (exit, text) = await Cli("check", "timer.kdl", "--json");
                Assert.Equal(0, exit);
                var files = Json(text)["files"]!.AsArray().Select(f => f!.GetValue<string>()).ToList();
                Assert.All(files, f => Assert.True(File.Exists(f) && f.StartsWith(Path.Combine(_dir, "cache", "statewalk"), StringComparison.Ordinal), f));
                Assert.Equal([Path.Combine(d, "timer.kdl")], Directory.GetFileSystemEntries(d));
                folders.Add(Path.GetDirectoryName(files[0])!);
            }
            Assert.Equal(2, folders.Count);     // the same model name in two checkouts
        }
        finally
        {
            Directory.SetCurrentDirectory(here);
            Environment.SetEnvironmentVariable("XDG_CACHE_HOME", xdg);
        }
    }

    [Fact]
    public async Task Check_exits_1_on_a_data_violation()
    {
        var model = Write("bad.kdl", Timer.Text.Replace("add \"minutes\" \"param.elapsed\" cap=1440", "add \"minutes\" \"param.elapsed\""));
        var (exit, text) = await Cli("check", model, "--out", Path.Combine(_dir, "out"), "--json");
        Assert.Equal(1, exit);
        var v = Json(text)["violations"]!.AsArray().Single()!;
        Assert.Equal(("day-cap", "e1"), (v["rule"]!.GetValue<string>(), v["instance"]!.GetValue<string>()));
    }

    /// <summary>What a command wrote to stderr as well.</summary>
    private static async Task<(int Exit, string Out, string Err)> CliWithErrors(params string[] args)
    {
        var (stdout, stderr) = (Console.Out, Console.Error);
        var (o, e) = (new StringWriter(), new StringWriter());
        Console.SetOut(o);
        Console.SetError(e);
        try
        {
            return (await Program.Main(args), o.ToString(), e.ToString());
        }
        finally
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
        }
    }

    [Theory]
    [InlineData("check")]
    [InlineData("gen")]
    [InlineData("plan")]
    public async Task A_search_past_its_memory_bound_exits_4_and_says_how_far_it_got(string command)
    {
        // 200,000 states with nine steps each: several times the bound, which has room for the tests' own memory.
        var (model, made) = (Write("grid.kdl", SameOutputTests.Grid(9)), Path.Combine(_dir, "made"));
        var (exit, text, error) = await CliWithErrors(command, model, "--out", made, "--memory", "150m");
        Assert.Equal(4, exit);
        Assert.Empty(text);
        Assert.Matches(@"^statewalk: grid: the search needs more memory than its bound of 150 MB; it reached [1-9]\d{2,} states and explored [1-9]\d{2,} of them", error);
        Assert.Single(error.TrimEnd().Split('\n'));
        Assert.False(File.Exists(made) || Directory.Exists(made) && Directory.EnumerateFileSystemEntries(made).Any());

        var (jexit, json) = await Cli(command, model, "--out", made, "--memory", "150m", "--json");
        Assert.Equal(4, jexit);
        var j = Json(json);
        Assert.Equal(("statewalk.error/1", 4, "memory"), (j["schema"]!.GetValue<string>(), j["exitCode"]!.GetValue<int>(), j["kind"]!.GetValue<string>()));
        Assert.Matches(@"grid: .* 150 MB; it reached \d+ states", j["message"]!.GetValue<string>());
    }

    /// <summary>The tests themselves hold more than this bound, so the first search of each command ends at it, before any driver is started.</summary>
    [Fact]
    public async Task Every_command_that_searches_ends_at_its_memory_bound()
    {
        var (timer, order, signIn) = (Write("timer.kdl", Timer.Text), Models.Sample("samples/order/order.kdl"), Models.Sample("samples/sign-in/sign-in.kdl"));
        var scenarios = Write("s.feature", "Scenario: x\n  Do start on e1 as olive\n");
        var trace = Write("t.jsonl", """{"sees": ["Order.*", "Order"]}""" + "\n" + """{"action": "submit", "id": "o-1", "role": "customer"}""" + "\n");
        var (made, marker) = (Path.Combine(_dir, "made"), Path.Combine(_dir, "started"));
        var driver = $"touch {marker}";
        var binders = Write("binders.kdl", System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(Models.Sample("samples/order/binders.kdl")), "driver=\"[^\"]*\"", $"driver=\"{driver.Replace("\\", "\\\\")}\""));
        string[][] commands =
        [
            ["check", timer, "--out", made],
            ["gen", timer, "--out", made],
            ["gen", order, "--binders", binders, "--binder", "api", "--out", made],
            ["plan", timer, "--out", made + ".json"],
            ["run", timer, scenarios, "--driver", driver],
            ["run", order, "--binders", binders],
            ["run", order, "--binders", binders, "--binder", "api"],
            ["run", order, "--binders", binders, "--page", "my-order"],
            ["run", signIn, "--variants", "--driver", driver],
            ["place", order, "--binders", binders],
            ["spaces", Models.Sample("samples/spaces/spaces.kdl"), "--out", made],
            ["spaces", Models.Sample("samples/spaces/spaces.kdl"), "--estimate", "--out", made],
            ["explain", order, trace],
            ["serve", timer, "--driver", driver, "--only", "timer/transitions/x"],
            ["serve", order, "--binders", binders, "--binder", "api", "--only", "order@api/binder-api/x"],
        ];
        foreach (var command in commands)
        {
            var (exit, text, error) = await CliWithErrors([.. command, "--memory", "1m"]);
            Assert.True(exit == 4, $"{string.Join(' ', command)}: exit {exit}\n{error}");
            Assert.Empty(text);
            Assert.Matches(@"^statewalk: \S+: the search needs more memory than its bound of 1 MB; it reached \d+ states and explored \d+ of them \(--memory SIZE sets the bound\)\r?\n$", error);

            if (command[0] == "serve") continue;
            var (jexit, json) = await Cli([.. command, "--memory", "1m", "--json"]);
            var j = Json(json);
            Assert.Equal((4, "statewalk.error/1", 4, "memory"), (jexit, j["schema"]!.GetValue<string>(), j["exitCode"]!.GetValue<int>(), j["kind"]!.GetValue<string>()));
        }
        Assert.False(File.Exists(marker), "a driver was started");
    }

    [Fact]
    public async Task Each_search_looks_at_the_bound()
    {
        var model = Models.Load(Timer.Text);
        var invitation = Models.Load(Models.Invitation);
        var trace = TraceFile.Parse(invitation, """{"sees": ["Invitation.*", "Invitation"]}""" + "\n" + """{"action": "accept", "id": "i-1", "role": "invitee"}""", "t.jsonl").Single();
        Action[] searches =
        [
            () => StateSpace.Explore(model),
            () => DataSpace.Explore(model),
            () => ModelCheck.Of(model),
            () => Generator.Generate(model),
            () => _ = new ModelObligations(model),
            () => _ = new BinderSpace(new BinderDef("all", "p", null, ["Job.*"], ["Job"]), model),
            () => Planner.ShortestPath(model, model.Initial, _ => false),
            () => new Explainer(invitation).Explain(trace),
        ];
        // On a thread of the pool, as in a command that waits for a driver. What is set there is gone when it returns.
        await Task.Run(async () =>
        {
            // The process holds more than this before it starts, so the first look ends the search.
            SearchBound.Current = new SearchBound(1);
            foreach (var search in searches) await Task.Run(() => Assert.Throws<SearchBoundException>(search));
        });
        foreach (var search in searches) search();
    }

    /// <summary>A command that goes on on another thread fills the same memory.</summary>
    [Fact]
    public void A_search_ends_at_the_bound_whichever_thread_filled_the_memory()
    {
        var model = Models.Load(Timer.Text);
        GC.Collect();
        var bound = new SearchBound(GC.GetTotalMemory(true) + 64L * 1024 * 1024);
        bound.Check(model, 1, 0);
        byte[]? held = null;
        var other = new Thread(() => held = new byte[128 * 1024 * 1024]);
        other.Start();
        other.Join();
        Assert.Throws<SearchBoundException>(() => bound.Check(model, 1, 0));
        GC.KeepAlive(held);
    }

    [Theory]
    [InlineData("check")]
    [InlineData("gen")]
    [InlineData("plan")]
    public async Task A_search_within_its_memory_bound_reports_as_without_one(string command)
    {
        var (model, made) = (Write("timer.kdl", Timer.Text), Path.Combine(_dir, "made"));
        foreach (var json in new[] { Array.Empty<string>(), ["--json"] })
        {
            var plain = await CliWithErrors([command, model, "--out", made, .. json]);
            Assert.Equal(0, plain.Exit);
            Assert.Equal(plain, await CliWithErrors([command, model, "--out", made, "--memory", "4g", .. json]));
        }
    }

    [Theory]
    [InlineData("0m")]
    [InlineData("12")]
    [InlineData("lots")]
    public async Task A_memory_bound_that_is_no_size_exits_2(string size)
    {
        foreach (var command in new[] { "check", "gen", "plan", "tlc" })
            Assert.Equal(2, (await Cli(command, Write("timer.kdl", Timer.Text), "--out", Path.Combine(_dir, "made"), "--memory", size)).Exit);
    }

    [Fact]
    public async Task An_out_folder_that_cannot_be_made_exits_3_and_says_so()
    {
        var model = Write("timer.kdl", Timer.Text);
        var below = Path.Combine(Write("a-file", ""), "out");
        foreach (var command in new[] { "check", "gen" })
        {
            var (exit, text) = await Cli(command, model, "--out", below, "--json");
            Assert.Equal(3, exit);
            var j = Json(text);
            Assert.Equal(("statewalk.error/1", "fault"), (j["schema"]!.GetValue<string>(), j["kind"]!.GetValue<string>()));
            Assert.StartsWith("a file could not be read or written: ", j["message"]!.GetValue<string>());
        }
    }

    [Fact]
    public async Task Output_that_cannot_be_written_still_exits_3()
    {
        var model = Write("timer.kdl", Timer.Text);
        var (stdout, stderr) = (Console.Out, Console.Error);
        Console.SetOut(new FullDisk());
        Console.SetError(new FullDisk());
        try
        {
            Assert.Equal(3, await Program.Main(["check", model, "--out", Path.Combine(_dir, "out"), "--json"]));
        }
        finally
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
        }
    }

    private sealed class FullDisk : StringWriter
    {
        public override void Write(char value) => throw new IOException("No space left on device");
        public override void Write(string? value) => throw new IOException("No space left on device");
        public override void WriteLine(string? value) => throw new IOException("No space left on device");
    }

    [Fact]
    public async Task A_model_error_exits_2_with_its_problems()
    {
        var model = Write("broken.kdl", "model \"x\"\nmachine \"M\" {\n  state \"A\"\n  instance \"i\" initial=\"Nope\"\n}\n");
        var (exit, text) = await Cli("contract", model, "--json");
        Assert.Equal(2, exit);
        var j = Json(text);
        Assert.Equal(("statewalk.error/1", "model"), (j["schema"]!.GetValue<string>(), j["kind"]!.GetValue<string>()));
        Assert.Contains(j["problems"]!.AsArray(), p => p!.GetValue<string>().Contains("Nope"));
        Assert.Equal(2, (await Cli("check", Path.Combine(_dir, "missing.kdl"))).Exit);
        Assert.Equal(2, (await Cli("check", model, "--bogus", "1")).Exit);
    }

    [Fact]
    public async Task An_invalid_scenario_exits_2_before_the_driver_starts()
    {
        var model = Write("timer.kdl", Timer.Text);
        var scenarios = Write("s.feature", "Scenario: x\n  Do edit on e1 as olive\n");
        var marker = Path.Combine(_dir, "started");
        var (exit, text) = await Cli("run", model, scenarios, "--driver", $"touch {marker}", "--json");
        Assert.Equal(2, exit);
        Assert.Equal("scenarios", Json(text)["kind"]!.GetValue<string>());
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task A_driver_that_cannot_start_exits_3()
    {
        var model = Write("timer.kdl", Timer.Text);
        var scenarios = Write("s.feature", "Scenario: x\n  Do start on e1 as olive\n");
        var (exit, text) = await Cli("run", model, scenarios, "--driver", "/bin/false", "--deadline", "5", "--json");
        Assert.Equal(3, exit);
        Assert.Equal("fault", Json(text)["kind"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("0")]
    [InlineData("65")]
    [InlineData("-1")]
    [InlineData("2.5")]
    [InlineData("four")]
    public async Task Jobs_outside_1_to_64_exits_2_before_any_driver_starts(string jobs)
    {
        var model = Write("timer.kdl", Timer.Text);
        var scenarios = Write("s.feature", "Scenario: x\n  Do start on e1 as olive\n");
        var marker = Path.Combine(_dir, "started");
        var (exit, text) = await Cli("run", model, scenarios, "--driver", $"touch {marker}", "--jobs", jobs, "--json");
        Assert.Equal(2, exit);
        var j = Json(text);
        Assert.Equal("usage", j["kind"]!.GetValue<string>());
        Assert.Contains("--jobs takes a whole number of drivers from 1 to 64", j["message"]!.GetValue<string>());
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task Drivers_that_cannot_start_exit_3_with_jobs_too()
    {
        var model = Write("timer.kdl", Timer.Text);
        var scenarios = Write("s.feature", "Scenario: x\n  Do start on e1 as olive\nScenario: y\n  Do start on e1 as olive\nScenario: z\n  Do start on e1 as olive\n");
        var (exit, text) = await Cli("run", model, scenarios, "--driver", "/bin/false", "--jobs", "3", "--deadline", "5", "--json");
        Assert.Equal(3, exit);
        Assert.Equal("fault", Json(text)["kind"]!.GetValue<string>());
    }

    [Fact]
    public async Task Gen_and_contract_print_one_json_object()
    {
        var model = Write("timer.kdl", Timer.Text);
        var (exit, text) = await Cli("gen", model, "--out", Path.Combine(_dir, "gen"), "--json");
        Assert.Equal(0, exit);
        Assert.Equal(4, Json(text)["files"]!.AsArray().Count);
        var (cexit, contract) = await Cli("contract", model, "--json");
        Assert.Equal(0, cexit);
        Assert.Equal("statewalk.contract/1", Json(contract)["schema"]!.GetValue<string>());
        var (texit, plain) = await Cli("contract", model);
        Assert.Equal(0, texit);
        Assert.Contains("roles with no route:", plain);
    }

    /// <summary>Every command says which kind the model is, in JSON and in text, so that no reader counts a design as a test of the application.</summary>
    [Theory]
    [InlineData("application", "")]
    [InlineData("application", " kind=\"application\"")]
    [InlineData("concept", " kind=\"concept\"")]
    public async Task Every_command_reports_the_kind_of_its_model(string kind, string said)
    {
        var order = Models.OrderWithoutLevels;
        var model = Write("order.kdl", order.Replace("model \"order\"", $"model \"order\"{said}"));
        var binders = Write("binders.kdl", "binder \"api\" driver=\"exit 9\" { performs \"Order.*\"; observes \"Order\"; }\n");
        var trace = Write("t.jsonl", """{"sees": ["Order.*", "Order"]}""" + "\n");
        var commands = new (string Says, string[] Args)[]
        {
            ("no application code ran", ["check", model, "--out", Path.Combine(_dir, "out")]),
            ("no application code ran", ["gen", model, "--out", Path.Combine(_dir, "gen")]),
            ("an obligation counts", ["place", model, "--binders", binders]),
            ("judged by what the traces say", ["explain", model, trace]),
            ("this tests the driver", ["run", model, "--variants", "--driver", "exit 9"]),
        };
        foreach (var (says, args) in commands)
        {
            var (exit, text) = await Cli(args);
            Assert.True(exit == 0, text);
            var line = Assert.Single(text.Split('\n'), l => l.StartsWith("application model: ", StringComparison.Ordinal) || l.StartsWith("concept model: ", StringComparison.Ordinal));
            Assert.StartsWith(kind == "concept" ? "concept model: it is about a design, and nothing here tests the application" : $"application model: {says}", line);
        }
        Assert.Contains($"kind: {kind}\n", (await Cli("contract", model)).Out.ReplaceLineEndings("\n"));
        foreach (var args in commands.Select(c => c.Args).Append(["expand", model]).Append(["contract", model]))
        {
            var j = Json((await Cli([.. args, "--json"])).Out);
            Assert.Equal(("order", kind), (j["model"]!.GetValue<string>(), j["kind"]!.GetValue<string>()));
        }
    }

    [Theory]
    [InlineData("application", "application model: what passed says as much")]
    [InlineData("concept", "concept model: ")]
    public async Task A_run_against_a_driver_reports_the_kind_in_text_json_and_junit(string kind, string says)
    {
        var order = Models.OrderWithoutLevels;
        var model = Write("order.kdl", order.Replace("model \"order\"", $"model \"order\" kind=\"{kind}\""));
        var scenarios = Write("s.feature", "Scenario: x\n  Do draft on o1 as cara\n");
        var junit = Path.Combine(_dir, "junit.xml");
        var driver = $"dotnet {Path.Combine(Models.RepoRoot, "samples", "order", "Order.Driver", "bin", AppContext.BaseDirectory.Contains("Release") ? "Release" : "Debug", "net10.0", "Order.Driver.dll")}";
        var (exit, text) = await Cli("run", model, scenarios, "--driver", driver, "--junit", junit);
        Assert.True(exit == 0, text);
        Assert.Contains(text.Split('\n'), l => l.StartsWith(says, StringComparison.Ordinal));
        var property = Assert.Single(System.Xml.Linq.XDocument.Load(junit).Descendants("property"));
        Assert.Equal(("kind", kind), (property.Attribute("name")!.Value, property.Attribute("value")!.Value));
        (_, text) = await Cli("run", model, scenarios, "--driver", driver, "--json");
        Assert.Equal(kind, Json(text)["kind"]!.GetValue<string>());
    }

    [Fact]
    public async Task Explain_exits_1_only_for_a_broken_rule()
    {
        var model = Write("invite.kdl", Models.Invitation);
        const string sees = """{"sees": ["Invitation.*", "Invitation"]}""";
        var traces = Directory.CreateDirectory(Path.Combine(_dir, "traces")).FullName;
        await File.WriteAllLinesAsync(Path.Combine(traces, "a.jsonl"), [sees, """{"action": "accept", "id": "i-1", "role": "invitee"}"""]);
        await File.WriteAllLinesAsync(Path.Combine(traces, "b.jsonl"), [sees, """{"action": "accept", "id": "i-1", "role": "stranger"}"""]);
        var (exit, text) = await Cli("explain", model, traces, "--json");
        Assert.Equal(0, exit);
        var j = Json(text);
        Assert.Equal("statewalk.explain/1", j["schema"]!.GetValue<string>());
        Assert.Equal(["explained", "not_explained"], j["traces"]!.AsArray().Select(t => t!["outcome"]!.GetValue<string>()));
        Assert.Equal(1, j["counts"]!["notExplained"]!.GetValue<int>());

        await File.WriteAllLinesAsync(Path.Combine(traces, "c.jsonl"), [sees, """{"states": [{"machine": "Invitation", "id": "i-1", "state": "Current"}, {"machine": "Invitation", "id": "i-2", "state": "Current"}]}"""]);
        (exit, text) = await Cli("explain", model, traces);
        Assert.Equal(1, exit);
        Assert.Contains("breaks one-current", text);

        await File.WriteAllTextAsync(Path.Combine(traces, "d.jsonl"), "{");
        (exit, text) = await Cli("explain", model, traces, "--json");
        Assert.Equal(2, exit);
        Assert.Equal("trace", Json(text)["kind"]!.GetValue<string>());
        Assert.Equal(2, (await Cli("explain", model)).Exit);
        Assert.Equal(2, (await Cli("explain", model, traces, "--unseen", "-1")).Exit);
    }
}
