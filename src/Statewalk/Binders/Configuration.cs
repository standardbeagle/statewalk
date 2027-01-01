using System.Text.Json.Nodes;
using Statewalk.Driver;
using Statewalk.Engine;
using Statewalk.Model;

namespace Statewalk.Binders;

/// <summary>
/// What a binder's part of a flow needs before it can act or look, and what it gives to those after it:
/// <c>bind "Week.create" { needs "actor.session"; gives "self.id" }</c>. <see cref="Of"/> is an action, <c>Machine.*</c>, a machine
/// (looking at it) or <c>reset</c>. Only identities are passed on (an id, a session, a token), never what a record should hold.
/// </summary>
public sealed record NodeBind(string Of, IReadOnlyList<string> Needs, IReadOnlyList<string> Gives)
{
    public const string Reset = "reset";

    public bool About(ActionDef a) => BinderDef.Names(Of, a);
}

/// <summary>A binder in a configuration, with the actions it serves there; every one it performs when <see cref="Only"/> is empty.</summary>
public sealed record PartUse(BinderDef Binder, IReadOnlyList<string> Only)
{
    public bool Serves(ActionDef a) => Binder.CanPerform(a) && (Only.Count == 0 || Only.Any(p => BinderDef.Names(p, a)));
}

/// <summary>Whose value a name means: <c>actor.session</c> is of who acts, <c>self.id</c> of the record acted on, <c>on.id</c> of the record a parameter names.</summary>
internal static class Handed
{
    public static (string Owner, string Value) Split(string name) => (name[..name.IndexOf('.')], name[(name.IndexOf('.') + 1)..]);

    /// <summary>What is wrong with a name at an action, at a machine that is looked at (no action) or at a reset (neither); null when nothing.</summary>
    public static string? Wrong(string name, Model.Model model, IReadOnlyList<ActionDef> actions, string? machine)
    {
        if (name.Split('.') is not [{ Length: > 0 } owner, { Length: > 0 }]) return "is not of the form owner.value, such as self.id";
        if (actions.Count > 0)
            return owner is "actor" or "self" || actions.All(a => a.Params.Any(p => p.Name == owner && p.Ref != null)) ? null : $"speaks of '{owner}', which is not actor, not self and no param of it that names a record";
        if (machine != null) return owner == "self" ? null : "can only be of self: nobody acts when a record is looked at";
        return owner == "actor" || model.Machines.Any(m => m.Name == owner) ? null : $"speaks of '{owner}'; a reset gives values of actor (each of them) or of a machine (each of its records)";
    }

    /// <summary>
    /// What a flow lacks: a step or a look that needs a value nothing before it gave, on some path the model allows. Found on the
    /// model alone, before anything runs.
    /// </summary>
    public static IReadOnlyList<string> Lacks(BinderSpace at)
    {
        var (model, binder) = (at.Model, at.Binder);
        if (!binder.HasBinds) return [];
        var problems = new List<string>();
        var told = new HashSet<(string, string)>();
        bool Exists(World w, string instance) => !model.MachineOf(instance).Unborn(w[model.IndexOf(instance)]);
        void Look(World w, IReadOnlySet<string> held)
        {
            foreach (var i in model.Instances.Where(i => binder.CanObserve(i.Machine) && Exists(w, i.Name)))
            foreach (var need in binder.BindOf(i.Machine)?.Needs ?? [])
                if (!held.Contains($"{i.Name}.{Split(need).Value}")) Lack(i.Machine, need, $"looking at {i.Name}", w);
        }
        void Lack(string node, string need, string what, World w)
        {
            if (!told.Add((node, need))) return;
            var path = at.Space.PathTo(w);
            problems.Add($"binder '{binder.Name}': {what} needs {need}, which nothing gave {(path.Count == 0 ? "at the reset" : $"on the way there ({string.Join(", ", path)})")}");
        }
        // What is there in a world whichever way it was reached.
        var held = new Dictionary<World, HashSet<string>> { [model.Initial] = [.. AtReset(model, binder.BindsOf(NodeBind.Reset).SelectMany(b => b.Gives), i => Exists(model.Initial, i))] };
        var from = at.Space.Edges.ToLookup(e => e.From);
        var open = new Queue<World>([model.Initial]);
        while (open.TryDequeue(out var w))
            foreach (var e in from[w])
            {
                var after = held[w].Union(e.Step.Action is var a && binder.BindOf(a) is { } bind ? bind.Gives.SelectMany(g => Owners(model, e.Step, g) is [var one] ? [one] : Array.Empty<string>()) : []);
                if (held.TryGetValue(e.To, out var known))
                {
                    var before = known.Count;
                    known.IntersectWith(after);
                    if (known.Count == before) continue;
                }
                else held[e.To] = [.. after];
                open.Enqueue(e.To);
            }
        foreach (var (w, there) in held)
        {
            Look(w, there);
            foreach (var e in from[w])
            foreach (var need in binder.BindOf(e.Step.Action)?.Needs ?? [])
                if (Owners(model, e.Step, need).Any(o => !there.Contains(o))) Lack($"{e.Step.Action.Machine}.{e.Step.Action.Name}", need, e.Step.ToString(), w);
        }
        return problems;
    }

    public static IEnumerable<string> AtReset(Model.Model model, IEnumerable<string> gives, Func<string, bool> exists) => gives.SelectMany(g =>
    {
        var (owner, value) = Split(g);
        return owner == "actor" ? model.Actors.Select(a => $"{a.Name}.{value}") : model.Machine(owner).Instances.Where(i => exists(i.Name)).Select(i => $"{i.Name}.{value}");
    });

    /// <summary>The values a name can mean at a step: one, or one for each who could act or could be named.</summary>
    private static IReadOnlyList<string> Owners(Model.Model model, Step step, string name)
    {
        var (owner, value) = Split(name);
        return owner switch
        {
            "self" => [$"{step.Instance}.{value}"],
            "actor" => [.. (step.Actor is { } who ? [who] : Semantics.ActorsFor(model, step.Action).Select(a => a.Name)).Select(a => $"{a}.{value}")],
            _ => [.. (step.Action.Bound?[owner] is string one ? [one] : step.Action.Params.First(p => p.Name == owner).Choices).Select(i => $"{i}.{value}")],
        };
    }
}

/// <summary>
/// The parts of a configuration as one driver: each step goes to the part that serves it, each look to the first that observes the
/// machine, and what one gave goes to those that need it. A part is told what it needs as <c>given</c>, and answers with <c>gives</c>.
/// </summary>
public sealed class ConfiguredDriver : IDriver, IDriverLifetime
{
    private readonly BinderDef _binder;
    private readonly Model.Model _model;
    private readonly List<(PartUse Use, IDriver Driver)> _parts = [];
    private readonly Dictionary<string, JsonNode> _held = new(StringComparer.Ordinal);
    /// <summary>The parts whose hello lists <c>observe-all</c>. The others are asked for one instance at a time, whatever the configuration as a whole can.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<IDriver, bool> _looksAtAll = [];

    /// <summary>The parts whose hello lists <c>ready</c>: the others have nothing to say of it.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<IDriver, bool> _saysReady = [];

    public ConfiguredDriver(BinderDef binder, Model.Model model, Func<BinderDef, IDriver> start)
    {
        (_binder, _model) = (binder, model);
        try
        {
            foreach (var use in binder.Parts) _parts.Add((use, start(use.Binder)));
        }
        catch
        {
            Task.WhenAll(_parts.Select(p => p.Driver.DisposeAsync().AsTask())).GetAwaiter().GetResult();
            throw;
        }
    }

    public bool HasExited => _parts.Any(p => p.Driver is IDriverLifetime { HasExited: true });

    public string? EndFault =>
        string.Join("; ", _parts.Select(p => p.Driver is IDriverLifetime { EndFault: { } fault } ? $"binder '{p.Use.Binder.Name}': {fault}" : null).OfType<string>()) is { Length: > 0 } all ? all : null;

    public async Task<Reply> SendAsync(Request request, CancellationToken ct = default)
    {
        switch (request.Op)
        {
            case "hello":
                var hellos = await Task.WhenAll(_parts.Select(async p => (p, Reply: await SendAsync(p, request with { Adapter = p.Use.Binder.Adapter }, ct))));
                if (hellos.FirstOrDefault(h => !h.Reply.Is("ok")).Reply is { } no) return no;
                return new Reply
                {
                    Result = "ok",
                    Driver = string.Join(" + ", hellos.Select(h => $"{h.p.Use.Binder.Name}: {h.Reply.Driver ?? "?"}")),
                    Adapters = [.. hellos.SelectMany(h => h.Reply.Adapters ?? []).Distinct()],
                    Capabilities = [.. hellos.SelectMany(h => h.Reply.Capabilities ?? []).Distinct()],
                    ReadyActions = _saysReady.IsEmpty ? null : [.. hellos.Where(h => h.Reply.Can("ready")).SelectMany(h => h.Reply.ReadyActions ?? []).Distinct()],
                };
            case "reset":
                _held.Clear();
                var artifacts = new List<Artifact>();
                foreach (var p in _parts)
                {
                    // In order: a part may set up what the next one works on.
                    var reply = await SendAsync(p, request with { Given = _held.Count == 0 ? null : new(_held) }, ct);
                    artifacts.AddRange(reply.Artifacts ?? []);
                    if (!reply.Is("ok")) return reply;
                    var wanted = Handed.AtReset(_model, p.Use.Binder.Binds.Where(b => b.Of == NodeBind.Reset).SelectMany(b => b.Gives), i => !_model.MachineOf(i).Unborn(_model.Initial[_model.IndexOf(i)]));
                    if (Take(p.Use, "reset", wanted.ToDictionary(x => x, x => x), reply) is { } fault) return fault;
                }
                return new Reply { Result = "ok", Artifacts = artifacts.Count == 0 ? null : artifacts };
            case "perform" or "advance":
                return await AskAsync(_parts.First(p => p.Use.Serves(ActionOf(request))), request, ct);
            case "observe" when request.All is { } looks:
                var seen = new Dictionary<Look, Reply>(ReferenceEqualityComparer.Instance);
                foreach (var some in looks.GroupBy(l => _parts.First(p => p.Use.Binder.CanObserve(l.Machine))))
                {
                    var reply = await LookAsync(some.Key, request with { All = [.. some] }, ct);
                    if (!reply.Is("ok")) return reply;
                    foreach (var (look, one) in some.Zip(reply.All!)) seen[look] = one;
                }
                return new Reply { Result = "ok", All = [.. looks.Select(l => seen[l])] };
            case "observe":
                return await AskAsync(_parts.First(p => p.Use.Binder.CanObserve(request.Machine!)), request, ct);
            case "ready":
                var ready = new List<ReadyStep>();
                foreach (var p in _parts.Where(p => _saysReady.ContainsKey(p.Driver)))
                {
                    var reply = await SendAsync(p, request, ct);
                    if (!reply.Is("ok")) return reply;
                    if (reply.Ready == null) return Reply.Fault($"binder '{p.Use.Binder.Name}': the answer to ready has no list of steps");
                    ready.AddRange(reply.Ready);
                }
                return new Reply { Result = "ok", Ready = ready };
            default:
                var all = await Task.WhenAll(_parts.Select(p => SendAsync(p, request, ct)));
                return all.FirstOrDefault(r => !r.Is("ok")) ?? all[0];
        }
    }

    private ActionDef ActionOf(Request request) => _model.Machine(request.Machine!).ActionNamed(request.Action!)!;

    /// <summary>One part, asked whatever the others serve, with the values all of them gave. What it saves holds those of the records, and what it restores brings them back.</summary>
    public IDriver Through(BinderDef binder) => new OnePart(this, _parts.First(p => p.Use.Binder == binder));

    private sealed class OnePart(ConfiguredDriver all, (PartUse Use, IDriver Driver) part) : IDriver
    {
        public async Task<Reply> SendAsync(Request request, CancellationToken ct = default)
        {
            if (request.All != null) return await all.LookAsync(part, request, ct);
            if (request.Op is "perform" or "advance" or "observe") return await all.AskAsync(part, request, ct);
            var reply = await all.SendAsync(part, request.Op == "hello" ? request with { Adapter = part.Use.Binder.Adapter } : request, ct);
            // Who acts signs in anew at every reset: a session of the run that saved is none of this one.
            if (reply.Is("ok") && request.Op == "save") return reply with { Gives = all._held.Where(h => all._model.IndexOf(Handed.Split(h.Key).Owner) >= 0).ToDictionary(h => h.Key, h => h.Value) };
            if (reply.Is("ok") && request.Op == "restore") foreach (var (key, value) in request.Given ?? []) all._held[key] = value;
            return reply;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>Asks one part to look at several instances: in one request when it can, or each by itself.</summary>
    private async Task<Reply> LookAsync((PartUse Use, IDriver Driver) part, Request request, CancellationToken ct)
    {
        if (_looksAtAll.ContainsKey(part.Driver))
        {
            var reply = await SendAsync(part, request with { All = [.. request.All!.Select(l => l with { Given = GivenTo(part.Use, l) })] }, ct);
            return reply.Is("ok") && reply.All?.Count != request.All!.Count ? Reply.Fault($"binder '{part.Use.Binder.Name}': {reply.All?.Count ?? 0} answers for {request.All!.Count} instances") : reply;
        }
        var all = new List<Reply>();
        foreach (var look in request.All!) all.Add(await AskAsync(part, new Request { Op = "observe", Machine = look.Machine, Instance = look.Instance }, ct));
        return new Reply { Result = "ok", All = all };
    }

    /// <summary>
    /// What a look at a record is given. That of a record that exists is known to be there before anything runs; one that is not created yet is
    /// looked at without it: the driver says that there is none.
    /// </summary>
    private Dictionary<string, JsonNode>? GivenTo(PartUse use, Look look)
    {
        var given = (use.Binder.BindOf(look.Machine)?.Needs ?? []).Where(n => _held.ContainsKey(KeyOf(n, look))).ToDictionary(n => n, n => _held[KeyOf(n, look)], StringComparer.Ordinal);
        return given.Count == 0 ? null : given;
        static string KeyOf(string need, Look look) => $"{look.Instance}.{Handed.Split(need).Value}";
    }

    private async Task<Reply> AskAsync((PartUse Use, IDriver Driver) part, Request request, CancellationToken ct)
    {
        if (request.Op == "observe") return await SendAsync(part, request with { Given = GivenTo(part.Use, new Look(request.Machine!, request.Instance!)) }, ct);
        var bind = part.Use.Binder.BindOf(ActionOf(request));
        string Key(string name) => Handed.Split(name) is var (owner, value) && owner == "self" ? $"{request.Instance}.{value}" : owner == "actor" ? $"{request.Actor}.{value}" : $"{request.Args![owner]}.{value}";
        var given = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
        foreach (var need in bind?.Needs ?? [])
        {
            // What a step needs is known to be there before anything runs. An attempt the model forbids has nothing to be made with.
            if (!_held.TryGetValue(Key(need), out var value)) return new Reply { Result = "unsupported", Message = $"nothing has given {Key(need)} yet, which binder '{part.Use.Binder.Name}' needs for it" };
            given[need] = value;
        }
        var reply = await SendAsync(part, request with { Given = given.Count == 0 ? null : given }, ct);
        return reply.Is("done") && Take(part.Use, $"{request.Machine}.{request.Action}", (bind?.Gives ?? []).ToDictionary(g => g, Key), reply) is { } fault ? fault : reply;
    }

    /// <summary>Keeps what a part gave: all it declares, and no more.</summary>
    private Reply? Take(PartUse use, string node, IReadOnlyDictionary<string, string> wanted, Reply reply)
    {
        foreach (var (name, key) in wanted)
        {
            if (reply.Gives?.GetValueOrDefault(name) is not { } value) return Reply.Fault($"binder '{use.Binder.Name}' declares that {node} gives {name}, and its driver gave none");
            _held[key] = value;
        }
        return reply.Gives?.Keys.FirstOrDefault(k => !wanted.ContainsKey(k)) is { } odd ? Reply.Fault($"binder '{use.Binder.Name}' does not declare that {node} gives {odd}, and its driver did") : null;
    }

    private async Task<Reply> SendAsync((PartUse Use, IDriver Driver) part, Request request, CancellationToken ct)
    {
        var reply = await part.Driver.SendAsync(request, ct);
        if (request.Op == "hello" && reply.Can("observe-all")) _looksAtAll[part.Driver] = true;
        if (request.Op == "hello" && reply.Can("ready")) _saysReady[part.Driver] = true;
        return reply.Is("fault") ? reply with { Message = $"binder '{part.Use.Binder.Name}': {reply.Message}" } : reply;
    }

    public async ValueTask DisposeAsync() => await Task.WhenAll(_parts.Select(p => p.Driver.DisposeAsync().AsTask()));
}
