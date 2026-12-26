using System.Text.Json.Nodes;
using Statewalk.Seams.Sample;
using Statewalk.Seams.Sample.Plain;

namespace Statewalk.Seams.Tests;

// One controller is live at a time: the pause-point tests do not run in parallel with each other.
[CollectionDefinition("seams", DisableParallelization = true)]
public sealed class SeamsCollection;

[Collection("seams")]
public sealed class SeamControlTests
{
    // The lost update a race model's unprotected variant finds: both read 0, both write 1.
    [Fact]
    public async Task Two_actors_parked_between_read_and_write_lose_an_update_exactly_every_time()
    {
        var counter = new RacyCounter();
        using var seams = new SeamControl();
        seams.Arm("A", "counter.read");
        seams.Arm("B", "counter.read");

        var a = seams.Run("A", counter.IncrementAsync);
        Assert.Equal(new Settled(SettleKind.Parked, "counter.read"), await seams.SettleAsync("A", a));
        var b = seams.Run("B", counter.IncrementAsync);
        Assert.Equal(new Settled(SettleKind.Parked, "counter.read"), await seams.SettleAsync("B", b));

        Assert.True(seams.Go("A"));
        Assert.Equal(SettleKind.Ended, (await seams.SettleAsync("A", a)).Kind);
        Assert.True(seams.Go("B"));
        Assert.Equal(SettleKind.Ended, (await seams.SettleAsync("B", b)).Kind);
        Assert.Equal(1, counter.Value);
    }

    // The protected code: the second actor neither parks nor ends while the first holds the lock.
    [Fact]
    public async Task An_actor_waiting_on_a_lock_the_other_holds_is_blocked_and_runs_once_let_go()
    {
        var counter = new LockedCounter();
        using var seams = new SeamControl();
        seams.Arm("A", "counter.read");
        seams.Arm("B", "counter.read");

        var a = seams.Run("A", counter.IncrementAsync);
        Assert.Equal(SettleKind.Parked, (await seams.SettleAsync("A", a)).Kind);
        var b = seams.Run("B", counter.IncrementAsync);
        Assert.Equal(SettleKind.Blocked, (await seams.SettleAsync("B", b)).Kind);

        seams.Go("A");
        Assert.Equal(new Settled(SettleKind.Parked, "counter.read"), await seams.SettleAsync("B", b));
        seams.Go("B");
        await Task.WhenAll(a, b);
        Assert.Equal(2, counter.Value);
    }

    [Fact]
    public async Task Work_that_is_no_actor_s_or_whose_point_is_unarmed_runs_straight_through()
    {
        var counter = new RacyCounter();
        using var seams = new SeamControl();
        seams.Arm("A", "some.other.point");

        await counter.IncrementAsync();
        var a = seams.Run("A", counter.IncrementAsync);
        Assert.Equal(SettleKind.Ended, (await seams.SettleAsync("A", a)).Kind);
        Assert.Equal(2, counter.Value);
    }

    [Fact]
    public async Task The_last_probed_value_is_read_and_a_new_controller_knows_none_of_it()
    {
        var counter = new RacyCounter();
        using (var seams = new SeamControl())
        {
            Assert.False(seams.TryProbed("counter.value", out _));
            await counter.IncrementAsync();
            await seams.Run("A", counter.IncrementAsync);
            Assert.True(seams.TryProbed("counter.value", out var value));
            Assert.Equal(2, value!.GetValue<long>());
        }
        await counter.IncrementAsync();
        using var next = new SeamControl();
        Assert.False(next.TryProbed("counter.value", out _));
    }

    // An actor the last scenario let go goes on while the next one runs: what it says is not the next one's.
    [Fact]
    public async Task An_actor_of_a_disposed_controller_probes_nothing_into_the_next_one()
    {
        var old = new SeamControl();
        var next = new TaskCompletionSource();
        var late = old.Run("A", async () =>
        {
            await next.Task;
            Seams.ProbeHook!("counter.value", 7);
        });
        old.Dispose();
        using var seams = new SeamControl();
        next.SetResult();
        await late;
        Assert.False(seams.TryProbed("counter.value", out _));
    }

    [Fact]
    public void A_probed_value_is_taken_as_the_kind_a_model_field_has()
    {
        Assert.Null(Seams.Node(null));
        Assert.Equal("\"Parked\"", Seams.Node(SettleKind.Parked)!.ToJsonString());
        Assert.Equal("true", Seams.Node(true)!.ToJsonString());
        Assert.Equal(3, Seams.Node((byte)3)!.GetValue<long>());
        Assert.Equal(3, Seams.Node(3UL)!.GetValue<long>());
        Assert.Equal("18446744073709551615", Seams.Node(ulong.MaxValue)!.GetValue<string>());
        Assert.Equal("1.5", Seams.Node(1.5m)!.ToJsonString());
        Assert.Equal("12", Seams.Node(12.00m)!.ToJsonString());
        Assert.Equal("0.5", Seams.Node(0.5f)!.ToJsonString());
        Assert.Equal("NaN", Seams.Node(double.NaN)!.GetValue<string>());
        Assert.Equal("Infinity", Seams.Node(float.PositiveInfinity)!.GetValue<string>());
        Assert.Equal("\"02:00:00\"", Seams.Node(TimeSpan.FromHours(2))!.ToJsonString());
    }

    [Fact]
    public async Task Disposing_the_controller_lets_every_parked_actor_go()
    {
        var counter = new RacyCounter();
        var seams = new SeamControl();
        seams.Arm("A", "counter.read");
        var a = seams.Run("A", counter.IncrementAsync);
        Assert.Equal(SettleKind.Parked, (await seams.SettleAsync("A", a)).Kind);

        seams.Dispose();

        await a;
        Assert.Equal(1, counter.Value);
    }
}

[Collection("seams")]
public sealed class SeamDirectoryTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("statewalk-seams-");

    public void Dispose() => _dir.Delete(recursive: true);

    // A process's side, run here on a thread: it parks at the armed point until the driver's go file appears.
    [Fact]
    public async Task An_actor_process_parks_at_its_armed_point_and_goes_on_when_let_go()
    {
        using var seams = new SeamDirectory(_dir.FullName);
        seams.Arm("worker", "job.claim");
        var reached = Task.Run(() => SeamDirectory.Reach(seams.Path, "worker", "job.claim"));

        Assert.Equal(new Settled(SettleKind.Parked, "job.claim"), await seams.SettleAsync("worker", reached));
        Assert.True(seams.Go("worker"));
        Assert.Equal(SettleKind.Ended, (await seams.SettleAsync("worker", reached)).Kind);
        Assert.Empty(Directory.EnumerateFiles(seams.Path));
    }

    [Fact]
    public async Task A_process_s_probes_are_read_whole_by_name_until_they_are_cleared()
    {
        using var seams = new SeamDirectory(_dir.FullName);
        const string name = "order.a/b: 1.state";
        Assert.False(seams.TryProbed(name, out _));

        // Read while it is written: always a whole value, and never an older one than the last seen.
        var writing = Task.Run(() => { for (var k = 1; k <= 300; k++) ProbeFiles.Write(seams.Path, name, k); });
        long last = 0;
        while (!writing.IsCompleted)
        {
            if (!seams.TryProbed(name, out var now)) continue;
            Assert.True(now!.GetValue<long>() >= last);
            last = now.GetValue<long>();
        }
        await writing;
        Assert.True(seams.TryProbed(name, out var value));
        Assert.Equal(300, value!.GetValue<long>());

        // Names that differ in case alone, and one longer than a file name may be, are names of their own.
        ProbeFiles.Write(seams.Path, name.ToUpperInvariant(), 1);
        ProbeFiles.Write(seams.Path, new string('x', 400), 2);
        Assert.True(seams.TryProbed(name, out value));
        Assert.Equal(300, value!.GetValue<long>());

        ProbeFiles.Write(seams.Path, name, null);
        Assert.True(seams.TryProbed(name, out value));
        Assert.Null(value);
        seams.ClearProbes();
        Assert.False(seams.TryProbed(name, out _));
        Assert.Empty(Directory.EnumerateFiles(seams.Path, "*", SearchOption.AllDirectories));
    }

    // The product's own call in a process the driver started: no controller there, only the directory in its environment.
    [Fact]
    public async Task A_product_started_with_the_directory_writes_its_probes_there()
    {
        using var seams = new SeamDirectory(_dir.FullName);
        Environment.SetEnvironmentVariable(Seams.DirectoryVariable, seams.Path);
        try { await new RacyCounter().IncrementAsync(); }
        finally { Environment.SetEnvironmentVariable(Seams.DirectoryVariable, null); }
        Assert.True(seams.TryProbed("counter.value", out var value));
        Assert.Equal(1, value!.GetValue<long>());
        // Beside the pause points' files and not among them: their watchers must not hear of it.
        Assert.Empty(Directory.EnumerateFiles(seams.Path));
    }

    [Fact]
    public void A_probe_after_the_driver_s_directory_is_gone_does_not_break_the_product() =>
        ProbeFiles.Write(Path.Combine(_dir.FullName, "gone"), "order.state", JsonValue.Create("Paid"));

    [Fact]
    public async Task Another_actor_and_an_unarmed_point_do_not_park()
    {
        using var seams = new SeamDirectory(_dir.FullName);
        seams.Arm("worker", "job.claim");

        await Task.Run(() => SeamDirectory.Reach(seams.Path, "sweeper", "job.claim"));
        await Task.Run(() => SeamDirectory.Reach(seams.Path, "worker", "job.release"));

        Assert.Equal(["worker.job.claim.arm"], Directory.EnumerateFiles(seams.Path).Select(Path.GetFileName));
        Assert.Equal("worker", seams.EnvironmentFor("worker")[Seams.ActorVariable]);
        Assert.Throws<ArgumentException>(() => seams.Arm("bad.actor", "p"));
    }
}

public sealed class SeamsAbsenceTests
{
    // The proof a product ships with no pause point: here a normal build of a project that calls Seams.At.
    [Fact]
    public void A_normal_build_carries_no_pause_point_and_no_probe_not_even_the_reference() =>
        SeamsAbsence.Assert(typeof(PlainCounter).Assembly.Location, ["plain.counter.read", "plain.counter.value"]);

    [Fact]
    public void A_normal_build_does_not_even_work_out_what_a_probe_would_say()
    {
        var counter = new PlainCounter();
        counter.Increment();
        Assert.Equal((1, 0), (counter.Value, counter.Looks));
    }

    [Fact]
    public void A_seams_build_is_caught_carrying_them()
    {
        var findings = SeamsAbsence.Findings(typeof(RacyCounter).Assembly.Location, ["counter.read", "counter.value"]);
        Assert.Contains(findings, f => f.Contains("references the Statewalk.Seams assembly"));
        Assert.Contains(findings, f => f.Contains("'counter.read'"));
        Assert.Contains(findings, f => f.Contains("'counter.value'"));
        Assert.Throws<SeamsPresentException>(() => SeamsAbsence.Assert(typeof(RacyCounter).Assembly.Location));
    }
}
