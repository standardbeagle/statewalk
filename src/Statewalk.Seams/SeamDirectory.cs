using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Statewalk.Seams;

/// <summary>
/// Pause points across processes: the driver starts each actor's process with <see cref="EnvironmentFor"/> (the
/// directory and the actor's name), arms a point for an actor, and lets it go, all through files in one directory.
/// <list type="bullet">
/// <item><c>&lt;actor&gt;.&lt;point&gt;.arm</c>: the driver armed the point for the actor.</item>
/// <item><c>&lt;actor&gt;.&lt;point&gt;.&lt;pid&gt;.hit</c>: the actor's process reached it and is parked (a rename of the
/// arm, so exactly one process takes it).</item>
/// <item><c>&lt;actor&gt;.&lt;point&gt;.&lt;pid&gt;.go</c>: the driver let it go; the process removes both and goes on.</item>
/// </list>
/// Both sides wait on the directory's change events, never on a sleep; a parked process waits
/// <see cref="Seams.MaxPause"/> at most, so a driver that died never wedges it. An actor name holds no dot.
/// </summary>
public sealed class SeamDirectory : IDisposable
{
    private readonly FileSystemWatcher _watcher;
    private readonly Lock _gate = new();
    private readonly List<TaskCompletionSource> _changed = [];

    /// <param name="path">An empty directory the driver owns for the run; created when missing.</param>
    public SeamDirectory(string path)
    {
        Path = System.IO.Path.GetFullPath(path);
        Directory.CreateDirectory(Path);
        ProbeFiles.Prepare(Path);
        _watcher = new FileSystemWatcher(Path) { NotifyFilter = NotifyFilters.FileName, EnableRaisingEvents = true };
        _watcher.Created += (_, _) => Changed();
        _watcher.Renamed += (_, _) => Changed();
        _watcher.Deleted += (_, _) => Changed();
    }

    public string Path { get; }

    /// <summary>The variables to start <paramref name="actor"/>'s process with.</summary>
    public IReadOnlyDictionary<string, string> EnvironmentFor(string actor)
    {
        Check(actor);
        return new Dictionary<string, string> { [Seams.DirectoryVariable] = Path, [Seams.ActorVariable] = actor };
    }

    /// <summary>Points at which <paramref name="actor"/>'s process stops, the next time it reaches each.</summary>
    public void Arm(string actor, params string[] points)
    {
        Check(actor);
        foreach (var point in points) System.IO.File.WriteAllText(ArmFile(actor, point), "");
    }

    /// <summary>Where <paramref name="actor"/> is parked, and its process id; null when it is not.</summary>
    public (string Point, int Pid)? ParkedAt(string actor)
    {
        foreach (var hit in Directory.EnumerateFiles(Path, $"{actor}.*.hit"))
        {
            var parts = System.IO.Path.GetFileName(hit).Split('.');
            // actor . point (may hold dots) . pid . hit
            // A hit with its go beside it was let go: the process is on its way and removes the hit first.
            if (parts.Length >= 4 && int.TryParse(parts[^2], out var pid) && !System.IO.File.Exists(System.IO.Path.ChangeExtension(hit, ".go"))
                // No go: not let go yet, or on its way since the listing above. Then the hit went before the go, so it is gone now.
                && System.IO.File.Exists(hit))
                return (string.Join('.', parts[1..^2]), pid);
        }
        return null;
    }

    /// <summary>
    /// Waits until <paramref name="actor"/> parks or <paramref name="process"/> exits; past <see cref="SeamControl.Settle"/>
    /// it is <see cref="SettleKind.Blocked"/>.
    /// </summary>
    public Task<Settled> SettleAsync(string actor, Process process) => SettleAsync(actor, process.WaitForExitAsync());

    /// <summary>As <see cref="SettleAsync(string, Process)"/>, with the actor's end as a task (its process's exit, or its work).</summary>
    public async Task<Settled> SettleAsync(string actor, Task exited)
    {
        var deadline = Task.Delay(SeamControl.Settle);
        while (true)
        {
            var changed = NextChange();
            if (ParkedAt(actor) is { } at) return new Settled(SettleKind.Parked, at.Point);
            if (exited.IsCompleted) return new Settled(SettleKind.Ended);
            if (deadline.IsCompleted) return new Settled(SettleKind.Blocked);
            await Task.WhenAny(changed, exited, deadline).ConfigureAwait(false);
        }
    }

    /// <summary>Lets a parked <paramref name="actor"/> go on. False when it was not parked.</summary>
    public bool Go(string actor)
    {
        if (ParkedAt(actor) is not { } at) return false;
        System.IO.File.WriteAllText(System.IO.Path.Combine(Path, $"{actor}.{at.Point}.{at.Pid}.go"), "");
        return true;
    }

    /// <summary>
    /// The last value a process of this directory gave <see cref="Seams.Probe"/> under <paramref name="name"/>. False when none did
    /// since the last <see cref="ClearProbes"/>: leave it out of the observe then.
    /// </summary>
    public bool TryProbed(string name, out JsonNode? value) => ProbeFiles.TryRead(Path, name, out value);

    /// <summary>Forgets every probed value. Call it on a reset, once the last scenario's processes have ended: the files outlive them.</summary>
    public void ClearProbes() => ProbeFiles.Clear(Path);

    public void Dispose() => _watcher.Dispose();

    /// <summary>The product's side, from <see cref="Seams.At"/>: take the arm for this actor and point, if there is one, and wait for go.</summary>
    internal static void Reach(string directory, string actor, string point)
    {
        if (actor.Length == 0) return;
        var pid = Environment.ProcessId;
        var hit = System.IO.Path.Combine(directory, $"{actor}.{point}.{pid}.hit");
        try
        {
            System.IO.File.Move(System.IO.Path.Combine(directory, $"{actor}.{point}.arm"), hit);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }
        var go = System.IO.Path.Combine(directory, $"{actor}.{point}.{pid}.go");
        using (var arrived = new ManualResetEventSlim(false))
        using (var watcher = new FileSystemWatcher(directory, System.IO.Path.GetFileName(go)) { NotifyFilter = NotifyFilters.FileName })
        {
            watcher.Created += (_, _) => arrived.Set();
            watcher.Renamed += (_, _) => arrived.Set();
            watcher.EnableRaisingEvents = true;
            if (!System.IO.File.Exists(go)) arrived.Wait(Seams.MaxPause);
        }
        // The hit first: while it is there, its go beside it says it was let go (SeamDirectory.ParkedAt).
        foreach (var file in new[] { hit, go })
        {
            try { System.IO.File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private string ArmFile(string actor, string point) => System.IO.Path.Combine(Path, $"{actor}.{point}.arm");

    private static void Check(string actor)
    {
        if (actor.Length == 0 || actor.Contains('.') || actor.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException($"an actor's name is a file name with no dot: '{actor}'", nameof(actor));
    }

    private Task NextChange()
    {
        var next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate) _changed.Add(next);
        return next.Task;
    }

    private void Changed()
    {
        TaskCompletionSource[] waiting;
        lock (_gate)
        {
            waiting = [.. _changed];
            _changed.Clear();
        }
        foreach (var t in waiting) t.TrySetResult();
    }
}
