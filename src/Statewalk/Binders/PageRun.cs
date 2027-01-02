using System.Diagnostics;
using System.Text.Json.Nodes;
using Statewalk.Driver;
using Statewalk.Engine;
using Statewalk.Gen;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;

namespace Statewalk.Binders;

/// <summary>
/// A state of the whole product that a page is worked on from: how the flow gets there from a reset, and what is walked on the page from
/// there. For the walk it is the model's first state.
/// </summary>
public sealed record PageStart(string Name, IReadOnlyList<Request> Way, Placement Placement, IReadOnlyList<Scenario> Scenarios)
{
    public BinderSpace At => Placement.Binders[0];
}

/// <summary>What a run of a page showed, and how long it took to get to the page and to walk it.</summary>
public sealed record PageResult(LevelReport Report, IReadOnlyList<ScenarioResult> Results, TimeSpan Arriving, TimeSpan OnPage, Checkpoint? Saved);

/// <summary>
/// One page of the application (<see cref="PageDef"/>), walked alone: the API gets the flow to each state the page starts from, or a
/// <see cref="Checkpoint"/> does. The UI then does every move of the page once and the refusals a user can see, and the API reads the result again.
/// </summary>
public sealed class PageRun
{
    private readonly Model.Model _model;

    /// <summary>What the page is said to do, from wherever in the model. Searched for before a driver starts, as all else.</summary>
    private readonly IReadOnlyList<string> _transitions;

    public PageDef Page { get; }
    public BinderDef Api { get; }
    public BinderDef Ui { get; }
    public IReadOnlyList<PageStart> Starts { get; }

    /// <summary>The two binders as one: what the API gives (an id, a session) goes to the page.</summary>
    public BinderDef Both { get; }

    public PageRun(Model.Model model, BinderFile file, string page)
    {
        _model = model;
        Page = model.Pages.FirstOrDefault(p => p.Name == page) ?? throw new ModelException([$"{model.SourceFile}: the model has no page '{page}' ({(model.Pages.Count == 0 ? "it names none" : "it has " + string.Join(", ", model.Pages.Select(p => p.Name)))})"]);
        BinderDef At(string level) => file.Levels.FirstOrDefault(l => l.Level == level).Binder
            ?? throw new ModelException([$"{model.SourceFile}: page '{page}' is reached at level '{Level.Api}' and walked at level '{Level.Ui}', and the model does not run at '{level}': levels \"{Level.Api}\" \"{Level.Ui}\""]);
        (Api, Ui) = (At(Level.Api), At(Level.Ui));
        if (new[] { Api, Ui }.FirstOrDefault(b => b.IsConfiguration) is { } several) throw new ModelException([$"page '{page}' needs one binder at each level, and '{several.Name}' is a configuration of several"]);
        // A page that is told no id would only show nothing, which looks like a fault of the page.
        static IEnumerable<string> Values(IEnumerable<string> names) => names.Select(n => Handed.Split(n).Value);
        if (Values(Ui.Binds.SelectMany(b => b.Needs)).Except(Values(Api.Binds.SelectMany(b => b.Gives))).ToList() is { Count: > 0 } lacks)
            throw new ModelException([$"page '{page}': binder '{Ui.Name}' needs {string.Join(", ", lacks.Select(l => $"'{l}'"))}, and binder '{Api.Name}', which gets there, gives none"]);
        Both = BinderDef.Of($"{Api.Name}-{Ui.Name}", [new PartUse(Api, []), new PartUse(Ui, [])], model);
        Starts = [.. StartsOf(new BinderSpace(Api, model).Space)];
        _transitions = [.. StateSpace.Explore(model).LocalTransitions().Where(t => model.Actions.Any(a => a.Machine == t.Machine && a.Name == t.Action && Page.Has(a))).Select(t => t.ToString())];
    }

    /// <summary>For each record and each state the page starts from, the nearest state of the whole that has it; what an earlier one shows, a later one does not repeat.</summary>
    private IEnumerable<PageStart> StartsOf(StateSpace reached)
    {
        var worlds = new List<World>();
        foreach (var start in Page.Starts)
        {
            var (machine, state) = Handed.Split(start);
            var found = _model.Machine(machine).Instances.Select(i => reached.States.FirstOrDefault(w => w[_model.IndexOf(i.Name)] == state)).OfType<World>().ToList();
            if (found.Count == 0) throw new ModelException([$"page '{Page.Name}' starts from {start}, and what binder '{Api.Name}' performs gets no record there"]);
            worlds.AddRange(found);
        }
        var shown = new HashSet<string>(StringComparer.Ordinal);
        foreach (var world in worlds.Distinct().OrderBy(w => reached.PathTo(w).Count))
        {
            var (way, from) = WayTo(world, Generator.PathTo(reached, world));
            var ui = Ui with { Performs = [.. _model.Actions.Where(a => Page.Has(a) && Ui.CanPerform(a)).Select(a => $"{a.Machine}.{a.Name}")] };
            var placement = new Placement(from, new BinderFile([ui], []) { Levels = [(Level.Ui, ui)] });
            var made = Generator.ForBinder(placement, placement.Binders[0], shown);
            shown.UnionWith(placement.For(placement.Binders[0]).Select(o => o.Id));
            yield return new PageStart(world.Describe(_model), way, placement, ScenarioParser.Parse(made.Text, $"page-{Page.Name}.feature").Scenarios);
        }
    }

    /// <summary>What to ask for on the way to a world, and the model with nothing but the page, starting there.</summary>
    private (IReadOnlyList<Request> Way, Model.Model From) WayTo(World to, IReadOnlyList<Step> steps)
    {
        var (world, data, way) = (_model.Initial, _model.InitialData, new List<Request>());
        var none = new Dictionary<string, string>();
        foreach (var s in steps)
        {
            way.Add(ScenarioRunner.PerformRequest(_model, world, s, none));
            data = DataSemantics.Apply(_model, world, data, s.Action, s.Instance, Params.Typed(s.Action, none), null);
            world = Semantics.Apply(_model, world, s.Action, s.Instance)!;
        }
        return (way, _model.Around([.. _model.Machines.Select(m => m with
        {
            Instances = [.. m.Instances.Select(i => i with { Initial = to[_model.IndexOf(i.Name)], Initials = m.Fields.ToDictionary(f => f.Name, f => data[_model.SlotOf(i.Name, f.Name)]) })],
            Actions = [.. m.Actions.Where(a => a.Follows || Page.Has(a))],
        })]));
    }

    /// <param name="drivers">The drivers of <see cref="Both"/>, which have been greeted.</param>
    /// <param name="from">The states to restore; null to walk to each.</param>
    /// <param name="save">What the states walked to are saved as made from; null to save none.</param>
    /// <param name="walks">Who walks to the page: the API, unless a comparison wants the UI to.</param>
    public async Task<PageResult> RunAsync(ConfiguredDriver drivers, RunOptions options, TextWriter log, Checkpoint? from = null, CheckpointSource? save = null, BinderDef? walks = null, CancellationToken ct = default)
    {
        var (api, ui) = (drivers.Through(Api), drivers.Through(Ui));
        var (arriving, whole) = (new Stopwatch(), Stopwatch.StartNew());
        var results = new List<ScenarioResult>();
        var rows = new Dictionary<(string Kind, string What), PlaceRow>();
        var states = new Dictionary<string, SavedState>(StringComparer.Ordinal);
        foreach (var start in Starts)
        {
            log.WriteLine($"page {Page.Name} from {start.Name}: {(from != null ? "restored" : start.Way.Count == 0 ? "there after a reset" : string.Join(", ", start.Way.Select(w => $"{w.Action} {w.Instance}")))}");
            var driver = new Arriving(start, drivers, drivers.Through(walks ?? Api), api, ui, arriving, from?.States[start.Name], save == null ? null : s => states[start.Name] = s);
            var run = await new ScenarioScheduler(start.At.Model, options with { Binder = start.At.Binder, Adapter = Ui.Adapter, ReadBack = new ReadBack(Api, api) }, log).RunAsync(start.Scenarios, [driver], Ui.Adapter, ct);
            results.AddRange(run.Results.Select(r => r with { Name = $"{r.Name} [from {start.Name}]" }));
            foreach (var row in PlaceReport.Rows(start.Placement, new Dictionary<string, Evidence> { [Ui.Name] = Evidence.Of(start.At.Binder, "", run.Coverage) }))
                if (!rows.TryGetValue((row.Kind, row.What), out var known) || Better(row, known)) rows[(row.Kind, row.What)] = row;
        }
        // What a page is said to do and none of its starts leads to is a gap in the page's starts, so it is told.
        foreach (var t in _transitions)
            rows.TryAdd(("transition", t), new PlaceRow(PlaceReport.NotBindable, Ui.Name, "transition", t, "no state the page starts from leads there"));
        return new PageResult(Report(results, [.. rows.Values]), results, arriving.Elapsed, whole.Elapsed - arriving.Elapsed,
            // A state the product was not really in is not kept, and neither is one of a run that broke off.
            save == null || states.Count < Starts.Count || results.Any(r => r.Outcome == Outcome.Error || r.Failure?.Kind == ReadBack.NotReached) ? null : new Checkpoint(save, states));
    }

    /// <summary>Which of two starts' rows on one obligation says more: a disagreement, then that it was checked, then a reason other than that this start left it to another.</summary>
    private static bool Better(PlaceRow row, PlaceRow than)
    {
        static int Says(PlaceRow r) => r.Status == PlaceReport.Checked ? 2 : r.Status == PlaceReport.NotBindable ? 0 : r.Note == PlaceReport.NotDone ? 1 : 3;
        return Says(row) > Says(than);
    }

    private LevelReport Report(IReadOnlyList<ScenarioResult> results, IReadOnlyList<PlaceRow> rows)
    {
        var (outcome, message) = results.FirstOrDefault(r => r.Outcome == Outcome.Failed) is { } failed ? (LevelReport.Failed, failed.Failure?.Message)
            : results.FirstOrDefault(r => r.Outcome == Outcome.Error) is { } error ? (LevelReport.Error, error.Failure?.Message)
            : rows.All(r => r.Status != PlaceReport.Checked) ? (LevelReport.Incomplete, "nothing could be checked on the page")
            : rows.Count(r => r.Note == PlaceReport.NotDone) is > 0 and var gaps ? (LevelReport.Incomplete, $"no run did {gaps} of what can be done on the page")
            : (LevelReport.Passed, null);
        return new LevelReport(Level.Ui, Ui.Name, outcome, message, rows);
    }

    /// <summary>The page as a driver that has got to where the page starts once it is reset.</summary>
    private sealed class Arriving(PageStart start, ConfiguredDriver drivers, IDriver walks, IDriver api, IDriver ui, Stopwatch clock, SavedState? restore, Action<SavedState>? save) : IDriver, IDriverLifetime
    {
        private bool _saved;

        public bool HasExited => drivers.HasExited;

        public async Task<Reply> SendAsync(Request request, CancellationToken ct = default)
        {
            if (request.Op != "reset") return await ui.SendAsync(request, ct);
            clock.Start();
            try
            {
                var reset = await drivers.SendAsync(request, ct);
                if (!reset.Is("ok")) return reset;
                return await ArriveAsync(ct) ?? reset;
            }
            finally
            {
                clock.Stop();
            }
        }

        /// <summary>Gets to the page's start; the reply that says why not when it does not.</summary>
        private async Task<Reply?> ArriveAsync(CancellationToken ct)
        {
            if (restore != null)
            {
                var restored = await api.SendAsync(new Request { Op = "restore", Checkpoint = restore.Data, Given = new(restore.Given) }, ct);
                return restored.Is("ok") ? null : Reply.Fault($"the checkpoint of {start.Name} was not restored: {restored.Message ?? restored.Result}");
            }
            foreach (var step in start.Way)
                if (await walks.SendAsync(step, ct) is var done && !done.Is("done"))
                    return Reply.Fault($"on the way to the page, {step.Action} on {step.Instance} as {step.Actor} was answered {done.Result} ({done.Code ?? done.Message})");
            if (save == null || _saved) return null;
            var kept = await api.SendAsync(new Request { Op = "save" }, ct);
            if (!kept.Is("ok") || kept.Checkpoint == null) return Reply.Fault($"no checkpoint of {start.Name}: {kept.Message ?? "the driver answered a save with none"}");
            save(new SavedState(kept.Checkpoint, kept.Gives ?? []));
            _saved = true;
            return null;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
