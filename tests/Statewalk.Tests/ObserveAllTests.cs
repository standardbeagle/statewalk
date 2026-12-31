using System.Text.Json;
using System.Text.Json.Nodes;
using Statewalk.Binders;
using Statewalk.Driver;
using Statewalk.Engine;
using Statewalk.Gen;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;

namespace Statewalk.Tests;

/// <summary>Looking at every instance with one request: only a driver that says it can is asked to, and what the run finds is the same.</summary>
public class ObserveAllTests
{
    private static readonly Model.Model M = Models.Load(Models.Invitation);

    /// <summary>A driver that answers a look at all by asking <paramref name="inner"/> for each, and keeps what it was sent.</summary>
    private sealed class Seer(IDriver inner, bool all = true) : IDriver
    {
        public List<Request> Sent { get; } = [];

        /// <summary>Leaves out the last answer.</summary>
        public bool Short { get; init; }

        public async Task<Reply> SendAsync(Request r, CancellationToken ct = default)
        {
            Sent.Add(r);
            if (r.Op == "hello") return new Reply { Result = "ok", Capabilities = all ? ["observe-all"] : [] };
            if (r.All == null) return await inner.SendAsync(r, ct);
            var seen = new List<Reply>();
            foreach (var l in r.All.SkipLast(Short ? 1 : 0)) seen.Add(await inner.SendAsync(new Request { Op = "observe", Machine = l.Machine, Instance = l.Instance, Given = l.Given }, ct));
            return new Reply { Result = "ok", All = seen };
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    private static async Task<(string Said, string Coverage, List<Request> Sent)> Run(Model.Model model, bool all, Action<ModelFake>? wrong = null, bool leavesOut = false)
    {
        var fake = new ModelFake(model);
        wrong?.Invoke(fake);
        var driver = new Seer(fake) { Short = leavesOut };
        var coverage = new Coverage();
        var runner = new ScenarioRunner(model, driver, new RunOptions { Refusals = true, ObserveAll = all }, coverage);
        var said = new List<string>();
        foreach (var file in Generator.Generate(model))
        foreach (var s in ScenarioParser.Parse(file.Text, file.FileName).Scenarios)
        {
            var r = await runner.RunAsync(s);
            said.Add($"{r.Name}: {r.Outcome} {r.Failure?.Kind} {r.Failure?.Message} {string.Join(", ", r.Failure?.Mismatches ?? [])} {string.Join(", ", r.NotChecked ?? [])}");
        }
        return (string.Join('\n', said), coverage.Json(StateSpace.Explore(model)), driver.Sent);
    }

    [Theory]
    [InlineData("samples/order/order.kdl")]
    [InlineData("samples/timer/timer.kdl")]
    [InlineData("samples/weeks/weeks.kdl")]
    [InlineData(null)]
    public async Task A_run_finds_the_same_with_fewer_requests(string? sample)
    {
        var model = sample == null ? M : ModelLoader.Load(Models.Sample(sample));
        var (one, all) = (await Run(model, false), await Run(model, true));
        Assert.Equal((one.Said, one.Coverage), (all.Said, all.Coverage));
        Assert.DoesNotContain(one.Sent, r => r.All != null);
        // The same looks at the same instances in the same order, and all else as before.
        Assert.Equal(one.Sent.Select(Text), all.Sent.SelectMany(r => r.All?.Select(l => $"observe {l.Machine} {l.Instance} ") ?? [Text(r)]));
        if (model.Instances.Count > 1) Assert.DoesNotContain(all.Sent, r => r is { Op: "observe", All: null });

        static string Text(Request r) => $"{r.Op} {r.Machine} {r.Instance} {r.Action}";
    }

    [Fact]
    public async Task What_is_wrong_is_told_the_same_way()
    {
        void Wrong(ModelFake f) => f.DropEffects.Add("accept");
        var (one, all) = (await Run(M, false, Wrong), await Run(M, true, Wrong));
        Assert.Contains("Failed", one.Said);
        Assert.Equal((one.Said, one.Coverage), (all.Said, all.Coverage));
    }

    [Fact]
    public async Task An_answer_that_leaves_an_instance_out_is_a_fault() =>
        Assert.Contains("Error driver-fault observe all: 2 answers for 3 instances", (await Run(M, true, leavesOut: true)).Said);

    [Fact]
    public async Task Each_part_of_a_configuration_is_asked_as_it_can_be()
    {
        var model = Models.Load("""
            model "three"
            actor "ann" role="user"
            machine "A" { state "Off" initial=#true; state "On"; instance "a1"; instance "a2"; action "flip" { roles "user"; move from="Off" to="On"; }; }
            machine "B" { state "Off" initial=#true; instance "b1"; instance "b2"; }
            machine "C" { state "Off" initial=#true; instance "c1"; }
            """);
        var file = BinderFile.Parse("""
            binder "able" driver="x" { performs "A.*"; observes "A"; bind "reset" { gives "A.id"; }; bind "A" { needs "self.id"; }; }
            binder "plain" driver="y" { observes "B"; }
            configuration "both" { use "able"; use "plain"; }
            """, "binders.kdl", model);
        var parts = new Dictionary<string, Seer>();
        await using var both = new ConfiguredDriver(file.Binders.Single(b => b.Name == "both"), model, b => parts[b.Name] = new Seer(new Giving(new ModelFake(model), b.Name == "able"), all: b.Name == "able"));
        var hello = await both.SendAsync(new Request { Op = "hello" });
        Assert.True(hello.Can("observe-all"));
        Assert.True((await both.SendAsync(new Request { Op = "reset" })).Is("ok"));

        var binder = file.Binders.Single(b => b.Name == "both");
        var runner = new ScenarioRunner(model, both, new RunOptions { ObserveAll = true, Binder = binder }, new Coverage());
        var result = await runner.RunAsync(ScenarioParser.Parse("Feature: f\nScenario: s\n  Do flip on a1 as ann\n  Expect a1 is On", "f.feature").Scenarios.Single());
        Assert.True(result.Outcome == Outcome.Passed, result.Failure?.Message);

        var looks = parts["able"].Sent.Where(r => r.Op == "observe").ToList();
        Assert.All(looks, r => Assert.Equal(["a1", "a2"], r.All!.Select(l => l.Instance)));
        Assert.All(looks, r => Assert.Equal(["id of a1", "id of a2"], r.All!.Select(l => l.Given!["self.id"].GetValue<string>())));
        Assert.All(parts["plain"].Sent, r => Assert.Null(r.All));
        Assert.Equal(looks.SelectMany(_ => new[] { "b1", "b2" }), parts["plain"].Sent.Where(r => r.Op == "observe").Select(r => r.Instance));

        // Asked through one part, it is the part that decides; the order of the answers is the order of the question.
        var through = both.Through(file.Binders.Single(b => b.Name == "plain"));
        Assert.Equal(2, (await through.SendAsync(new Request { Op = "observe", All = [new("B", "b2"), new("B", "b1")] })).All!.Count);
        Assert.Null(parts["plain"].Sent[^1].All);
        Assert.Equal(["Off", "Off", "On"], (await both.SendAsync(new Request { Op = "observe", All = [new("B", "b1"), new("A", "a2"), new("A", "a1")] })).All!.Select(r => r.State));
    }

    /// <summary>Gives each A its id at a reset, as its binder declares.</summary>
    private sealed class Giving(IDriver inner, bool gives) : IDriver
    {
        public async Task<Reply> SendAsync(Request r, CancellationToken ct = default) => await inner.SendAsync(r, ct) is var reply && gives && r.Op == "reset"
            ? reply with { Gives = new() { ["a1.id"] = JsonValue.Create("id of a1"), ["a2.id"] = JsonValue.Create("id of a2") } } : reply;

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    [Fact]
    public async Task A_handler_that_only_looks_at_one_answers_for_all()
    {
        var output = new StringWriter();
        await DriverHost.RunAsync(new Handler(), new StringReader("""
            {"id":1,"op":"observe","all":[{"machine":"A","instance":"a1"},{"machine":"B","instance":"b1","given":{"self.id":7}}]}
            {"id":2,"op":"observe","machine":"A","instance":"a1"}
            """), output);
        var replies = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonSerializer.Deserialize<Reply>(l, Protocol.Json)!).ToList();
        Assert.Equal(["A a1 ", "B b1 7"], replies[0].All!.Select(r => r.State));
        Assert.Equal((2, "A a1 "), (replies[1].Id, replies[1].State));
    }

    private sealed class Handler : IDriverHandler
    {
        public Reply Hello(Request request) => new() { Result = "ok", Capabilities = ["observe-all"] };
        public Task<Reply> ResetAsync(Request request, CancellationToken ct) => Task.FromResult(DriverHost.Ok());
        public Task<Reply> PerformAsync(Request request, CancellationToken ct) => Task.FromResult(DriverHost.Done());
        public Task<Reply> ObserveAsync(Request request, CancellationToken ct) => Task.FromResult(DriverHost.Ok($"{request.Machine} {request.Instance} {request.Given?["self.id"]}"));
        public Task ShutdownAsync() => Task.CompletedTask;
    }
}
