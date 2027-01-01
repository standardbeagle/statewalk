using System.Text.Json.Nodes;
using Queues;
using Statewalk.Engine;
using Statewalk.Model;
using Statewalk.Seams;
using Statewalk.Tlc;

namespace Statewalk.Tests;

/// <summary>samples/queues: two queues are held to the same promises, and each fault breaks the one it is said to, in its model and in the real code.</summary>
[Collection("console")]
public class QueueSampleTests : IDisposable
{
    private const string InTheEnd = "every-item-is-consumed-in-the-end";
    private static readonly string[] s_promises = ["nothing-is-lost", "nothing-is-consumed-twice", "a-producers-items-keep-their-order", "the-capacity-is-kept"];
    private static readonly string[] s_models = ["queue", "mutex", "messages"];

    private readonly string _dir = Directory.CreateTempSubdirectory("statewalk-queues-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string Sample(string file) => Models.Sample($"samples/queues/{file}");

    private static string Built(string project) =>
        Path.Combine(Models.RepoRoot, "samples", "queues", project, "bin", AppContext.BaseDirectory.Contains("Release") ? "Release" : "Debug", "net10.0", $"{project}.dll").Replace('\\', '/');

    private static string OutsideDriver(string queue, Fault fault = Fault.None) => $"dotnet \"{Built("Queues.Driver")}\" {queue}{(fault == Fault.None ? "" : $" {fault}")}";

    private static string StepsDriver(string model, Fault fault) => $"dotnet \"{Built("Queues.Race")}\" {model} {fault}";

    private static async Task<(int Exit, JsonNode Json)> Cli(params string[] args)
    {
        var (exit, text) = await CliTests.Cli([.. args, "--json"]);
        return (exit, JsonNode.Parse(text)!);
    }

    /// <summary>Every scenario of the model but its refusals: the steps inside a queue are nobody's to refuse.</summary>
    private async Task<(int Exit, JsonNode Json)> RunAll(string model, string driver)
    {
        Assert.Equal(0, (await Cli("gen", Sample($"{model}.kdl"), "--out", _dir)).Exit);
        File.Delete(Path.Combine(_dir, "refusals.feature"));
        return await Cli("run", Sample($"{model}.kdl"), _dir, "--driver", driver, "--jobs", "2", "--no-confirm");
    }

    [Fact]
    public void The_three_models_make_the_same_promises()
    {
        // The rules about an item are in item.kdl, which each model includes; an `eventually` cannot be, so its three copies are compared.
        var models = s_models.Select(m => ModelLoader.Load(Sample($"{m}.kdl"))).ToList();
        foreach (var model in models)
        {
            Assert.Equal(s_promises, model.Invariants.Where(i => s_promises.Contains(i.Name)).Select(i => i.Name));
            Assert.Equal(models[0].Invariants.Where(i => s_promises.Contains(i.Name)).Select(i => i.Text), model.Invariants.Where(i => s_promises.Contains(i.Name)).Select(i => i.Text));
            var inTheEnd = Assert.Single(model.Eventually);
            Assert.Equal((InTheEnd, models[0].Eventually[0].Text, models[0].Eventually[0].Within), (inTheEnd.Name, inTheEnd.Text, inTheEnd.Within));
        }
    }

    [Theory]
    [InlineData("queue")]
    [InlineData("mutex")]
    [InlineData("messages")]
    public async Task A_model_keeps_the_promises_and_each_variant_breaks_what_it_names(string model)
    {
        var (exit, json) = await Cli("check", Sample($"{model}.kdl"), "--variants", "--out", _dir);
        Assert.True(exit == 0, json.ToJsonString());
    }

    /// <summary>
    /// Consumers that poll keep the promise when everybody gets a turn. The lock has to be strongly fair: it is free only now and then, so a producer
    /// that waits for it is not owed it weakly. What no turn can mend, a wake-up that is lost, breaks the promise all the same.
    /// </summary>
    [Theory]
    [InlineData("asks-again-and-again", "strong", true)]
    [InlineData("asks-again-and-again", "weak", false)]
    [InlineData("lost-wake-up", "strong", false)]
    public async Task With_fair_turns_polling_keeps_the_promise_and_a_lost_wake_up_still_breaks_it(string variant, string locks, bool keeps)
    {
        var text = File.ReadAllText(Sample("mutex.kdl"));
        var fair = text.Replace("machine \"Producer\" {", "machine \"Producer\" fair=\"weak\" {").Replace("machine \"Consumer\" {", "machine \"Consumer\" fair=\"weak\" {")
            .Replace("action \"lock\" {", $"action \"lock\" fair=\"{locks}\" {{").Replace(" == 3\" within=60", " == 3\"");
        // The variant is held to what it breaks when the file is read, not to what it keeps.
        var model = ModelLoader.Parse(fair, Sample("mutex.kdl"), variant);
        Assert.Equal(2, model.Actions.Count(a => a.Name == "lock" && a.Fair == (locks == "strong" ? Fairness.Strong : Fairness.Weak)));
        Assert.Null(Assert.Single(model.Eventually).Within);
        var check = ModelCheck.Of(model);
        Assert.Equal(!keeps, check.Violations.Any(v => v.Rule == InTheEnd));

        if (!OperatingSystem.IsLinux() || !TlcOwnershipTests.OnPath("docker")) return;
        var tlc = await TlcRunner.RunAsync(model, _dir);
        Assert.True(tlc.Completed && tlc.NotJudged.Count == 0, tlc.Output);
        Assert.Equal(!keeps, tlc.Findings.Any(f => f.Rule == "Ev_every_item_is_consumed_in_the_end"));
        if (keeps) Assert.Equal((0, (long?)check.Space.States.Count), (tlc.Findings.Count, tlc.DistinctStates));
    }

    [Theory]
    [InlineData("mutex")]
    [InlineData("messages")]
    public async Task Both_queues_pass_the_one_model_from_outside(string queue)
    {
        var (exit, json) = await RunAll("queue", OutsideDriver(queue));
        Assert.True(exit == 0, json.ToJsonString());
    }

    /// <summary>The outside model starts a call only when the one before has ended or is held, and no consumer dies in it, so it finds none of the faults. The inner models do.</summary>
    [Theory]
    [InlineData("mutex", Fault.LostWakeUp)]
    [InlineData("mutex", Fault.LooksBeforeLocking)]
    [InlineData("messages", Fault.DeliveredTwice)]
    [InlineData("messages", Fault.LostWithItsConsumer)]
    public async Task A_queue_with_a_fault_passes_from_outside(string queue, Fault fault)
    {
        var (exit, json) = await RunAll("queue", OutsideDriver(queue, fault));
        Assert.True(exit == 0, json.ToJsonString());
        Assert.Equal(46, json["scenarios"]!.AsArray().Count);
    }

    [Theory]
    [InlineData("mutex")]
    [InlineData("messages")]
    public async Task Each_queue_passes_the_model_of_its_steps(string model)
    {
        var (exit, json) = await RunAll(model, StepsDriver(model, Fault.None));
        Assert.True(exit == 0, json.ToJsonString());
    }

    [Theory]
    [InlineData("mutex", Fault.LostWakeUp)]
    [InlineData("mutex", Fault.LooksBeforeLocking)]
    [InlineData("messages", Fault.DeliveredTwice)]
    [InlineData("messages", Fault.LostWithItsConsumer)]
    public async Task A_queue_with_a_fault_fails_the_model_of_the_right_one(string model, Fault fault)
    {
        var (exit, json) = await RunAll(model, StepsDriver(model, fault));
        Assert.True(exit == 1, json.ToJsonString());
        // Of these two, a step that the right queue never takes is what shows first.
        var kinds = json["scenarios"]!.AsArray().Select(s => s!["failure"]?["kind"]?.GetValue<string>()).OfType<string>().ToHashSet();
        if (fault is Fault.DeliveredTwice or Fault.LooksBeforeLocking) Assert.Equal(["extra-step"], kinds);
        else Assert.DoesNotContain("driver-fault", kinds);
    }

    [Theory]
    [InlineData("mutex", "")]
    [InlineData("messages", "forgets-items-on-their-way")]
    public async Task The_driver_of_the_steps_tells_every_variant_but_a_wrong_rule_from_the_queue(string model, string notChecked)
    {
        var (exit, json) = await Cli("run", Sample($"{model}.kdl"), "--variants", "--driver", StepsDriver(model, Fault.None));
        Assert.True(exit == 0, json.ToJsonString());
        foreach (var s in json["scenarios"]!.AsArray())
        {
            var name = s!["name"]!.GetValue<string>();
            Assert.Equal((name, notChecked != "" && name.Contains(notChecked) ? "not_checked" : "pass"), (name, s["outcome"]!.GetValue<string>()));
        }
    }

    [Fact]
    public async Task A_driver_that_cannot_say_what_is_ready_gets_a_notice_and_runs_as_before()
    {
        const string notice = "(capability 'ready')";
        Assert.Equal(0, (await Cli("gen", Sample("queue.kdl"), "--out", _dir)).Exit);
        var (exit, text) = await CliTests.Cli("run", Sample("queue.kdl"), Path.Combine(_dir, "transitions.feature"), "--driver", OutsideDriver("mutex"));
        Assert.Equal((0, 1), (exit, text.Split(notice).Length - 1));
        (_, text) = await CliTests.Cli("run", Sample("messages.kdl"), Sample("faults/forgets-items-on-their-way.feature"), "--driver", StepsDriver("messages", Fault.None));
        Assert.DoesNotContain(notice, text);
    }

    [Theory]
    [InlineData("mutex", "lost-wake-up", Fault.LostWakeUp, "nobody-sleeps-beside-an-item")]
    [InlineData("mutex", "looks-before-locking", Fault.LooksBeforeLocking, "the-capacity-is-kept")]
    [InlineData("messages", "delivered-twice", Fault.DeliveredTwice, "nothing-is-consumed-twice")]
    [InlineData("messages", "lost-with-its-consumer", Fault.LostWithItsConsumer, "nothing-is-lost")]
    [InlineData("messages", "forgets-items-on-their-way", Fault.None, "produced-is-queued-plus-consumed")]
    public async Task The_path_the_model_finds_breaks_the_rule_in_the_real_queue(string model, string variant, Fault fault, string rule)
    {
        var (_, check) = await Cli("check", Sample($"{model}.kdl"), "--variant", variant, "--out", _dir);
        var found = check["violations"]!.AsArray().First(v => v!["rule"]?.GetValue<string>() == rule)!["path"]!.AsArray().Select(s => s!.GetValue<string>());
        var feature = Sample($"faults/{variant}.feature");
        var written = File.ReadLines(feature).Where(l => l.StartsWith("  Do ")).Select(l => l["  Do ".Length..].Replace(" as scheduler", ""));
        Assert.Equal(found, written);

        var (exit, run) = await Cli("run", Sample($"{model}.kdl"), feature, "--variant", variant, "--driver", StepsDriver(model, fault), "--no-confirm");
        Assert.Equal(1, exit);
        var failure = Assert.Single(run["scenarios"]!.AsArray())!["failure"]!;
        Assert.Equal("invariant", failure["kind"]!.GetValue<string>());
        Assert.Contains($"'{rule}'", failure["message"]!.GetValue<string>());
    }

    /// <summary>
    /// What a run cannot judge: `eventually` speaks of every way on. Here no way is left: the item is in the line, its producer is done,
    /// and the consumer sleeps on although nothing stops it. The same steps without the fault end with the item consumed.
    /// </summary>
    [Theory]
    [InlineData(Fault.LostWakeUp, "mutex.leaving", false)]
    [InlineData(Fault.None, "mutex.asleep", true)]
    public async Task After_a_lost_wake_up_the_item_is_never_consumed(Fault fault, string released, bool consumed)
    {
        var queue = new MutexQueue(capacity: 2, fault);
        using var stop = new CancellationTokenSource();
        using var seams = new SeamControl();
        seams.Arm("c", released);
        var consumer = seams.Run("c", () => Task.Run(() => queue.Take(stop.Token)));
        Assert.Equal(new Settled(SettleKind.Parked, released), await seams.SettleAsync("c", consumer));

        await seams.Run("a", () => Task.Run(() => queue.Put(new Item("a", 1), stop.Token)));
        seams.Go("c");

        Assert.Equal(consumed ? SettleKind.Ended : SettleKind.Blocked, (await seams.SettleAsync("c", consumer)).Kind);
        Assert.Equal(consumed ? [] : [new Item("a", 1)], queue.Look().Waiting);
        Assert.Equal(consumed ? 0 : 1, queue.Look().Held);
        stop.Cancel();
        if (!consumed) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => consumer);
    }

    [Fact]
    public void Only_the_race_build_carries_pause_points()
    {
        SeamsAbsence.Assert(Built("Queues"), ["mutex.", "messages."]);
        Assert.NotEmpty(SeamsAbsence.Findings(Built("Queues.Race"), ["mutex.", "messages."]));
    }
}
