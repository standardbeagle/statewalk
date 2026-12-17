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
    public void A_normal_build_carries_no_pause_point_not_even_the_reference() =>
        SeamsAbsence.Assert(typeof(PlainCounter).Assembly.Location, ["plain.counter.read"]);

    [Fact]
    public void A_seams_build_is_caught_carrying_them()
    {
        var findings = SeamsAbsence.Findings(typeof(RacyCounter).Assembly.Location, ["counter.read"]);
        Assert.Contains(findings, f => f.Contains("references the Statewalk.Seams assembly"));
        Assert.Contains(findings, f => f.Contains("'counter.read'"));
        Assert.Throws<SeamsPresentException>(() => SeamsAbsence.Assert(typeof(RacyCounter).Assembly.Location));
    }
}
