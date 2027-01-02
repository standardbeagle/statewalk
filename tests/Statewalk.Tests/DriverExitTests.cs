using System.Text.Json.Nodes;
using Statewalk.Binders;
using Statewalk.Driver;
using Statewalk.Runner;
using Statewalk.Serve;
using Statewalk.Spaces;

namespace Statewalk.Tests;

/// <summary>How a driver ends counts: a fault for an answer to <c>bye</c>, or an exit code other than 0, is a driver fault, and the scenarios' results stand.</summary>
[Collection("console")]
public class DriverExitTests : ShopSpaces
{
    /// <summary>Does as its model says, and ends as its argument says.</summary>
    private const string Script = """"
        import json, os, sys, time
        end, state = sys.argv[1], "Open"
        for line in sys.stdin:
            r = json.loads(line)
            reply = {"result": "ok"}
            if r["op"] == "reset":
                state = "Open"
            elif r["op"] == "perform":
                state = "Closed"
                reply = {"result": "done"}
                if end == "wrong":
                    state = "Open"
            elif r["op"] == "observe":
                reply = {"result": "ok", "state": state}
            elif r["op"] == "bye" and end.startswith("fault"):
                reply = {"result": "fault", "message": "the server is still up"}
            elif r["op"] == "bye" and end == "mute":
                sys.exit(0)
            elif r["op"] == "bye" and end == "stays":
                time.sleep(600)
            print(json.dumps({"id": r["id"], **reply}), flush=True)
            if r["op"] == "hello" and end == "early":
                sys.exit(4)
            if r["op"] == "bye":
                break
        if end == "abort":
            # On purpose, so no core dump: PR_SET_DUMPABLE 0 holds also where the kernel pipes dumps to a program.
            import ctypes
            ctypes.CDLL(None).prctl(4, 0, 0, 0, 0)
            os.abort()
        sys.exit(4 if end in ("4", "fault-4", "wrong") else 0)
        """";

    private static string Docs(string name = "docs") => $$"""
        model "{{name}}"
        actor "bob" role="user"
        machine "Doc" {
            state "Open" initial=#true
            state "Closed" terminal=#true
            instance "d1"
            action "close" {
                roles "user"
                move from="Open" to="Closed"
            }
        }
        """;

    private const string Close = "Scenario: closes\n  Do close on d1 as bob\n  Expect d1 is Closed\n";

    public DriverExitTests() => Write("driver.py", Script);

    private string Write(string name, string text)
    {
        var path = Path.Combine(Folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    private string Ending(string end) => $"python3 {Path.Combine(Folder, "driver.py")} {end}";

    private async Task<(int Exit, string Out)> Run(string end, params string[] more) =>
        await CliTests.Cli(["run", Write("docs.kdl", Docs()), Write("close.feature", Close), "--driver", Ending(end), .. more]);

    private ProcessDriver Start(string end, CancellationToken stop = default) => ProcessDriver.Start(Ending(end), TimeSpan.FromSeconds(30), TextWriter.Null, stop: stop);

    [Theory]
    [InlineData("0", 0, null)]
    [InlineData("mute", 0, null)] // It said nothing to bye, and its code says that all is well.
    [InlineData("4", 3, "the driver exited with code 4 after 'bye'")]
    [InlineData("abort", 3, "the driver exited with code 134 after 'bye'")]
    [InlineData("fault", 3, "the driver answered 'bye' with a fault: the server is still up")]
    [InlineData("fault-4", 3, "the server is still up; it exited with code 4")]
    public async Task A_run_whose_scenarios_passed_exits_3_when_its_driver_failed_at_the_end(string end, int expected, string? said)
    {
        if (NoPython) return;
        var (exit, text) = await Run(end);
        Assert.True(exit == expected, text);
        Assert.Contains("1 scenarios: 1 passed", text);
        if (said == null) Assert.DoesNotContain("driver fault", text);
        else Assert.Contains(said, text);

        var (_, json) = await Run(end, "--json");
        var report = JsonNode.Parse(json)!;
        Assert.Equal(expected, report["exitCode"]!.GetValue<int>());
        Assert.Equal(expected == 0, report["ok"]!.GetValue<bool>());
        Assert.Equal("pass", report["scenarios"]![0]!["outcome"]!.GetValue<string>());
        if (said == null) Assert.Null(report["endFaults"]);
        else Assert.Contains(said, Assert.Single(report["endFaults"]!.AsArray())!.GetValue<string>());
    }

    [Fact]
    public async Task A_scenario_that_failed_outweighs_how_the_driver_ended()
    {
        if (NoPython) return;
        var (exit, text) = await Run("wrong");
        Assert.True(exit == 1, text);
        Assert.Contains("exited with code 4", text);
    }

    [Fact]
    public async Task A_driver_that_went_before_bye_is_told_apart()
    {
        if (NoPython) return;
        var d = Start("early");
        await d.SendAsync(new Request { Op = "hello" });
        for (var k = 0; k < 500 && !d.HasExited; k++) await Task.Delay(20);
        await d.DisposeAsync();
        Assert.Equal("the driver exited with code 4 before 'bye'", d.EndFault);
    }

    [Fact]
    public async Task A_driver_that_statewalk_ended_is_not_judged_by_its_exit_code()
    {
        if (NoPython) return;
        // Told to stop: the end of its input is its goodbye.
        using var stop = new CancellationTokenSource();
        var stopped = Start("4", stop.Token);
        Assert.Equal("ok", (await stopped.SendAsync(new Request { Op = "hello" })).Result);
        await stop.CancelAsync();
        await stopped.DisposeAsync();
        Assert.Null(stopped.EndFault);

        // It hangs in its clean-up: statewalk waits for it, and then ends it.
        var stays = Start("stays");
        Assert.Equal("ok", (await stays.SendAsync(new Request { Op = "hello" })).Result);
        await stays.DisposeAsync();
        Assert.Null(stays.EndFault);
    }

    [Theory]
    [InlineData("run")]
    [InlineData("page")]
    public async Task Every_way_to_run_binders_counts_it_and_names_the_binder_or_level(string way)
    {
        if (NoPython) return;
        string Binders(string end) => Write("binders.kdl", System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(Models.Sample("samples/order/binders.kdl")),
            "driver=\"dotnet [^ ]+ (\\w+)\"", m => $"driver=\"/bin/sh -c 'dotnet {Models.OrderDriver} {m.Groups[1].Value}; exit {end}'\""));
        string[] Args(string end) =>
        [
            "run", Models.Sample("samples/order/order.kdl"), "--binders", Binders(end), "--json",
            .. way == "page" ? new[] { "--page", "my-order" } : ["--no-confirm"],
        ];
        var (good, right) = await CliTests.Cli(Args("0"));
        Assert.True(good == 0, right);
        var (exit, text) = await CliTests.Cli(Args("4"));
        Assert.True(exit == 3, text);
        var (report, before) = (JsonNode.Parse(text)!, JsonNode.Parse(right)!);
        Assert.Equal(before["summary"]!.ToJsonString(), report["summary"]!.ToJsonString());
        var said = report["endFaults"]!.AsArray().Select(f => f!.GetValue<string>()).ToList();
        Assert.All(said, s => Assert.Contains("the driver exited with code 4 after 'bye'", s));
        if (way == "run") Assert.Equal(["level classes", "level api", "level ui"], said.Select(s => s.Split(':')[0]));
        if (way == "page") Assert.Contains("binder 'api': the driver exited", Assert.Single(said));
    }

    [Fact]
    public async Task A_run_of_the_variants_counts_it()
    {
        if (NoPython) return;
        string[] Args(int end) => ["run", Path.Combine(Folder, "shelf.kdl"), "--variants", "--driver", $"/bin/sh -c '{Driver()}; exit {end}'"];
        var (good, right) = await CliTests.Cli(Args(0));
        Assert.True(good == 0, right);
        Assert.DoesNotContain(" 0 seen", right);
        var (exit, text) = await CliTests.Cli(Args(4));
        Assert.True(exit == 3, text);
        Assert.Contains("the driver exited with code 4 after 'bye'", text);
    }

    [Fact]
    public async Task A_space_whose_driver_failed_at_the_end_has_a_fault()
    {
        if (NoPython) return;
        async Task<SpaceResult> Judge(int code) => (await new SpaceJudge(Spaces(), Path.Combine(Folder, "out"),
            command => ProcessDriver.Start($"/bin/sh -c '{command}; exit {code}'", TimeSpan.FromSeconds(30), TextWriter.Null)).JudgeAsync("returns")).Spaces.Single();
        Assert.Null((await Judge(0)).Fault);
        var bad = await Judge(4);
        Assert.Contains("exited with code 4", bad.Fault);
        Assert.Empty(bad.Problems);
        Assert.False(bad.Ok);
    }

    private ScenarioServer Server(TextWriter log, params (string Model, string End)[] served) => new(
        [.. served.Select(s => new ServedModel(Models.Load(Docs(s.Model)), Evidence.DigestOf(Docs(s.Model), "test.kdl", null), s.End, null, null, [Write("close.feature", Close)], () => []))],
        new RunOptions(), m => Task.FromResult(new StartedDriver(Start(m.Command), false)), log: log);

    private static string Ask(int id, string model) => $$"""{"id":{{id}},"op":"run","ids":["{{model}}/close/closes"]}""" + "\n";

    private static async Task<(int Exit, List<JsonNode> Replies)> Talk(ScenarioServer server, string input)
    {
        var output = new StringWriter();
        await using (server)
        {
            var exit = await server.ServeAsync(new StringReader(input), output);
            return (exit, [.. output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonNode.Parse(l)!)]);
        }
    }

    private static int[] Done(IEnumerable<JsonNode> replies) => [.. replies.Where(r => r["op"]!.GetValue<string>() == "done").Select(r => r["exitCode"]!.GetValue<int>())];

    [Fact]
    public async Task Serve_says_it_in_the_request_that_replaced_the_driver()
    {
        if (NoPython) return;
        var log = new StringWriter();
        var (exit, replies) = await Talk(Server(log, ("one", "4"), ("two", "0")), Ask(1, "one") + Ask(2, "two") + Ask(3, "two"));
        Assert.Equal([0, 3, 0], Done(replies));
        Assert.All(replies.Where(r => r["op"]!.GetValue<string>() == "event"), e => Assert.Equal("pass", e["outcome"]!.GetValue<string>()));
        Assert.Contains("one: the driver exited with code 4", log.ToString());
        // A reply said it: the exit code does not say it again.
        Assert.Equal(0, exit);
    }

    [Theory]
    [InlineData("0", 0, "{\"id\":2,\"op\":\"bye\"}\n")]
    [InlineData("4", 3, "{\"id\":2,\"op\":\"bye\"}\n")]
    [InlineData("4", 3, "")]
    public async Task Serve_exits_3_when_no_reply_is_left_to_say_it(string end, int expected, string bye)
    {
        if (NoPython) return;
        var log = new StringWriter();
        var (exit, replies) = await Talk(Server(log, ("one", end)), Ask(1, "one") + bye);
        Assert.Equal([0], Done(replies));
        Assert.Equal(expected, exit);
        Assert.Equal(expected == 3, log.ToString().Contains("exited with code 4"));
    }

    [Theory]
    [InlineData("0", 0)]
    [InlineData("4", 3)]
    public async Task One_served_scenario_by_its_id_exits_as_a_run_does(string end, int expected)
    {
        if (NoPython) return;
        var (exit, text) = await CliTests.Cli("serve", Write("docs.kdl", Docs()), "--scenarios", Write("close.feature", Close), "--driver", Ending(end), "--only", "docs/close/closes");
        Assert.True(exit == expected, text);
    }
}
