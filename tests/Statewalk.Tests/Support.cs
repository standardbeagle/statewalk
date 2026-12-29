using Statewalk.Driver;
using Statewalk.Engine;
using Statewalk.Model;

namespace Statewalk.Tests;

public static class Models
{
    public static string RepoRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Statewalk.slnx"))) dir = dir.Parent;
            return dir?.FullName ?? throw new InvalidOperationException("Statewalk.slnx not found above the test binary");
        }
    }

    public static string Sample(string relative) => Path.Combine(RepoRoot, relative);

    /// <summary>The order sample as a model that names no levels: a concept can name none, and one binder of a file is then enough.</summary>
    public static string OrderWithoutLevels => File.ReadAllText(Sample("samples/order/order.kdl")).Replace("levels \"classes\" \"api\" \"ui\"\n", "");

    /// <summary>The order sample's driver, as this build made it.</summary>
    public static string OrderDriver => Path.Combine(RepoRoot, "samples", "order", "Order.Driver", "bin", AppContext.BaseDirectory.Contains("Release") ? "Release" : "Debug", "net10.0", "Order.Driver.dll").Replace('\\', '/');

    /// <summary>An invitation lifecycle with a cross-machine effect, a machine-wide effect, a guard, a creating and an environment action.</summary>
    public const string Invitation = """
        model "invite"
        fixture "fresh"
        actor "olive" role="invitee"
        actor "bob" role="stranger"
        actor "ops" role="host"
        actor "clock" role="time"

        machine "Person" {
            state "Pending" initial=#true
            state "Active" terminal=#true
            instance "owner"
        }

        machine "Invitation" {
            state "Unissued" unborn=#true
            state "Current" initial=#true
            state "Accepted" terminal=#true
            state "Void" terminal=#true observe-as="Invalid"
            state "Expired" terminal=#true observe-as="Invalid"
            instance "link1" initial="Current"
            instance "link2" initial="Unissued"

            action "accept" {
                move from="Current" to="Accepted"
                roles "invitee"
                requires "owner is Pending"
                effect instance="owner" from="Pending" to="Active"
            }
            action "reissue" creates=#true {
                move from="Unissued" to="Current"
                roles "host"
                requires "owner is Pending"
                effect machine="Invitation" from="Current" to="Void"
            }
            action "expire" environment=#true {
                move from="Current" to="Expired"
                roles "time"
            }
        }

        invariant "one-current" "count(Invitation, Current) <= 1"
        invariant "active-means-accepted" "owner is Active => count(Invitation, Accepted) == 1"
        """;

    public static Model.Model Load(string text) => ModelLoader.Parse(text, "test.kdl");
}

/// <summary>
/// An in-process driver that behaves exactly as the model says, unless told to misbehave. A run against
/// it must pass; each injected defect must be caught.
/// </summary>
public sealed class ModelFake(Model.Model model) : IDriver
{
    private World _world = model.Initial;
    private DataValues _data = model.InitialData;

    /// <summary>Applies these actions' data ops twice (a stop that adds the elapsed time twice).</summary>
    public HashSet<string> DoubleData { get; } = [];

    /// <summary>Sets this instance.field to the value on every observe (data the product changed by itself), once <see cref="OverrideAfter"/> was attempted.</summary>
    public Dictionary<string, object> OverrideData { get; } = new();

    /// <summary>The action whose attempt (performed or refused) turns <see cref="OverrideData"/> on; null for always.</summary>
    public string? OverrideAfter { get; set; }

    private bool _overriding;

    /// <summary>Leaves these fields out of observe (an adapter that cannot see them).</summary>
    public HashSet<string> HideFields { get; } = [];

    /// <summary>Answers every refusal with this code instead of the model's.</summary>
    public string? WrongCode { get; set; }

    /// <summary>Marks every refusal uncoded (an adapter that sees only a sentence).</summary>
    public bool Uncoded { get; set; }

    /// <summary>Adds this to every int the observe reports (real-time noise).</summary>
    public long Noise { get; set; }

    /// <summary>Values the done reply reports, by name.</summary>
    public Dictionary<string, long> Report { get; } = new();

    /// <summary>Performs these forbidden (action) attempts anyway: the move if there is one, else nothing visible.</summary>
    public HashSet<string> AcceptForbidden { get; } = [];

    /// <summary>Refuses these allowed actions.</summary>
    public HashSet<string> RefuseAllowed { get; } = [];

    /// <summary>Refuses these actions where the model has them wait.</summary>
    public HashSet<string> RefuseInsteadOfWaiting { get; } = [];

    /// <summary>Holds these actions wherever they are tried.</summary>
    public HashSet<string> AlwaysWaits { get; } = [];

    /// <summary>Applies these actions' moves but not their effects.</summary>
    public HashSet<string> DropEffects { get; } = [];

    /// <summary>Performs steps, and nothing that follows them (a waiter nobody wakes).</summary>
    public bool LoseFollows { get; set; }

    /// <summary>Changes these instances on a refusal (a refusal that is not clean).</summary>
    public HashSet<string> DirtyRefusalOn { get; } = [];

    /// <summary>Answers these (action, actor) pairs unsupported.</summary>
    public HashSet<string> Unsupported { get; } = [];

    /// <summary>Answers reset unsupported (a build that cannot set up the fixture).</summary>
    public bool ResetUnsupported { get; set; }

    /// <summary>What an observe of this instance says it read inside the product; null for a driver without a probe.</summary>
    public Func<string, InsideReading?>? Inside { get; set; }

    /// <summary>Shows the fields of an instance and not its state.</summary>
    public bool HideStates { get; set; }

    public List<Request> Requests { get; } = [];
    public int Resets { get; private set; }

    public Task<Reply> SendAsync(Request r, CancellationToken ct = default)
    {
        Requests.Add(r);
        switch (r.Op)
        {
            case "reset":
                Resets++;
                if (ResetUnsupported) return Task.FromResult(new Reply { Result = "unsupported", Message = "this build has no Invite" });
                _world = model.Initial;
                _data = model.InitialData;
                _overriding = false;
                return Ok();
            case "observe":
                return Task.FromResult(new Reply { Result = "ok", State = HideStates ? null : model.MachineOf(r.Instance!).State(_world[model.IndexOf(r.Instance!)]).ObserveAs, Fields = FieldsOf(r.Instance!), Probe = Inside?.Invoke(r.Instance!) });
            case "perform" or "advance":
                return Task.FromResult(Perform(r));
            default:
                return Ok();
        }
    }

    private static Task<Reply> Ok() => Task.FromResult(new Reply { Result = "ok" });

    private Dictionary<string, System.Text.Json.Nodes.JsonNode?>? FieldsOf(string instance)
    {
        var fields = model.MachineOf(instance).Fields;
        if (fields.Count == 0) return null;
        var d = new Dictionary<string, System.Text.Json.Nodes.JsonNode?>();
        foreach (var f in fields.Where(f => !HideFields.Contains(f.Name)))
        {
            var v = (OverrideAfter == null || _overriding) && OverrideData.TryGetValue($"{instance}.{f.Name}", out var o) ? o : _data[model.SlotOf(instance, f.Name)];
            d[f.Name] = v is long n ? n + Noise : Values.ToJson(v);
        }
        return d;
    }

    private Reply Refuse(string? code, string message) =>
        new() { Result = "refused", Code = WrongCode ?? code ?? "forbidden", Message = message, Uncoded = Uncoded ? true : null };

    private Reply Perform(Request r)
    {
        if (Unsupported.Contains($"{r.Action}:{r.Actor}")) return new Reply { Result = "unsupported", Message = "no surface" };
        var action = model.MachineOf(r.Instance!).Actions.First(a => a.Name == r.Action);
        action = model.Bind(action, r.Args, r.Actor) ?? action;
        if (action.Name == OverrideAfter) _overriding = true;
        var step = new Step(action, r.Instance!, r.Actor);
        var reason = Refusals.ReasonFor(model, _world, step, r.Args);
        var allowed = reason == null;
        if (AlwaysWaits.Contains(action.Name)) return new Reply { Result = "waiting" };
        if (!allowed)
        {
            if (AcceptForbidden.Contains(action.Name))
            {
                var i = model.IndexOf(r.Instance!);
                var move = Semantics.MoveFor(action, _world[i]);
                if (move != null) _world = _world.With(i, move.To);
                return new Reply { Result = "done" };
            }
            if (DirtyRefusalOn.Count > 0)
                foreach (var inst in DirtyRefusalOn)
                {
                    var j = model.IndexOf(inst);
                    var other = model.MachineOf(inst).States.First(s => s.Name != _world[j] && !s.Unborn);
                    _world = _world.With(j, other.Name);
                }
            if (reason == Probe.Wait && !RefuseInsteadOfWaiting.Contains(action.Name)) return new Reply { Result = "waiting" };
            var role = model.Actor(r.Actor!)!.Role;
            return Refuse(new Probe(step, reason!, _world[model.IndexOf(r.Instance!)], role).In(model, _world).ExpectedCode(r.Args), "the fake refuses");
        }
        if (RefuseAllowed.Contains(action.Name)) return new Reply { Result = "refused", Code = "bug", Message = "the fake refuses an allowed action" };
        if (DropEffects.Contains(action.Name))
        {
            var i = model.IndexOf(r.Instance!);
            _world = _world.With(i, Semantics.MoveFor(action, _world[i])!.To);
        }
        else
        {
            var before = _world;
            _world = LoseFollows ? Semantics.Take(model, _world, action, r.Instance!)[0].After : Semantics.Apply(model, _world, action, r.Instance!)!;
            var args = Params.Typed(action, r.Args);
            var reported = Report.ToDictionary(kv => kv.Key, kv => (object)kv.Value);
            _data = DataSemantics.Apply(model, before, _data, action, r.Instance!, args, reported);
            if (DoubleData.Contains(action.Name)) _data = DataSemantics.Apply(model, before, _data, action, r.Instance!, args, reported);
        }
        return new Reply
        {
            Result = "done",
            Artifacts = [new Artifact("log", $"/tmp/fake/{r.Action}.log")],
            Fields = Report.Count == 0 ? null : Report.ToDictionary(kv => kv.Key, kv => (System.Text.Json.Nodes.JsonNode?)kv.Value),
        };
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
