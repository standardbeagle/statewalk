using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Statewalk.Binders;
using Statewalk.Driver;
using Statewalk.Engine;
using Statewalk.Gen;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;
using Statewalk.Serve;

namespace Statewalk.Tests;

/// <summary><c>statewalk serve</c>: scenarios as tests a runner lists, runs one by one and goes on from, over testwalk's driver protocol.</summary>
public class ServeTests
{
    private static ServedModel Served(string text = Models.Invitation, IReadOnlyList<string>? files = null, string command = "driver", params string[] rest) =>
        new(Models.Load(text), Evidence.DigestOf(text, "test.kdl", null), command, null, null, files ?? [], () => rest);

    private static ScenarioServer Server(IReadOnlyList<ServedModel> models, Func<ServedModel, IDriver> driver, RunOptions? options = null, bool parallel = false) =>
        new(models, options ?? new RunOptions(), m => Task.FromResult(new StartedDriver(driver(m), false)), parallel, id => ["again", id]);

    /// <summary>Sends the requests, numbered from 1, and returns the exit code and every reply.</summary>
    private static async Task<(int Exit, List<JsonNode> Replies)> Talk(ScenarioServer server, params JsonObject[] requests)
    {
        for (var i = 0; i < requests.Length; i++) requests[i]["id"] = i + 1;
        var output = new StringWriter();
        await using (server)
        {
            var exit = await server.ServeAsync(new StringReader(string.Join("\n", requests.Select(r => r.ToJsonString()))), output);
            return (exit, [.. output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonNode.Parse(l)!)]);
        }
    }

    private static JsonObject Hello(int protocol = 1) => new() { ["op"] = "hello", ["protocol"] = protocol, ["root"] = Environment.CurrentDirectory, ["args"] = new JsonArray() };
    private static JsonObject Op(string op) => new() { ["op"] = op };
    private static JsonObject Run(params string[] ids) => new() { ["op"] = "run", ["ids"] = new JsonArray([.. ids.Select(i => (JsonNode)i)]), ["reports"] = "/nowhere" };
    private static string S(JsonNode n, string key) => n[key]!.GetValue<string>();

    [Fact]
    public async Task Every_generated_scenario_is_listed_with_an_id_of_its_own_and_passes_on_a_right_product()
    {
        var (exit, replies) = await Talk(Server([Served()], m => new ModelFake(m.Model)), Hello(), Op("list"));
        Assert.Equal(0, exit);
        Assert.Equal("statewalk", S(replies[0], "driver"));
        Assert.Equal(["list", "run"], replies[0]["capabilities"]!.AsArray().Select(c => c!.GetValue<string>()));
        var tests = replies[1]["tests"]!.AsArray();
        Assert.Equal(Generator.Generate(Models.Load(Models.Invitation)).Sum(g => g.Scenarios), tests.Count);
        var ids = tests.Select(t => S(t!, "id")).ToArray();
        Assert.Equal(ids.Length, ids.Distinct().Count());
        Assert.All(tests, t =>
        {
            Assert.Equal("invite", S(t!, "group"));
            Assert.Equal("test.kdl", S(t!, "file"));
            Assert.Equal($"{S(t!, "suite")}/{S(t!, "name")}", S(t!, "id"));
        });

        // A driver of its own that was never asked for the list runs them, as testwalk does with `parallel`.
        var (_, ran) = await Talk(Server([Served()], m => new ModelFake(m.Model), parallel: true), Hello(), Run(ids), Op("bye"), Op("list"));
        Assert.Contains("parallel", ran[0]["capabilities"]!.AsArray().Select(c => c!.GetValue<string>()));
        Assert.Equal(ids, ran.Where(r => S(r, "op") == "event").Select(r => S(r, "test")));
        Assert.Equal(ids.Select((_, k) => $"invite {k / ScenarioServer.PartSize + 1}"), (await Talk(Server([Served()], m => new ModelFake(m.Model), parallel: true), Op("list"))).Replies[0]["tests"]!.AsArray().Select(t => S(t!, "group")));
        Assert.All(ran.Where(r => S(r, "op") == "event"), r => Assert.Equal("pass", S(r, "outcome")));
        // Nothing is answered after bye.
        Assert.Equal("done", S(ran[^1], "op"));
        Assert.Equal(0, ran[^1]["exitCode"]!.GetValue<int>());
    }

    private const string Three = """
        Scenario: accepted
          Do accept on link1 as olive
        Scenario: refused
          Do accept on link1 as bob
          Expect refused
        Scenario: reissued
          Do reissue on link2 as ops
        """;

    private static async Task<T> WithFile<T>(string text, Func<string, Task<T>> run)
    {
        var dir = Directory.CreateTempSubdirectory("statewalk-serve-").FullName;
        try
        {
            var path = Path.Combine(dir, "three.feature");
            await File.WriteAllTextAsync(path, text);
            return await run(path);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public async Task Each_scenario_has_its_own_outcome_and_a_failure_says_what_differed_and_how_to_run_it_alone()
    {
        var (_, replies) = await WithFile(Three, path => Talk(
            Server([Served(files: [path])], m => { var f = new ModelFake(m.Model); f.DropEffects.Add("reissue"); f.Unsupported.Add("accept:olive"); return f; }),
            Hello(), Run("invite/three/accepted", "invite/three/refused", "invite/three/reissued", "invite/three/gone")));
        var events = replies.Where(r => S(r, "op") == "event").ToList();
        Assert.Equal(["skip", "pass", "fail", "fail"], events.Select(e => S(e, "outcome")));
        Assert.StartsWith("state-mismatch: link1 expected Invalid, observed Current", S(events[2], "message"));
        Assert.Contains("FAILED  reissued", S(events[2], "output"));
        Assert.Equal(["again", "invite/three/reissued"], events[2]["repro"]!.AsArray().Select(x => x!.GetValue<string>()));
        Assert.Contains("no scenario of this id", S(events[3], "message"));
        Assert.Equal(1, replies[^1]["exitCode"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_refusal_the_driver_could_not_attempt_is_never_a_silent_pass()
    {
        var log = new StringWriter();
        var (_, replies) = await WithFile(Three, path => Talk(
            new ScenarioServer([Served(files: [path])], new RunOptions { Refusals = true }, m => { var f = new ModelFake(m.Model); f.Unsupported.Add("accept:bob"); return Task.FromResult(new StartedDriver(f, false)); }, log: log),
            Hello(), Run("invite/three/refused", "invite/three/reissued")));
        var events = replies.Where(r => S(r, "op") == "event").ToList();
        Assert.Equal(["skip", "pass"], events.Select(e => S(e, "outcome")));
        Assert.StartsWith("1 refusal not checked: ", S(events[0], "message"));
        var told = log.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.NotEmpty(told);
        Assert.All(told, l => Assert.StartsWith("not checked: invite: the driver cannot attempt ", l));
        Assert.Equal(told.Length, told.Distinct().Count());
    }

    [Fact]
    public async Task A_probe_that_disagrees_is_told_in_the_log_and_the_scenario_still_passes()
    {
        var log = new StringWriter();
        var (_, replies) = await WithFile(Three, path => Talk(
            new ScenarioServer([Served(files: [path])], new RunOptions(), m => Task.FromResult(new StartedDriver(new ModelFake(m.Model) { Inside = i => i == "owner" ? new InsideReading("Active") : null }, false)), log: log),
            Hello(), Run("invite/three/reissued")));
        Assert.Equal("pass", S(replies.Single(r => S(r, "op") == "event"), "outcome"));
        Assert.Equal("invite/three/reissued: probe-disagrees: owner shows Pending, inside it is Active (after reset)", log.ToString().Trim());
    }

    [Fact]
    public async Task A_binder_is_served_only_the_scenarios_it_performs_and_sees()
    {
        const string text = """
            model "claims"
            actor "ann" role="worker"
            machine "Box" {
                state "Free" initial=#true
                state "Taken"
                instance "box"
            }
            machine "Claim" {
                state "Idle" initial=#true
                state "Held"
                state "Done" terminal=#true
                instance "c1"
                action "take" {
                    move from="Idle" to="Held"
                    roles "worker"
                    effect instance="box" from="Free" to="Taken"
                }
                action "release" {
                    move from="Held" to="Done"
                    roles "worker"
                }
            }
            """;
        const string scenarios = """
            Scenario: seen
              Do take on c1 as ann
              Expect c1 is Held
            Scenario: names what it does not see
              Do take on c1 as ann
              Expect box is Taken
            Scenario: does what it cannot
              Do take on c1 as ann
              Do release on c1 as ann
            """;
        var model = Models.Load(text);
        var placement = new Placement(model, BinderFile.Parse("""binder "half" driver="d" { performs "Claim.take"; observes "Claim"; }""", "binders.kdl", model));
        await WithFile(scenarios, path =>
        {
            var m = new ServedModel(model, "x", "", null, (placement, placement.Binder("half")), [path], () => []);
            Assert.Equal(["claims@half/three/seen"], m.Scenarios.Select(s => s.Id));
            Assert.Equal(["names what it does not see", "does what it cannot"], m.LeftOut);
            return Task.FromResult(0);
        });
    }

    [Fact]
    public void Two_long_values_that_are_cut_to_the_same_words_have_ids_of_their_own()
    {
        var m = Served("""
            model "plans"
            actor "ann" role="user"
            machine "Plan" {
                state "None" initial=#true
                state "Chosen"
                instance "p1"
                action "choose" {
                    move from="None" to="Chosen"
                    roles "user"
                    param "plan" type="choice" default="monthly-subscription-basic-eur" {
                        choice "monthly-subscription-basic-eur"
                        choice "monthly-subscription-basic-usd"
                    }
                }
            }
            """);
        Assert.Equal(2, m.Scenarios.Count(s => s.Feature == "params"));
    }

    [Fact]
    public async Task A_driver_that_exited_or_never_answered_is_not_used_again()
    {
        var started = new List<Leaving>();
        var m = Served();
        await using var server = Server([m], x => { var d = new Leaving(new ModelFake(x.Model)); started.Add(d); return d; });
        await server.RunOneAsync(m, m.Scenarios[0]);
        await server.RunOneAsync(m, m.Scenarios[0]);
        Assert.Single(started);
        started[0].HasExited = true;
        await server.RunOneAsync(m, m.Scenarios[0]);
        Assert.Equal(2, started.Count);
        started[1].Cancels = true;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => server.RunOneAsync(m, m.Scenarios[0]));
        Assert.Equal(Outcome.Passed, (await server.RunOneAsync(m, m.Scenarios[0])).Result.Outcome);
        Assert.Equal(3, started.Count);
    }

    /// <summary>A driver whose process can end, or whose wait can be cancelled.</summary>
    private sealed class Leaving(IDriver inner) : IDriver, IDriverLifetime
    {
        public bool HasExited { get; set; }
        public bool Cancels { get; set; }
        public Task<Reply> SendAsync(Request request, CancellationToken ct = default) => Cancels ? throw new OperationCanceledException() : inner.SendAsync(request, ct);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    [Fact]
    public async Task A_refusal_that_failed_is_tried_again_when_its_scenario_runs_again()
    {
        // With one ledger for the whole server the second try would find the refusal claimed, and pass.
        var (_, replies) = await WithFile(Three, path => Talk(
            Server([Served(files: [path])], m => { var f = new ModelFake(m.Model); f.AcceptForbidden.Add("reissue"); return f; }, new RunOptions { Refusals = true }),
            Hello(), Run("invite/three/accepted"), Run("invite/three/accepted")));
        Assert.Equal(["fail", "fail"], replies.Where(r => S(r, "op") == "event").Select(e => S(e, "outcome")));
    }

    [Fact]
    public async Task A_driver_that_fails_judges_nothing_and_the_next_scenario_gets_a_new_one()
    {
        var started = 0;
        var (_, replies) = await WithFile(Three, path => Talk(
            Server([Served(files: [path])], m => new Faulting(new ModelFake(m.Model)) { Armed = started++ == 0 }),
            Hello(), Run("invite/three/accepted", "invite/three/reissued")));
        var events = replies.Where(r => S(r, "op") == "event").ToList();
        Assert.Equal(["fail", "pass"], events.Select(e => S(e, "outcome")));
        Assert.StartsWith("not judged, the driver failed: driver-fault", S(events[0], "message"));
        Assert.Equal(3, replies[^1]["exitCode"]!.GetValue<int>());
        Assert.Equal(2, started);
    }

    [Fact]
    public async Task Requests_that_cannot_be_answered_say_so_and_the_server_goes_on()
    {
        var server = new ScenarioServer([Served()], new RunOptions(), _ => throw new InvalidOperationException("the driver refused hello"));
        var id = Served().Scenarios[0].Id;
        var (exit, replies) = await Talk(server, Hello(protocol: 2), Op("graph"), Run(id), Op("run"), Op("list"));
        Assert.Equal(["error", "unsupported", "error", "error", "list"], replies.Select(r => S(r, "op")));
        Assert.Contains("protocol 2", S(replies[0], "message"));
        Assert.Equal("the driver refused hello", S(replies[2], "message"));
        Assert.Equal(0, exit);
        Assert.Equal(2, await Server([Served()], m => new ModelFake(m.Model)).ServeAsync(new StringReader("hello\n"), new StringWriter()));
    }

    [Fact]
    public async Task A_scenario_file_that_does_not_fit_is_an_error_of_the_list()
    {
        var twice = Three + "\nScenario: refused\n  Do expire on link1 as clock\nScenario: wrong\n  Do accept on link2 as olive\n";
        var (_, replies) = await WithFile(twice, path => Talk(Server([Served(files: [path])], m => new ModelFake(m.Model)), Hello(), Op("list")));
        Assert.Equal("error", S(replies[1], "op"));
        Assert.Contains("'refused' is the name of an earlier scenario", S(replies[1], "message"));
        Assert.Contains("the model forbids accept on link2", S(replies[1], "message"));
    }

    [Fact]
    public void Inputs_change_with_what_the_result_depends_on_and_with_nothing_else()
    {
        static Dictionary<string, string> Of(ServedModel m) => m.Scenarios.ToDictionary(s => s.Id, s => s.Inputs);
        var before = Of(Served());
        Assert.Equal(before, Of(Served("// a comment\n" + Models.Invitation)));
        foreach (var other in new[]
                 {
                     Served(command: "another driver"), Served(rest: ["another build"]),
                     Served(Models.Invitation.Replace("<= 1", "<= 2")),
                 })
        {
            var after = Of(other);
            Assert.Equal(before.Keys, after.Keys);
            Assert.All(before, kv => Assert.NotEqual(kv.Value, after[kv.Key]));
        }
    }

    [Fact]
    public void A_build_is_known_by_the_names_and_the_content_of_its_files()
    {
        var dir = Directory.CreateTempSubdirectory("statewalk-build-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "sub"));
            var file = Path.Combine(dir, "sub", "a.dll");
            File.WriteAllText(file, "one");
            var seen = new List<string> { ServedModel.DigestOfPath(dir) };
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(1));
            Assert.Equal(seen[0], ServedModel.DigestOfPath(dir));
            File.WriteAllText(file, "two");
            seen.Add(ServedModel.DigestOfPath(dir));
            File.Move(file, Path.Combine(dir, "a.dll"));
            seen.Add(ServedModel.DigestOfPath(dir));
            File.CreateSymbolicLink(Path.Combine(dir, "b.dll"), "a.dll");
            seen.Add(ServedModel.DigestOfPath(dir));
            Assert.Equal(seen.Count, seen.Distinct().Count());
            // A link that leads nowhere counts as its text; a folder that is linked to counts by what is in it.
            File.CreateSymbolicLink(Path.Combine(dir, "gone.dll"), "nowhere.dll");
            var plugins = Directory.CreateTempSubdirectory("statewalk-plugins-").FullName;
            try
            {
                File.WriteAllText(Path.Combine(plugins, "p.dll"), "one");
                Directory.CreateSymbolicLink(Path.Combine(dir, "plugins"), plugins);
                var linked = ServedModel.DigestOfPath(dir);
                File.WriteAllText(Path.Combine(plugins, "p.dll"), "two");
                Assert.NotEqual(linked, ServedModel.DigestOfPath(dir));
            }
            finally { Directory.Delete(plugins, recursive: true); }
            // A link to its own folder ends, and a folder reached by a link is read like the folder.
            Directory.CreateSymbolicLink(Path.Combine(dir, "sub", "up"), "..");
            File.CreateSymbolicLink(Path.Combine(dir, "sub", "up-as-a-file"), "..");
            var whole = ServedModel.DigestOfPath(dir);
            var link = dir + "-link";
            Directory.CreateSymbolicLink(link, dir);
            try { Assert.Equal(whole, ServedModel.DigestOfPath(link)); }
            finally
            {
                if (OperatingSystem.IsWindows()) Directory.Delete(link);
                else File.Delete(link);
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void A_link_to_a_file_that_may_not_be_read_is_an_error_and_not_a_digest_without_it()
    {
        if (OperatingSystem.IsWindows()) return; // no file modes there
        var root = Directory.CreateTempSubdirectory("statewalk-closed-").FullName;
        try
        {
            var build = Directory.CreateDirectory(Path.Combine(root, "build")).FullName;
            var target = Path.Combine(root, "p.dll");
            File.WriteAllText(target, "one");
            File.CreateSymbolicLink(Path.Combine(build, "p.dll"), target);
            File.SetUnixFileMode(target, UnixFileMode.None);
            Assert.Throws<UnauthorizedAccessException>(() => ServedModel.DigestOfPath(build));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>The kept driver as a model (models/kept-driver.kdl), run against the real server; its variants show that this test would notice.</summary>
    [Fact]
    public async Task The_kept_driver_behaves_as_its_model_and_each_variant_is_noticed()
    {
        var file = Models.Sample("tests/Statewalk.Tests/models/kept-driver.kdl");
        var model = ModelLoader.Load(file);
        Assert.Empty(StateSpace.Explore(model).Violations);
        await using var driver = new KeptDriverDriver();
        var scenarios = Generator.Generate(model).SelectMany(g => ScenarioParser.Parse(g.Text, g.FileName).Scenarios).ToList();
        var run = await new ScenarioScheduler(model, new RunOptions(), TextWriter.Null).RunAsync(scenarios, [driver], null);
        Assert.True(run.Results.Count > 10);
        Assert.All(run.Results, r => Assert.True(r.Outcome == Outcome.Passed, Reports.Text(r)));

        var variants = new VariantTest(model, null, null, name => ModelLoader.Load(file, name));
        Assert.Equal(2, variants.Cases.Count);
        foreach (var c in variants.Cases)
        {
            var r = await variants.RunAsync(c, driver, new RunOptions());
            Assert.True(r.Outcome == Outcome.Passed, Reports.Text(r));
        }
    }

    /// <summary>Performs the kept-driver model on a real <see cref="ScenarioServer"/> and observes the drivers it started.</summary>
    private sealed class KeptDriverDriver : IDriver
    {
        private readonly Dictionary<string, List<Faulting>> _started = [];
        private readonly Dictionary<string, ServedModel> _models = [];
        private ScenarioServer? _server;
        private bool _arm;

        public async Task<Reply> SendAsync(Request r, CancellationToken ct = default)
        {
            switch (r.Op)
            {
                case "reset":
                    if (_server != null) await _server.DisposeAsync();
                    foreach (var name in new[] { "a", "b" })
                    {
                        _models[name] = Served(Models.Invitation.Replace("model \"invite\"", $"model \"{name}\""));
                        _started[name] = [];
                    }
                    _server = Server([.. _models.Values], m =>
                    {
                        var d = new Faulting(new ModelFake(m.Model)) { Armed = _arm };
                        _started[m.Name].Add(d);
                        return d;
                    });
                    return new Reply { Result = "ok" };
                case "observe":
                    var alive = _started[r.Instance!].Where(d => !d.Disposed).ToList();
                    if (alive.Count > 1) return Reply.Fault($"{alive.Count} drivers of one model are up");
                    var asked = _started[r.Instance!].Any(d => d.ScenariosAfterFault > 0);
                    return new Reply { Result = "ok", State = asked ? "AskedAgain" : alive.Count == 0 ? "Down" : alive[0].Faulted ? "Faulted" : "Up" };
                case "perform":
                    var m = _models[r.Instance!];
                    _arm = r.Action == "fault";
                    foreach (var d in _started[r.Instance!]) d.Armed = _arm;
                    var (result, _) = await _server!.RunOneAsync(m, m.Scenarios[0], ct);
                    return result.Outcome == (_arm ? Outcome.Error : Outcome.Passed) ? new Reply { Result = "done" } : Reply.Fault(Reports.Text(result));
                default:
                    return new Reply { Result = "ok" };
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_server != null) await _server.DisposeAsync();
        }
    }

    /// <summary>A driver that, while armed, answers the first perform with a fault, and counts the scenarios it is sent after one.</summary>
    private sealed class Faulting(IDriver inner) : IDriver
    {
        public bool Armed { get; set; }
        public bool Faulted { get; private set; }
        public bool Disposed { get; private set; }
        public int ScenariosAfterFault { get; private set; }

        public Task<Reply> SendAsync(Request request, CancellationToken ct = default)
        {
            if (Faulted && request.Op == "reset") ScenariosAfterFault++;
            if (Armed && request.Op == "perform")
            {
                (Armed, Faulted) = (false, true);
                return Task.FromResult(Reply.Fault("the product went away"));
            }
            return inner.SendAsync(request, ct);
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return inner.DisposeAsync();
        }
    }

    /// <summary>The command itself, as testwalk starts it: a process, its pipes, a real driver behind it.</summary>
    [Fact]
    public async Task The_command_serves_the_sample_and_runs_one_scenario_by_its_id()
    {
        var build = AppContext.BaseDirectory.Contains("Release") ? "Release" : "Debug";
        var tool = Path.Combine(Models.RepoRoot, "src", "Statewalk", "bin", build, "net10.0", "Statewalk.dll");
        var product = Path.Combine(Models.RepoRoot, "samples", "order", "Order.Driver", "bin", build, "net10.0");
        string[] args = ["serve", "samples/order/order.kdl", "--driver", $"dotnet {product}/Order.Driver.dll", "--build", product, "--deadline", "60"];

        async Task<(int Exit, string Out, string Err)> Start(string input, string? bug, params string[] more)
        {
            var psi = new ProcessStartInfo("dotnet", [tool, .. args, .. more])
            {
                WorkingDirectory = Models.RepoRoot, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false),
            };
            if (bug != null) psi.Environment["ORDER_BUG"] = bug;
            using var p = Process.Start(psi)!;
            var (o, e) = (p.StandardOutput.ReadToEndAsync(), p.StandardError.ReadToEndAsync());
            await p.StandardInput.WriteAsync(input);
            p.StandardInput.Close();
            await p.WaitForExitAsync();
            return (p.ExitCode, await o, await e);
        }

        var hello = $$"""{"id":1,"op":"hello","protocol":1,"root":{{JsonValue.Create(Models.RepoRoot).ToJsonString()}},"args":[]}""" + "\n";
        var (exit, text, err) = await Start(hello + """{"id":2,"op":"list"}""" + "\n", null);
        Assert.True(exit == 0, err);
        var tests = JsonNode.Parse(text.Split('\n')[1])!["tests"]!.AsArray();
        Assert.Equal("samples/order/order.kdl", S(tests[0]!, "file"));
        // Passes made without the refusals do not count for a run with them.
        (_, var strict, _) = await Start(hello + """{"id":2,"op":"list"}""" + "\n", null, "--refusals");
        Assert.NotEqual(S(tests[0]!, "inputs"), S(JsonNode.Parse(strict.Split('\n')[1])!["tests"]![0]!, "inputs"));
        var ids = tests.Select(t => S(t!, "id")).Where(i => i.StartsWith("order/refusals/", StringComparison.Ordinal)).ToList();

        // The product accepts what the model forbids: the scenarios that try it fail, the others pass.
        var run = new JsonObject { ["id"] = 2, ["op"] = "run", ["ids"] = new JsonArray([.. ids.Select(i => (JsonNode)i)]), ["reports"] = "" }.ToJsonString() + "\n";
        (exit, text, err) = await Start(hello + run, "cancel-submitted");
        Assert.True(exit == 0, err);
        var events = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonNode.Parse(l)!).Where(r => S(r, "op") == "event").ToList();
        Assert.Equal(ids, events.Select(e => S(e, "test")));
        var failed = events.First(e => S(e, "outcome") == "fail");
        Assert.Contains(events, e => S(e, "outcome") == "pass");
        Assert.Contains("cancel", S(failed, "message"));

        var repro = failed["repro"]!.AsArray().Select(x => x!.GetValue<string>()).ToArray();
        Assert.Equal(["statewalk", .. args, "--only", S(failed, "test")], repro);
        (exit, text, _) = await Start("", "cancel-submitted", "--only", S(failed, "test"));
        Assert.Equal(1, exit);
        Assert.Contains("FAILED", text);
        Assert.Equal(0, (await Start("", null, "--only", S(failed, "test"))).Exit);
        Assert.Equal(2, (await Start("", null, "--only", "order/refusals/none")).Exit);
        Assert.Equal(2, (await Start("", null, "--json")).Exit);
    }

    /// <summary>Nothing is known of the model then, and a reply of an error would have the runner go on asking.</summary>
    [Fact]
    public async Task A_model_too_large_for_the_memory_bound_ends_the_server_with_exit_4()
    {
        var folder = Directory.CreateTempSubdirectory("statewalk-serve-");
        try
        {
            var model = Path.Combine(folder.FullName, "grid.kdl");
            await File.WriteAllTextAsync(model, SameOutputTests.Grid(9));
            var tool = Path.Combine(Models.RepoRoot, "src", "Statewalk", "bin", AppContext.BaseDirectory.Contains("Release") ? "Release" : "Debug", "net10.0", "Statewalk.dll");
            using var p = Process.Start(new ProcessStartInfo("dotnet", [tool, "serve", model, "--driver", "no-such-driver", "--memory", "64m"])
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false),
            })!;
            var (o, e) = (p.StandardOutput.ReadToEndAsync(), p.StandardError.ReadToEndAsync());
            await p.StandardInput.WriteAsync("""{"id":1,"op":"list"}""" + "\n");
            await p.StandardInput.FlushAsync();
            await p.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(1));
            Assert.Equal((4, ""), (p.ExitCode, await o));
            Assert.StartsWith("statewalk: grid: the search needs more memory than its bound of 64 MB; ", await e);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
