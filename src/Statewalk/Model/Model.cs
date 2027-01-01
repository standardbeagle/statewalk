namespace Statewalk.Model;

/// <summary>
/// A state of a machine. Terminal and unborn states may have no step out without being a deadlock (<see cref="MachineDef.Ends"/>).
/// <paramref name="Observe"/> is the contract's sentence for how a person or a client sees the state
/// (for example "the row shows the Running badge"); <paramref name="ObserveAs"/> is the name the driver
/// answers with, shared by states the product shows the same way.
/// </summary>
public sealed record StateDef(string Name, bool Terminal, bool Unborn, string ObserveAs, string? Description, string? Observe = null)
{
    /// <summary>For a state that is a view of its machine's fields (<c>when="notice == closed"</c>): when an instance is in it.</summary>
    public Expr? When { get; init; }

    public string? WhenText { get; init; }

    /// <summary>It states which browser steps it supports, or that it does not (<see cref="BrowserSteps"/>).</summary>
    public bool SaysSupport { get; init; }
}

/// <summary>
/// A change to other records, <c>change "item" { to "Held"; set "holder" "self"; }</c>: the one a reference field names, or every other
/// record of a machine for which <see cref="Where"/> holds. <see cref="Resolver"/> writes it out as effects and data ops with a
/// condition each; this is what the model's author wrote.
/// </summary>
public sealed record ChangeDef(string Target, Expr? Where, string? WhereText, string? To, IReadOnlyList<DataOp> DataOps, int Line)
{
    public override string ToString() =>
        $"change {Target}{(WhereText == null ? "" : $" where {WhereText}")}: {string.Join("; ", (To == null ? [] : new[] { $"to {To}" }).Concat(DataOps.Select(o => o.ToString())))}";
}

/// <summary>A name for an expression over a machine's records (<c>let "fits" "have + units &lt;= 3"</c>), read as if it were a field.</summary>
public sealed record LetDef(string Name, string Text, Expr Expr, int Line);

/// <summary>
/// One move of an action: the acting instance goes from <see cref="From"/> to <see cref="To"/>. Its
/// <see cref="Data"/> ops and <see cref="Effects"/> apply only when this move is the one taken, after the
/// action's own. <see cref="Surface"/>, when declared, names the adapters that have a way to perform the
/// move (<c>surface="api"</c>); every other adapter has none, so the runner never asks it to (a no-op move
/// is passed over, any other move is not checked) and coverage counts the move as satisfied there.
/// </summary>
public sealed record Move(string From, string To, IReadOnlyList<DataOp>? Data = null)
{
    public IReadOnlyList<DataOp> DataOps => Data ?? [];

    public IReadOnlyList<Effect> Effects { get; init; } = [];

    /// <summary>Which of the action's cases this is, from 1; 0 for a declared move.</summary>
    public int Case { get; init; }

    /// <summary>The adapters with a way to perform the move; null: every adapter.</summary>
    public IReadOnlyList<string>? Surface { get; init; }

    /// <summary>For a <see cref="BrowserStep"/> of a state: the fields that have the value they had before it.</summary>
    public IReadOnlyList<string> Keeps { get; init; } = [];

    /// <summary>False only when the move declares a surface and the adapter is not in it (a null adapter has every surface).</summary>
    public bool HasSurface(string? adapter) => Surface == null || adapter == null || Surface.Contains(adapter);
}

/// <summary>
/// One of an action's cases, tried in order: the first whose <see cref="When"/> holds is taken (null: <c>else</c>). It moves
/// the instance to <see cref="To"/>, or leaves it where it is, and makes its own changes after the action's.
/// </summary>
public sealed record CaseDef(Expr? When, string? WhenText, string? To, IReadOnlyList<DataOp> DataOps, IReadOnlyList<Effect> Effects)
{
    public IReadOnlyList<ChangeDef> Changes { get; init; } = [];

    public override string ToString() => WhenText == null ? "else" : $"case \"{WhenText}\"";
}

/// <summary>Values by name, compared by value: what an action's deciding parameters are bound to.</summary>
public sealed class ArgValues(IReadOnlyList<(string Name, object Value)> values) : Dictionary<string, object>(values.Select(v => KeyValuePair.Create(v.Name, v.Value)), StringComparer.Ordinal), IEquatable<ArgValues>
{
    private readonly IReadOnlyList<(string Name, object Value)> _values = values;

    public new object? this[string name] => TryGetValue(name, out var v) ? v : null;

    public bool Equals(ArgValues? other) => other != null && _values.SequenceEqual(other._values);

    public override bool Equals(object? obj) => obj is ArgValues a && Equals(a);

    public override int GetHashCode() => _values.Aggregate(0, (h, v) => HashCode.Combine(h, v.Name, v.Value));

    public override string ToString() => string.Join(", ", _values.Select(v => $"{v.Name}={Statewalk.Model.Values.Text(v.Value)}"));
}

/// <summary>
/// How an environment action moves the system's clock: by a duration (<see cref="By"/>, ISO 8601 such
/// as <c>P7D</c>) or to a named instant the driver resolves for its fixture (<see cref="To"/>, such as
/// <c>deadline</c>), or, with neither, as far as the driver knows the action needs. The runner sends such
/// a step as <c>advance</c>, to a driver whose hello lists the <c>clock</c> capability.
/// </summary>
public sealed record ClockDef(string? By, string? To);

/// <summary>
/// A change an action makes to instances other than the one it acts on. With <see cref="Instance"/> it
/// changes that instance; with <see cref="Machine"/> it changes every other instance of the machine that
/// is in <see cref="From"/>. An instance not in <see cref="From"/> is left as it is.
/// </summary>
public sealed record Effect(string? Instance, string? Machine, string From, string To)
{
    /// <summary>For one written out from a <see cref="ChangeDef"/>: when it applies, whatever state the instance is in.</summary>
    public Expr? When { get; init; }
}

/// <summary>
/// A parameter an action takes. Its domain is typed: <c>int</c> and <c>minutes</c> may declare
/// <see cref="Min"/> and <see cref="Max"/>, <c>string</c> may declare <see cref="MinLength"/> and
/// <see cref="MaxLength"/>, <c>choice</c> lists its choices, <c>bool</c> is true or false. A value
/// outside the domain is an attempt the model forbids (reason <c>param</c>); <see cref="Refusal"/> is the
/// code the product answers it with, when the spec names one. Generation varies each parameter over its
/// boundary values and one value of each class (<see cref="Params"/>).
/// </summary>
public sealed record ParamDef(
    string Name,
    string Type,
    string? Default,
    IReadOnlyList<string> Choices,
    long? Min = null,
    long? Max = null,
    long? MinLength = null,
    long? MaxLength = null,
    string? Refusal = null,
    string? Description = null)
{
    public bool IsInt => Type is "int" or "minutes";

    /// <summary>The machine one of whose records is asked for; the choices are then their names.</summary>
    public string? Ref { get; init; }

    /// <summary>Whether its values are the actors, so that a role stands for those who have it.</summary>
    public bool NamesActors { get; init; }
}

/// <summary>
/// A value the driver reports in its <c>done</c> reply's <c>fields</c> (for example the minutes a timer
/// ran by the driver's own clock), which data ops read as <c>reported.NAME</c>. <see cref="Min"/>,
/// <see cref="Max"/> and <see cref="Default"/> bound it for model checking.
/// </summary>
public sealed record ReportDef(string Name, string Type, long? Min, long? Max, string? Default, string? Description);

/// <summary>
/// A typed value every instance of a machine carries: <c>int</c>, <c>minutes</c> (an int the product may
/// show as <c>H:MM</c>), <c>string</c>, <c>bool</c>, <c>choice</c> (one of <see cref="OneOf"/>) or <c>set</c> (any of them, see <see cref="SetValue"/>). An int between
/// <see cref="Min"/> and <see cref="Max"/> never leaves that range: a step that takes it out is a fault in the model. <see cref="Tolerance"/> is how far an observed int may be from
/// the model's and still agree (for values that depend on real time). <see cref="Bound"/> limits model
/// checking: no step is explored from a world where the value exceeds it.
/// </summary>
public sealed record FieldDef(string Name, string Machine, string Type, object Initial, long Tolerance, long? Bound, string? Observe, string? Description)
{
    public IReadOnlyList<string> OneOf { get; init; } = [];

    /// <summary>The machine whose records the field refers to; its values are then their names, or none.</summary>
    public string? Ref { get; init; }

    /// <summary>Whether its values are the actors, so that a role stands for those who have it.</summary>
    public bool NamesActors { get; init; }

    public long? Min { get; init; }

    public long? Max { get; init; }

    public bool IsInt => Type is "int" or "minutes";

    /// <summary>The type an expression sees: int, string, bool or set.</summary>
    public string ValueType => IsInt ? "int" : Type is "bool" or "set" ? Type : "string";

    /// <summary>Whether a value of the type is one the field takes: in its range, one of its words, or a set of them.</summary>
    public bool Takes(object value) => value switch
    {
        long n => !(n < Min || n > Max),
        string s when Type == "choice" => OneOf.Contains(s),
        string s when Type == "set" => SetValue.Members(s).All(OneOf.Contains),
        _ => true,
    };
}

/// <summary>
/// One change to a field: <c>set</c> (to a value), <c>add</c> (an int value, saturating at <see cref="Cap"/>
/// when one is declared) or <c>keep</c> (states that the field does not change; every field an action
/// does not set or add is kept anyway). <see cref="Instance"/> null means the instance the action acts on.
/// Values are read from the world before the step.
/// </summary>
public sealed record DataOp(string Kind, string? Instance, string Field, Expr? Value, string? ValueText, long? Cap, int Line)
{
    /// <summary>For one written out from a <see cref="ChangeDef"/>: when it applies.</summary>
    public Expr? When { get; init; }

    public string Target => Instance == null ? Field : $"{Instance}.{Field}";

    public override string ToString() => Kind switch
    {
        "keep" => $"keep {Target}",
        "add" => $"add {Target} {ValueText}{(Cap == null ? "" : $" (cap {Cap})")}",
        _ => $"set {Target} {ValueText}",
    };
}

/// <summary>
/// A refusal code the spec names for an action, and when the product answers with it: the instance's
/// states (<see cref="From"/>; empty for any), the model's reason (<c>state</c>, <c>guard</c>, <c>role</c>
/// or <c>param</c>) and the actor's role. <see cref="Text"/> is the spec's copy for it, when it names one.
/// </summary>
public sealed record RefusalDef(string Code, IReadOnlyList<string> From, string? Reason, string? Role, string? Text, string? Description)
{
    /// <summary>What must be so for this to be the answer (<c>when="not owned"</c>); null: anything.</summary>
    public Expr? When { get; init; }

    public string? WhenText { get; init; }

    public bool Matches(string fromState, string reason, string role) =>
        (From.Count == 0 || From.Contains(fromState)) && (Reason == null || Reason == reason) && (Role == null || Role == role);
}

/// <summary>
/// An accessible control a person uses for an action: the names of the controls in order (a sidebar
/// button, then a dialog's submit). <see cref="Adapter"/> and <see cref="From"/> narrow where it applies.
/// </summary>
public sealed record ControlDef(IReadOnlyList<string> Names, string? Adapter, IReadOnlyList<string> From, string? Description);

/// <summary>What a rule without a step bound may assume about an action's turn (<c>fair="weak"</c>), for each instance by itself and whatever the parameters are.</summary>
public enum Fairness
{
    /// <summary>Nothing: it may be passed over for ever.</summary>
    None,

    /// <summary>A step that stays possible is taken in the end.</summary>
    Weak,

    /// <summary>A step that is possible again and again is taken in the end, also when it is not possible all the time.</summary>
    Strong,
}

/// <summary>
/// An action of a machine. <see cref="Creates"/> marks an action that brings an instance into being
/// (its moves leave an unborn state). <see cref="Environment"/> marks something the world does (time
/// passing) that the product cannot refuse, so refusal checks never try it.
/// <paramref name="RequiresIsBound"/>: the requires expresses the model's own bound (an instance it does
/// not declare), not a product rule, so a world where it fails is never probed for a refusal.
/// <paramref name="RequiresWaits"/>: where the requires does not hold, the product neither performs nor refuses the
/// attempt: it waits (on a lock, for a free place).
/// </summary>
public sealed record ActionDef(
    string Name,
    string Machine,
    IReadOnlyList<Move> Moves,
    IReadOnlyList<string> Roles,
    Expr? Requires,
    string? RequiresText,
    IReadOnlyList<Effect> Effects,
    IReadOnlyList<ParamDef> Params,
    bool Creates,
    bool Environment,
    string? Description,
    bool RequiresIsBound = false,
    bool RequiresWaits = false)
{
    /// <summary>What the action does in order of trying, in place of moves; empty when it has moves.</summary>
    public IReadOnlyList<CaseDef> Cases { get; init; } = [];

    /// <summary>
    /// The values of the parameters that decide something (<see cref="Model.Bindings"/>); null on the action as it is declared.
    /// A step carries its action bound, so whoever takes or repeats it needs no more than the step.
    /// </summary>
    public ArgValues? Bound { get; init; }

    /// <summary>What a guard, a case or a value calls whoever performs the action: <c>requires "actor != submitter"</c>.</summary>
    public const string Actor = "actor";

    /// <summary>Who performs the action, where it reads that; null when it does not, or on the action as it is declared.</summary>
    public string? BoundActor => Params.Any(p => p.Name == Actor) ? null : Bound?[Actor] as string;

    /// <summary>The same declared action, whatever either is bound to.</summary>
    public bool SameAs(ActionDef other) => Name == other.Name && Machine == other.Machine;

    /// <summary>Data ops that apply whichever move is taken.</summary>
    public IReadOnlyList<DataOp> DataOps { get; init; } = [];

    /// <summary>Changes to other records that apply whichever move is taken, as written.</summary>
    public IReadOnlyList<ChangeDef> Changes { get; init; } = [];

    /// <summary>
    /// Nobody performs the action: it is taken in the same step as whatever makes its guard true (a commit frees the
    /// lock, and the statement that waited for it runs on).
    /// </summary>
    public bool Follows { get; init; }

    /// <summary>What goes wrong (a lost reply, a crash): an <see cref="EventuallyDef"/> speaks of the time when it no longer happens.</summary>
    public bool Fault { get; init; }

    /// <summary>Whether it sends something, as the model states it; null when the model does not say (<see cref="BrowserSteps"/>).</summary>
    public bool? Sends { get; init; }

    /// <summary>The browser step it is, written out from what a state or a sending action declares; null for an action of the model's own.</summary>
    public BrowserStep? Browser { get; init; }

    /// <summary>What may be assumed about its turn: its own <c>fair=</c>, else its machine's.</summary>
    public Fairness Fair { get; init; }

    public IReadOnlyList<ReportDef> Reports { get; init; } = [];

    public IReadOnlyList<RefusalDef> RefusalCodes { get; init; } = [];

    public IReadOnlyList<ControlDef> Controls { get; init; } = [];

    /// <summary>Roles that have no route to even attempt the action: their refusal probes are listed not checked, never sent.</summary>
    public IReadOnlyList<string> NoRoute { get; init; } = [];

    /// <summary>For an environment action that is time passing: how the driver moves the clock (sent as <c>advance</c>).</summary>
    public ClockDef? Clock { get; init; }

    /// <summary>The effects the action may have on an instance in a state: its own, then the move's, or those of every case.</summary>
    public IEnumerable<Effect> EffectsFrom(string state) =>
        Cases.Count > 0 ? AllEffects : Moves.FirstOrDefault(m => m.From == state) is { } mv ? Effects.Concat(mv.Effects) : Effects;

    /// <summary>Every effect the action may make, whichever move is taken.</summary>
    public IEnumerable<Effect> AllEffects => Effects.Concat(Moves.SelectMany(m => m.Effects)).Concat(Cases.SelectMany(c => c.Effects));

    public bool AllowsRole(string role) => Roles.Count == 0 || Roles.Contains(role);

    /// <summary>The data ops that may apply when the acting instance leaves <paramref name="from"/>: the action's, then the move's, or those of every case.</summary>
    public IEnumerable<DataOp> DataOpsFrom(string from) =>
        Cases.Count > 0 ? AllDataOps : DataOps.Concat(Moves.FirstOrDefault(m => m.From == from)?.DataOps ?? []);

    public IEnumerable<DataOp> AllDataOps => DataOps.Concat(Moves.SelectMany(m => m.DataOps)).Concat(Cases.SelectMany(c => c.DataOps));

    /// <summary>The spec's code for a refusal of this action, or null when the model names none.</summary>
    /// <param name="holding">Which of the codes with a condition have it met there, by position.</param>
    public string? RefusalCodeFor(string fromState, string reason, string role, string holding = "") =>
        RefusalCodes.Where((r, i) => r.When == null || holding.Split(',').Contains(i.ToString(System.Globalization.CultureInfo.InvariantCulture))).FirstOrDefault(r => r.Matches(fromState, reason, role))?.Code;
}

public sealed record InstanceDef(string Name, string Machine, string Initial)
{
    /// <summary>The fields it starts with other than its machine's: <c>instance "d" { set "units" 2; }</c>.</summary>
    public IReadOnlyDictionary<string, object> Initials { get; init; } = new Dictionary<string, object>();

    public object InitialOf(FieldDef field) => Initials.GetValueOrDefault(field.Name) ?? field.Initial;
}

public sealed record MachineDef(string Name, IReadOnlyList<StateDef> States, IReadOnlyList<InstanceDef> Instances, IReadOnlyList<ActionDef> Actions)
{
    public IReadOnlyList<FieldDef> Fields { get; init; } = [];

    public IReadOnlyList<LetDef> Lets { get; init; } = [];

    /// <summary>What its states and actions support of the browser, as actions. <see cref="Actions"/> does not hold them: they lead nowhere those do not lead.</summary>
    public IReadOnlyList<ActionDef> BrowserSteps { get; init; } = [];

    /// <summary>The action of that name a scenario can ask for, a browser step as well.</summary>
    public ActionDef? ActionNamed(string name) => Actions.FirstOrDefault(a => a.Name == name) ?? BrowserSteps.FirstOrDefault(a => a.Name == name);

    /// <summary>Its states are views of its fields: no step sets one, and each instance is in the one whose condition holds.</summary>
    public bool IsView
    {
        get
        {
            for (var i = 0; i < States.Count; i++)
                if (States[i].When != null) return true;
            return false;
        }
    }

    /// <summary>False for a name no state has, as when no view or more than one holds.</summary>
    public bool Unborn(string state)
    {
        for (var i = 0; i < States.Count; i++)
            if (States[i].Name == state) return States[i].Unborn;
        return false;
    }

    public StateDef State(string name)
    {
        for (var i = 0; i < States.Count; i++)
            if (States[i].Name == name) return States[i];
        throw new InvalidOperationException($"machine '{Name}' has no state '{name}'");
    }

    public bool HasState(string name) => States.Any(s => s.Name == name);

    /// <summary>
    /// Whether an instance in <paramref name="state"/> has nothing left to do. A machine with no actions of its own (a
    /// lock, a file, moved by the others' effects) or only such as follow another's never acts, so each of its states is such an end, unless it marks
    /// some terminal: then those are its ends, and a run that finishes in another (a lock still held) is a deadlock.
    /// </summary>
    public bool Ends(StateDef state) =>
        state.Terminal || state.Unborn || Actions.All(a => a.Follows) && !States.Any(s => s.Terminal);

    public FieldDef? Field(string name) => Fields.FirstOrDefault(f => f.Name == name);
}

public sealed record ActorDef(string Name, string Role);

/// <summary>
/// A rule that must hold in every reachable world. With <see cref="Machine"/> it is declared inside a
/// machine and holds for each of its instances that exists (is not unborn), with <c>self</c> and bare
/// field names meaning that instance.
/// </summary>
public sealed record InvariantDef(string Name, string Text, Expr Expr, string? Machine = null)
{
    /// <summary>True when the rule reads a field, so only data checks (the runner, data exploration, TLC) can judge it.</summary>
    public bool ReadsData => Expr.Names().Any(n => n.Kind is "field");

    /// <summary>The machines whose states or data the rule reads.</summary>
    public IReadOnlySet<string> Reads(Model model)
    {
        var machines = new HashSet<string>(StringComparer.Ordinal);
        if (Machine != null) machines.Add(Machine);
        foreach (var (kind, name, scope) in Expr.Names())
        {
            if (kind == "machine") machines.Add(name);
            var instance = kind == "instance" ? name : kind == "field" ? scope : null;
            if (instance != null && model.IndexOf(instance) >= 0) machines.Add(model.MachineOf(instance).Name);
        }
        return machines;
    }
}

/// <summary>
/// What must come true again from every reachable world, once no <see cref="ActionDef.Fault"/> happens any more: in at most
/// <paramref name="Within"/> steps whoever takes them, or, without it, in the end on every way that is fair (<see cref="ActionDef.Fair"/>). Judged by exploring (<see cref="Engine.Eventually"/>): no single run can show it.
/// </summary>
public sealed record EventuallyDef(string Name, string Text, Expr Expr, long? Within);

/// <summary>
/// A page of the application: the states a record is in when somebody comes to it (<c>Machine.State</c>) and the actions that belong to it
/// (<c>Machine.action</c> or <c>Machine.*</c>).
/// </summary>
public sealed record PageDef(string Name, IReadOnlyList<string> Starts, IReadOnlyList<string> Actions)
{
    public bool Has(ActionDef a) => !a.Follows && Actions.Any(p => Binders.BinderDef.Names(p, a));
}

/// <summary>What a model is for, and so what a result of it proves.</summary>
public enum ModelKind
{
    /// <summary>Describes the application, and is driven against its real code. Until a driver has run it, nothing of the application is tested.</summary>
    Application,

    /// <summary>Thinks a design through, on its own or with an abstract driver. No result of it says anything about the application.</summary>
    Concept,
}

/// <summary>
/// The levels of an application that one model can run through, lowest first: each is built on the one before it, so the first at which the
/// product differs from the model is where a fault is.
/// </summary>
public static class Level
{
    public const string Classes = "classes", Api = "api", Ui = "ui";

    public static readonly IReadOnlyList<string> All = [Classes, Api, Ui];

    /// <summary>How much of the model runs there. A user interface is slow, and shows few refusals.</summary>
    public static string Depth(string level) => level == Ui ? "every move once, and the refusals a user can see" : "every move, every pair of moves and every refusal";
}

/// <summary>A typed model of one or more lifecycles: the single source the checks, exports and runner read.</summary>
public sealed record Model(
    string Name,
    string? Fixture,
    IReadOnlyList<MachineDef> Machines,
    IReadOnlyList<ActorDef> Actors,
    IReadOnlyList<InvariantDef> Invariants,
    string SourceFile)
{
    /// <summary>An application model unless its file says otherwise, so a model nobody has sorted yet is never taken for one that needs no driver.</summary>
    public ModelKind Kind { get; init; } = ModelKind.Application;

    /// <summary>The kind as the model language and the JSON write it.</summary>
    public string KindName => Kind == ModelKind.Concept ? "concept" : "application";

    /// <summary>The <see cref="Level"/>s the model has to run at, lowest first; empty when each obligation is checked once, wherever that is cheapest.</summary>
    public IReadOnlyList<string> Levels { get; init; } = [];

    /// <summary>The pages somebody can work on alone; none on a variant.</summary>
    public IReadOnlyList<PageDef> Pages { get; init; } = [];

    /// <summary>The variants the model's file declares; none on a variant itself.</summary>
    public IReadOnlyList<VariantDef> Variants { get; init; } = [];

    public IReadOnlyList<EventuallyDef> Eventually { get; init; } = [];

    /// <summary>The rules without a step bound, which alone rely on fairness.</summary>
    public IEnumerable<EventuallyDef> InTheEnd => Eventually.Where(e => e.Within == null);

    /// <summary>Whether a rule of that name can break: an invariant, or what must come true in the end.</summary>
    public bool HasRule(string name) => Invariants.Any(i => i.Name == name) || Eventually.Any(e => e.Name == name);

    private Model? _whole;

    /// <summary>The model with all its actions, when this is the part of it that one binder performs; else itself.</summary>
    internal Model Whole { get => _whole ?? this; init => _whole = value; }

    // Made when first asked for. The workers of a run share the model, so whoever comes first, all get the one that was kept.
    private Dictionary<string, int>? _instanceIndex;
    private Dictionary<(string, string), int>? _slotIndex;

    /// <summary>Every instance across machines, in declaration order: the slots of a <see cref="World"/>.</summary>
    public IReadOnlyList<InstanceDef> Instances { get; } = Machines.SelectMany(m => m.Instances).ToList();

    /// <summary>Every (instance, field) pair, in declaration order: the slots of a <see cref="DataValues"/>.</summary>
    public IReadOnlyList<(InstanceDef Instance, FieldDef Field)> DataSlots { get; } =
        Machines.SelectMany(m => m.Instances.SelectMany(i => m.Fields.Select(f => (i, f)))).ToList();

    private Dictionary<string, IReadOnlyList<string>>? _instancesOf;

    /// <summary>The names of a machine's instances, as <see cref="Instances"/> has them.</summary>
    public IReadOnlyList<string> InstancesOf(string machine) =>
        (_instancesOf ?? LazyInitializer.EnsureInitialized(ref _instancesOf, () => Instances.GroupBy(i => i.Machine).ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g.Select(i => i.Name)], StringComparer.Ordinal)))
        .GetValueOrDefault(machine) ?? [];

    public bool HasData => DataSlots.Count > 0;

    public IEnumerable<ActionDef> Actions => Machines.SelectMany(m => m.Actions);

    /// <summary>The browser steps of every machine (<see cref="MachineDef.BrowserSteps"/>).</summary>
    public IEnumerable<ActionDef> BrowserSteps => Machines.SelectMany(m => m.BrowserSteps);

    /// <summary>Whether a step can bring others with it (<see cref="ActionDef.Follows"/>).</summary>
    public bool HasFollows
    {
        get
        {
            // Asked at every step. A copy of the model with other machines brings the old answer along, so it says for which it holds.
            var known = _follows;
            if (known == null || !ReferenceEquals(known.Item1, Machines)) _follows = known = Tuple.Create(Machines, Actions.Any(a => a.Follows));
            return known.Item2;
        }
    }

    private Tuple<IReadOnlyList<MachineDef>, bool>? _follows;
    private Deciding? _deciding;

    /// <summary>
    /// Settled when the model is read, and kept by every copy of it with fewer actions or rules (what one binder performs):
    /// a step means the same in all of them.
    /// </summary>
    private Deciding Deciding => _deciding ?? LazyInitializer.EnsureInitialized(ref _deciding, () => new Deciding(this));

    /// <summary>
    /// Whether data decides what happens: a guard, a case, a view or an eventually reads a field or a parameter, or a field
    /// says which values it may have. Then the fields the rules read are part of each <see cref="World"/>, and one search
    /// judges everything.
    /// </summary>
    public bool Decides => Deciding.Any;

    /// <summary>Whether the slot of <see cref="DataSlots"/> is part of the worlds: some guard, case, view or rule depends on it.</summary>
    public bool IsFact(int slot) => Deciding.Facts[slot];

    /// <summary>Whether some expression reads through a reference, which can be none.</summary>
    public bool ReadsThrough => Deciding.ReadsThrough;

    /// <summary>The action once for each combination of the parameters that decide something: itself when none does.</summary>
    public IReadOnlyList<ActionDef> Bindings(ActionDef action) => action.Bound == null && Deciding.Any ? Deciding.Bindings(action) : [action];

    /// <summary>The action with its deciding parameters, and who performs it where it reads that, bound to what a step gives; null when one of them is outside its domain.</summary>
    public ActionDef? Bind(ActionDef action, IReadOnlyDictionary<string, string>? args, string? actor) => Deciding.Any ? Deciding.Bind(action, args, actor) : action;

    /// <summary>Whether the action reads who performs it.</summary>
    public bool ReadsActor(ActionDef action) => Deciding.Any && Deciding.ReadsActor(action);

    /// <summary>The parameters of an action that decide something.</summary>
    public IReadOnlyList<ParamDef> DecidingParams(ActionDef action) => Deciding.Any ? Deciding.ParamsOf(action) : [];

    private Tuple<IReadOnlyList<MachineDef>, IReadOnlyList<ActorDef>, Engine.BoundAction[]>? _bound;

    /// <summary>Each action once for each of its <see cref="Bindings"/>, in declaration order: all that a step or an attempt can be made of.</summary>
    internal Engine.BoundAction[] BoundActions
    {
        get
        {
            var known = _bound;
            if (known == null || !ReferenceEquals(known.Item1, Machines) || !ReferenceEquals(known.Item2, Actors))
                _bound = known = Tuple.Create(Machines, Actors, Machines.SelectMany(m => m.Actions.SelectMany(a => Bindings(a).Select(b => new Engine.BoundAction(this, m, a, b)))).ToArray());
            return known.Item3;
        }
    }

    public MachineDef Machine(string name)
    {
        for (var i = 0; i < Machines.Count; i++)
            if (Machines[i].Name == name) return Machines[i];
        throw new InvalidOperationException($"the model has no machine '{name}'");
    }

    public MachineDef MachineOf(string instance) => Machine(Instances[IndexOf(instance)].Machine);

    public int IndexOf(string instance)
    {
        var index = _instanceIndex ?? LazyInitializer.EnsureInitialized(ref _instanceIndex, () => Instances.Select((inst, i) => (inst.Name, i)).ToDictionary(p => p.Name, p => p.i, StringComparer.Ordinal));
        return index.TryGetValue(instance, out var i) ? i : -1;
    }

    /// <summary>The data slot of an instance's field, or -1.</summary>
    public int SlotOf(string instance, string field)
    {
        var index = _slotIndex ?? LazyInitializer.EnsureInitialized(ref _slotIndex, () => DataSlots.Select((s, i) => (s, i)).ToDictionary(p => (p.s.Instance.Name, p.s.Field.Name), p => p.i));
        return index.TryGetValue((instance, field), out var i) ? i : -1;
    }

    /// <summary>This model made anew around other machines. A copy by <c>with</c> keeps the old ones' instances, which a pass with other starting values must not.</summary>
    public Model Around(IReadOnlyList<MachineDef> machines) => new(Name, Fixture, machines, Actors, Invariants, SourceFile) { Kind = Kind, Levels = Levels, Eventually = Eventually, Pages = Pages, Variants = Variants };

    public ActorDef? Actor(string name) => Actors.FirstOrDefault(a => a.Name == name);

    public ActionDef? Action(string name) => Actions.FirstOrDefault(a => a.Name == name);

    public World Initial
    {
        get
        {
            var world = new World(Instances.Select(i => i.Initial).ToArray());
            return Decides ? Engine.Semantics.Viewed(this, world.With(new DataValues([.. DataSlots.Select((s, i) => IsFact(i) ? s.Instance.InitialOf(s.Field) : Unknown.Value)]))) : world;
        }
    }

    public DataValues InitialData => new(DataSlots.Select(s => s.Instance.InitialOf(s.Field)).ToArray());
}
