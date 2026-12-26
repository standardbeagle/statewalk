using System.Text.Json.Nodes;

namespace Statewalk.Seams;

/// <summary>
/// The driver's side of in-process pause points. Each actor of a race model (a request, a sweep, a timer's tick) runs
/// its work through <see cref="Run"/>, which tags the flow with the actor's name (an <see cref="AsyncLocal{T}"/>, so it
/// follows the work across awaits and tags nothing else). A point armed for that actor parks it until <see cref="Go"/>;
/// threads with no actor, or another scenario's, are never stopped. A model's step is then "let this actor run to its
/// next point or its end", and <see cref="SettleAsync"/> says which happened.
/// <para>
/// One wait is on time, and it is never a verdict by itself: an actor that neither parks nor ends within
/// <see cref="Settle"/> is <see cref="SettleKind.Blocked"/> (on a lock, a gate). Where the code holds the protection the
/// model says, a blocked actor stays blocked however long one looks; where it lacks it, the actor parks or ends well
/// inside the window, which is the mismatch the scenario reports. Parking and ending are signalled, not polled.
/// </para>
/// One controller is live at a time; dispose it at the scenario's end, which lets every parked thread go.
/// </summary>
public sealed class SeamControl : IDisposable
{
    /// <summary>How long an actor may take to park or end before it counts as blocked.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(400);

    private static readonly AsyncLocal<(SeamControl? Owner, string? Name)> s_actor = new();

    private readonly Lock _gate = new();
    private readonly Dictionary<string, HashSet<string>> _armed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Parked> _parked = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TaskCompletionSource<string>> _parking = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsonNode?> _probed = new(StringComparer.Ordinal);
    private bool _disposed;

    private sealed class Parked(string point)
    {
        public string Point { get; } = point;
        public ManualResetEventSlim Go { get; } = new(false);
    }

    /// <summary>The longest a parked thread waits for <see cref="Go"/> before it fails as a driver fault, never a hang.</summary>
    public TimeSpan Bound { get; init; } = TimeSpan.FromSeconds(20);

    public SeamControl()
    {
        Seams.Hook = OnReached;
        Seams.ProbeHook = OnProbed;
    }

    /// <summary>The actor the current flow of work belongs to under a live controller, or null.</summary>
    public static string? Actor => s_actor.Value.Name;

    /// <summary>Runs <paramref name="work"/> as <paramref name="actor"/> on its own task.</summary>
    public Task Run(string actor, Func<Task> work) => Task.Run(async () =>
    {
        s_actor.Value = (this, actor);
        await work().ConfigureAwait(false);
    });

    /// <summary>Runs <paramref name="work"/> as <paramref name="actor"/> on its own task, with its result.</summary>
    public Task<T> Run<T>(string actor, Func<Task<T>> work) => Task.Run(async () =>
    {
        s_actor.Value = (this, actor);
        return await work().ConfigureAwait(false);
    });

    /// <summary>Points at which <paramref name="actor"/> stops.</summary>
    public void Arm(string actor, params string[] points)
    {
        lock (_gate)
        {
            if (!_armed.TryGetValue(actor, out var set)) _armed[actor] = set = new(StringComparer.Ordinal);
            set.UnionWith(points);
        }
    }

    /// <summary>Points at which <paramref name="actor"/> no longer stops.</summary>
    public void Disarm(string actor, params string[] points)
    {
        lock (_gate)
            if (_armed.TryGetValue(actor, out var set)) set.ExceptWith(points);
    }

    /// <summary>A pause point of the driver's own fakes, parked exactly as the product's are.</summary>
    public void Reach(string point) => OnReached(point);

    /// <summary>
    /// The last value the product gave <see cref="Seams.Probe"/> under <paramref name="name"/> since this controller was made, from any
    /// thread but another scenario's actor. False when it gave none: leave it out of the observe then.
    /// </summary>
    public bool TryProbed(string name, out JsonNode? value)
    {
        lock (_gate)
        {
            var known = _probed.TryGetValue(name, out var last);
            value = last?.DeepClone();
            return known;
        }
    }

    /// <summary>Where <paramref name="actor"/> is parked, or null.</summary>
    public string? ParkedAt(string actor)
    {
        lock (_gate) return _parked.TryGetValue(actor, out var p) ? p.Point : null;
    }

    /// <summary>
    /// Waits until <paramref name="actor"/> parks or <paramref name="work"/> ends; past <see cref="Settle"/> it is
    /// <see cref="SettleKind.Blocked"/>.
    /// </summary>
    public async Task<Settled> SettleAsync(string actor, Task work)
    {
        var parking = Parking(actor);
        if (parking.Task.IsCompleted) return new Settled(SettleKind.Parked, parking.Task.Result);
        if (work.IsCompleted) return new Settled(SettleKind.Ended);
        var first = await Task.WhenAny(parking.Task, work, Task.Delay(Settle)).ConfigureAwait(false);
        if (first == parking.Task) return new Settled(SettleKind.Parked, parking.Task.Result);
        if (first == work) return ParkedAt(actor) is { } at ? new Settled(SettleKind.Parked, at) : new Settled(SettleKind.Ended);
        return ParkedAt(actor) is { } late ? new Settled(SettleKind.Parked, late) : new Settled(SettleKind.Blocked);
    }

    /// <summary>Waits, up to <see cref="Bound"/>, until <paramref name="actor"/> parks at <paramref name="point"/>; false when it did not.</summary>
    public async Task<bool> UntilParkedAsync(string actor, string point)
    {
        var parking = Parking(actor);
        if (!parking.Task.IsCompleted) await Task.WhenAny(parking.Task, Task.Delay(Bound)).ConfigureAwait(false);
        return ParkedAt(actor) == point;
    }

    /// <summary>Lets a parked <paramref name="actor"/> go on. False when it was not parked.</summary>
    public bool Go(string actor)
    {
        Parked? p;
        lock (_gate)
        {
            if (!_parked.Remove(actor, out p)) return false;
            _parking.Remove(actor);
        }
        p.Go.Set();
        return true;
    }

    public void Dispose()
    {
        if (Seams.Hook?.Target == this) Seams.Hook = null;
        if (Seams.ProbeHook?.Target == this) Seams.ProbeHook = null;
        lock (_gate)
        {
            _disposed = true;
            foreach (var p in _parked.Values) p.Go.Set();
            _parked.Clear();
            foreach (var t in _parking.Values) t.TrySetCanceled();
            _parking.Clear();
        }
    }

    private TaskCompletionSource<string> Parking(string actor)
    {
        lock (_gate)
        {
            if (_parked.TryGetValue(actor, out var parked))
            {
                var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                done.SetResult(parked.Point);
                return done;
            }
            if (!_parking.TryGetValue(actor, out var waiting))
                _parking[actor] = waiting = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            return waiting;
        }
    }

    private void OnProbed(string name, JsonNode? value)
    {
        // Work a disposed scenario let go speaks of that scenario's product, not of this one's.
        if (s_actor.Value is { Name: not null, Owner: var owner } && !ReferenceEquals(owner, this)) return;
        lock (_gate) _probed[name] = value;
    }

    private void OnReached(string point)
    {
        var (owner, actor) = s_actor.Value;
        // A thread of no actor, or one a disposed scenario let go, runs on: never into this scenario's points.
        if (actor is null || !ReferenceEquals(owner, this)) return;
        Parked parked;
        lock (_gate)
        {
            if (_disposed || !_armed.TryGetValue(actor, out var set) || !set.Contains(point)) return;
            parked = new Parked(point);
            _parked[actor] = parked;
            if (_parking.Remove(actor, out var waiting)) waiting.TrySetResult(point);
        }
        if (!parked.Go.Wait(Bound))
            throw new TimeoutException($"statewalk seams: {actor} parked at {point} and was never let go within {Bound.TotalSeconds:0} s");
    }
}
