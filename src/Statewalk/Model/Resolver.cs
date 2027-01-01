using System.Globalization;

namespace Statewalk.Model;

/// <summary>
/// Says what each bare name of an expression means, once every machine is read. A name is a field of the acting machine,
/// else a parameter of the action, else a word of the choice it is compared with or set to: <c>saw == spins</c>,
/// <c>set "notice" "closed"</c>. A field or parameter that is true or false is a condition by itself. An expression that
/// was complete without this comes out as it went in.
/// It also writes out what speaks of other records: a read through a reference (<c>item.holder</c>, <c>item is Held</c>), a
/// <see cref="Over"/>, a <see cref="LetDef"/> and a <see cref="ChangeDef"/> become plain expressions, effects and data ops over
/// the model's instances. The search, the export and the runner meet nothing else.
/// </summary>
internal sealed class Resolver(Model model, List<string> problems)
{
    /// <param name="Self">The instance <c>self</c> stands for, where that is not whichever acts: in a let read from another record.</param>
    /// <param name="It">The record looked at, inside an <see cref="Over"/> or a change.</param>
    /// <param name="Reading">The lets being written out here, outermost first.</param>
    private sealed record Scope(MachineDef? Machine, ActionDef? Action, string Where, string? Self = null, InstanceDef? It = null, IReadOnlyList<LetDef>? Reading = null);

    public Model Run()
    {
        var file = model.SourceFile;
        foreach (var m in model.Machines)
        foreach (var l in m.Lets) Names(l.Expr, new Scope(m, null, $"{file}:{l.Line}: let '{m.Name}.{l.Name}'", Reading: [l]));
        var machines = model.Machines.Select(m => m with
        {
            States = [.. m.States.Select(s => s.When == null ? s : s with { When = Condition(s.When, new Scope(m, null, $"{file}: state '{m.Name}.{s.Name}'")) })],
            Actions = [.. m.Actions.Select(a => Resolved(m, a, new Scope(m, a, $"{file}: action '{m.Name}.{a.Name}'")))],
            BrowserSteps = [.. m.BrowserSteps.Select(a => Resolved(m, a, new Scope(m, a, $"{file}: action '{m.Name}.{a.Name}'")))],
        }).ToList();
        var invariants = model.Invariants.Select(i => i with { Expr = Condition(i.Expr, new Scope(i.Machine == null ? null : model.Machine(i.Machine), null, $"{file}: invariant '{i.Name}'")) }).ToList();
        var eventually = model.Eventually.Select(e => e with { Expr = Condition(e.Expr, new Scope(null, null, $"{file}: eventually '{e.Name}'")) }).ToList();
        return new Model(model.Name, model.Fixture, machines, model.Actors, invariants, file) { Kind = model.Kind, Levels = model.Levels, Eventually = eventually, Pages = model.Pages };
    }

    private ActionDef Resolved(MachineDef m, ActionDef a, Scope scope)
    {
        IReadOnlyList<DataOp> Ops(IReadOnlyList<DataOp> ops) => [.. ops.Select(o => o.Value == null ? o : o with { Value = Value(m, o, scope with { Where = $"{scope.Where} line {o.Line}: {o.Kind} {o.Target}" }) })];
        var changed = Written(a.Changes, scope);
        return a with
        {
            Requires = a.Requires == null ? null : Condition(a.Requires, scope),
            DataOps = [.. Ops(a.DataOps), .. changed.Ops],
            Effects = [.. a.Effects, .. changed.Effects],
            RefusalCodes = [.. a.RefusalCodes.Select(r => r.When == null ? r : r with { When = Condition(r.When, scope) })],
            Moves = [.. a.Moves.Select(mv => mv.Data == null ? mv : mv with { Data = Ops(mv.Data) })],
            Cases = [.. a.Cases.Select(c =>
            {
                var at = scope with { Where = $"{scope.Where}: {c}" };
                var more = Written(c.Changes, at);
                return c with { When = c.When == null ? null : Condition(c.When, at), DataOps = [.. Ops(c.DataOps), .. more.Ops], Effects = [.. c.Effects, .. more.Effects] };
            })],
        };
    }

    /// <summary>Each change once for every record it could be about, with what makes it be about that one.</summary>
    private (List<DataOp> Ops, List<Effect> Effects) Written(IReadOnlyList<ChangeDef> changes, Scope scope)
    {
        var (ops, effects) = (new List<DataOp>(), new List<Effect>());
        foreach (var c in changes)
        {
            var at = scope with { Where = $"{scope.Where} line {c.Line}: change \"{c.Target}\"" };
            var reference = Reference(c.Target, scope);
            var of = reference?.Of ?? model.Machines.FirstOrDefault(m => m.Name == c.Target);
            if (of == null) problems.Add($"{at.Where}: it is no reference of '{scope.Machine!.Name}', no param that names a record, and no machine");
            else if (reference != null && c.Where != null) problems.Add($"{at.Where}: a reference names one record, so where= has no meaning");
            else if (c.To != null && !of.HasState(c.To)) problems.Add($"{at.Where}: to '{c.To}', which machine '{of.Name}' does not declare");
            else
                foreach (var o in of.Instances)
                {
                    var here = at with { It = o };
                    var when = reference != null
                        ? new If(Is(reference.Value.Expr, o.Name), new BoolLit(true), new If(Is(reference.Value.Expr, "none"), new NoneRead(c.Target), new BoolLit(false)))
                        : Exists(of, o, c.Where == null ? new BoolLit(true) : Condition(c.Where, here), "and");
                    // The acting record changes itself with to and set. A reference that names it is a fault of the model, as one that names none is: passed
                    // over, what the change says would be lost without a word.
                    if (of.Name == scope.Machine!.Name)
                        when = reference == null
                            ? new Logic("and", new SelfIs([o.Name], Negated: true), when)
                            : new If(new SelfIs([o.Name]), new If(new InSet(reference.Value.Expr, [o.Name, "none"]), new NoneRead(c.Target), new BoolLit(false)), when);
                    if (c.To != null) effects.Add(new Effect(o.Name, null, "", c.To) { When = when });
                    foreach (var op in c.DataOps)
                    {
                        var on = op with { Instance = o.Name, When = when };
                        ops.Add(on with { Value = Value(of, on, here with { Where = $"{at.Where}: {op.Kind} {op.Field}" }) });
                    }
                }
        }
        return (ops, effects);
    }

    private static Compare Is(Expr reference, string instance) => new("==", reference, new StrLit(instance));

    /// <summary>What is said of a record holds only for one that exists.</summary>
    private static Expr Exists(MachineDef of, InstanceDef o, Expr said, string op) =>
        of.States.Where(s => s.Unborn).Select(s => s.Name).ToList() is { Count: > 0 } unborn ? new Logic(op, new Logic("not", new InState(o.Name, unborn), null), said) : said;

    /// <summary>The reference a name means here: the looked-at record's field, else the acting one's, else what is asked for.</summary>
    private (Expr Expr, MachineDef Of)? Reference(string name, Scope scope)
    {
        if (model.IndexOf(name) >= 0) return null;
        MachineDef Of(string machine) => model.Machines.First(m => m.Name == machine);
        if (scope.It != null && model.Machine(scope.It.Machine).Field(name) is { Ref: { } looked }) return (new FieldRef(scope.It.Name, name), Of(looked));
        if (scope.Machine?.Field(name) is { } field) return field.Ref == null ? null : (new FieldRef(scope.Self, name), Of(field.Ref));
        return scope.Action?.Params.FirstOrDefault(p => p.Name == name) is { Ref: { } asked } ? (new ParamRef(name), Of(asked)) : null;
    }

    /// <summary>What is read of the record a reference names: of each it could be, and of none a fault.</summary>
    private static Expr Through((Expr Expr, MachineDef Of) reference, string name, Func<InstanceDef, Expr> read) =>
        reference.Expr is ParamRef // What is asked for is never none.
            ? reference.Of.Instances.Reverse().Skip(1).Aggregate(read(reference.Of.Instances[^1]), (rest, o) => new If(Is(reference.Expr, o.Name), read(o), rest))
            : reference.Of.Instances.Reverse().Aggregate((Expr)new NoneRead(name), (rest, o) => new If(Is(reference.Expr, o.Name), read(o), rest));

    private Expr Let(LetDef l, MachineDef of, string? self, Scope scope)
    {
        var reading = scope.Reading ?? [];
        if (!reading.Contains(l)) return Names(l.Expr, new Scope(of, null, scope.Where, self, null, [.. reading, l]));
        var problem = $"{scope.Where}: let '{l.Name}' reads itself";
        if (!problems.Contains(problem)) problems.Add(problem);
        return new BoolLit(false);
    }

    private Expr Written(Over e, Scope scope)
    {
        if (model.Machines.FirstOrDefault(m => m.Name == e.Machine) is not { } of)
        {
            problems.Add($"{scope.Where}: unknown machine '{e.Machine}'");
            return new BoolLit(false);
        }
        var each = of.Instances.Select(o =>
        {
            var here = scope with { It = o };
            var holds = Exists(of, o, Condition(e.Where, here), e.Op == "all" ? "=>" : "and");
            return e.Op switch
            {
                "count" => new If(holds, new IntLit(1), new IntLit(0)),
                "sum" => new If(holds, Number(e, Names(new FieldRef("it", e.Field!) { Named = true }, here), here), new IntLit(0)),
                _ => holds,
            };
        }).ToList();
        return each.Aggregate((l, r) => e.Op switch { "any" => new Logic("or", l, r), "all" => new Logic("and", l, r), _ => new Plus(l, r) });
    }

    private Expr Number(Over sum, Expr read, Scope scope)
    {
        if (KindOf(read, scope) is not (null or Kind.Number)) Once($"{scope.Where}: sum adds up numbers, and '{sum.Machine}.{sum.Field}' is none");
        return read;
    }

    private void Once(string problem)
    {
        if (!problems.Contains(problem)) problems.Add(problem);
    }

    private Expr Value(MachineDef m, DataOp op, Scope scope)
    {
        var target = op.Instance == null ? m.Field(op.Field) : model.IndexOf(op.Instance) < 0 ? null : model.MachineOf(op.Instance).Field(op.Field);
        if (target?.Type == "bool") return Condition(op.Value!, scope);
        if (target?.Type == "set") return Held(op.Value!, target.OneOf, target.Name, scope);
        return target?.Type == "choice" ? Word(op.Value!, target.OneOf, target.Name, scope) : Names(op.Value!, scope);
    }

    /// <summary>An expression that is to be true or false.</summary>
    private Expr Condition(Expr e, Scope scope)
    {
        var x = Names(e, scope);
        switch (x)
        {
            case ParamRef p when Param(p, scope) is { } def:
                if (def.Type == "bool") return new Compare("==", p, new StrLit("true"));
                break;
            case FieldRef f when Field(f, scope) is { } field:
                if (field.Type == "bool") return f;
                break;
            case If i:
                return i with { Then = Condition(i.Then, scope), Else = Condition(i.Else, scope) };
            default:
                return x;
        }
        problems.Add($"{scope.Where}: '{ExprParser.Describe(e)}' is not true or false; compare it with a value");
        return x;
    }

    private Expr Names(Expr e, Scope scope)
    {
        switch (e)
        {
            case Over o:
                return Written(o, scope);
            case ItName:
                if (scope.It != null) return new StrLit(scope.It.Name);
                problems.Add($"{scope.Where}: 'it' is the record looked at inside any, all, count, sum or a change");
                return new StrLit("");
            case SelfName or FieldRef { Instance: null, Field: "self" } when scope.Machine?.Field("self") == null:
                return scope.Self == null ? new SelfName() : new StrLit(scope.Self);
            case SelfIs { Instances: [var other] } s when model.IndexOf(other) < 0 && (other == "it" || Known(Names(new FieldRef(scope.It == null ? null : "it", other), scope), scope)):
                return Names(new Compare(s.Negated ? "!=" : "==", other == "it" ? new ItName() : new FieldRef(scope.It == null ? null : "it", other), new SelfName()), scope);
            case SelfIs s when scope.Self != null:
                return new BoolLit(s.Instances.Contains(scope.Self) != s.Negated);
            case InState { Instance: "self" } s when scope.Self != null:
                return s with { Instance = scope.Self };
            case InState { Instance: "it" } s when scope.It != null:
                return s with { Instance = scope.It.Name };
            case InState s when Reference(s.Instance, scope) is { } reference:
                foreach (var st in s.States.Where(st => !reference.Of.HasState(st))) problems.Add($"{scope.Where}: '{s.Instance}' refers to a {reference.Of.Name}, which has no state '{st}'");
                return Through(reference, s.Instance, o => new InState(o.Name, s.States));
            case FieldRef { Instance: "it" } f when scope.It != null:
                var looked = model.Machine(scope.It.Machine);
                if (looked.Field(f.Field) != null) return new FieldRef(scope.It.Name, f.Field);
                if (looked.Lets.FirstOrDefault(l => l.Name == f.Field) is { } itsLet) return Let(itsLet, looked, scope.It.Name, scope);
                if (!Asked(f.Field, scope)) return e;
                if (!f.Named) return new ParamRef(f.Field);
                Once($"{scope.Where}: a {looked.Name} has no field and no let '{f.Field}'; the param is written {f.Field}, without what stands before it");
                return new NoneRead(f.Field);
            case FieldRef { Instance: { } through } f when through is not ("self" or "it") && Reference(through, scope) is { } reference:
                return Through(reference, through, o => Names(new FieldRef("it", f.Field) { Named = true }, scope with { It = o }));
            case FieldRef { Instance: { } named } f when model.IndexOf(named) >= 0 && model.MachineOf(named) is var its && its.Field(f.Field) == null && its.Lets.FirstOrDefault(l => l.Name == f.Field) is { } namedLet:
                return Let(namedLet, its, named, scope);
            case FieldRef { Instance: null } f when scope.Self != null && scope.Machine?.Field(f.Field) != null:
                return f with { Instance = scope.Self };
            case FieldRef { Instance: null } f when scope.Machine != null && scope.Machine.Field(f.Field) == null && scope.Machine.Lets.FirstOrDefault(l => l.Name == f.Field) is { } let:
                return Let(let, scope.Machine, scope.Self, scope);
            case FieldRef { Instance: null } f when scope.Machine != null && scope.Machine.Field(f.Field) == null && Asked(f.Field, scope):
                return new ParamRef(f.Field);
            case InState s when s.Instance != "self" && model.IndexOf(s.Instance) < 0 && Names(new FieldRef(scope.It == null ? null : "it", s.Instance), scope) is var target && ChoicesOf(target, scope) is var words && (words != null || Known(target, scope)):
                return Set(target, [.. s.States.Select(ExprParser.Literal)], scope);
            case InSet s:
                return Set(Names(s.Target, scope), s.Values, scope);
            case Member m:
                var held = Names(m.Set, scope);
                if (SetOf(held, scope) is { } members) return new Member(Word(m.Who, members, ExprParser.Describe(held), scope), held);
                problems.Add($"{scope.Where}: '{ExprParser.Describe(m.Set)}' is no set; a list of values goes in parentheses: in (a, b)");
                return new BoolLit(false);
            case Logic l:
                return l with { Left = Condition(l.Left, scope), Right = l.Right == null ? null : Condition(l.Right, scope) };
            case Plus p:
                return new Plus(Names(p.Left, scope), Names(p.Right, scope));
            case If i:
                var (whenSo, whenNot) = Alike(i.Then, Names(i.Then, scope), i.Else, Names(i.Else, scope), scope);
                return new If(Condition(i.Condition, scope), whenSo, whenNot);
            case Compare c:
                var (left, right) = (Names(c.Left, scope), Names(c.Right, scope));
                if ((SetOf(left, scope) ?? SetOf(right, scope)) is { } all)
                {
                    if (c.Op is not ("==" or "!=")) problems.Add($"{scope.Where}: two sets are equal or not, and '{c.Op}' says nothing of them");
                    var of = ExprParser.Describe(SetOf(left, scope) == null ? right : left);
                    return c with { Left = Held(c.Left, all, of, scope), Right = Held(c.Right, all, of, scope) };
                }
                if (c.Op is not ("==" or "!="))
                    foreach (var (side, said) in new[] { (left, c.Left), (right, c.Right) })
                        if (KindOf(side, scope) is Kind.Word or Kind.Flag) Once($"{scope.Where}: '{ExprParser.Describe(said)}' is no number, and '{c.Op}' compares numbers");
                (left, right) = Alike(c.Left, left, c.Right, right, scope);
                if (ChoicesOf(left, scope) is { } ofLeft) return c with { Left = left, Right = Word(c.Right, ofLeft, ExprParser.Describe(left), scope) };
                if (ChoicesOf(right, scope) is { } ofRight) return c with { Left = Word(c.Left, ofRight, ExprParser.Describe(right), scope), Right = right };
                return c with { Left = Flag(left, right, scope), Right = Flag(right, left, scope) };
            default:
                return e;
        }
    }

    /// <summary>true and false beside a parameter, whose values are the words a scenario writes.</summary>
    private Expr Flag(Expr e, Expr beside, Scope scope) =>
        e is BoolLit b && beside is ParamRef p && Param(p, scope)?.Type == "bool" ? new StrLit(b.Value ? "true" : "false") : e;

    private enum Kind { Number, Flag, Word, Text }

    /// <summary>What sort of value an expression has here, or null when that cannot be told (a word not read yet).</summary>
    private Kind? KindOf(Expr e, Scope scope) =>
        e is ParamRef p && Param(p, scope)?.Type == "bool" || e is If i && (KindOf(i.Then, scope) == Kind.Flag || KindOf(i.Else, scope) == Kind.Flag) ? Kind.Flag
        : ChoicesOf(e, scope) != null ? Kind.Word
        : Values.TypeOf(e, model, scope.Machine?.Name, scope.Action) switch { "int" => Kind.Number, "bool" => Kind.Flag, "string" => Kind.Text, _ => null };

    /// <summary>What is true or false as just that: a parameter holds the word a scenario writes.</summary>
    private Expr Truth(Expr e, Scope scope) => e switch
    {
        ParamRef p when Param(p, scope)?.Type == "bool" => new Compare("==", p, new StrLit("true")),
        If i => i with { Then = Truth(i.Then, scope), Else = Truth(i.Else, scope) },
        _ => e,
    };

    /// <summary>
    /// Two values that stand beside each other, brought to one form. Two of different sorts are never equal, so a rule that compares them says nothing:
    /// that is a problem of the model, not a comparison that never holds.
    /// </summary>
    private (Expr Left, Expr Right) Alike(Expr saidLeft, Expr left, Expr saidRight, Expr right, Scope scope)
    {
        var (l, r) = (KindOf(left, scope), KindOf(right, scope));
        if (l == null || r == null) return (left, right);
        if (l == Kind.Flag && r == Kind.Flag) return left is ParamRef && right is ParamRef or BoolLit || right is ParamRef && left is BoolLit ? (left, right) : (Truth(left, scope), Truth(right, scope));
        // A parameter compared with the word it holds.
        static bool Written(Expr flag, Expr text) => flag is ParamRef && text is StrLit { Value: "true" or "false" };
        if (Written(left, right) || Written(right, left)) return (left, right);
        // What models before parameters and choices could say is read as it always was; Word tells of a number that is no value of a choice.
        var isNew = left is ParamRef || right is ParamRef || l == Kind.Word || r == Kind.Word || l == Kind.Flag && left is not BoolLit || r == Kind.Flag && right is not BoolLit;
        var same = l == r || (l, r) is (Kind.Word, Kind.Text) or (Kind.Text, Kind.Word) || left is IntLit && r == Kind.Word || right is IntLit && l == Kind.Word;
        if (isNew && !same) Once($"{scope.Where}: '{ExprParser.Describe(saidLeft)}' is {Called(l.Value)} and '{ExprParser.Describe(saidRight)}' is {Called(r.Value)}, so they are never equal");
        return (left, right);
    }

    private static string Called(Kind kind) => kind switch { Kind.Number => "a number", Kind.Flag => "true or false", Kind.Word => "a word", _ => "text" };

    private Expr Set(Expr target, IReadOnlyList<object> values, Scope scope)
    {
        var said = ExprParser.Describe(target);
        if (SetOf(target, scope) != null)
        {
            if (values is [var only] && Values.Text(only) == SetValue.Empty) return new Compare("==", target, new Only(new StrLit(SetValue.Empty)));
            Once($"{scope.Where}: '{said}' is a set: ask for a member with '{Values.Text(values[0])} in {said}', or whether it is empty with '{said} is none'");
            return new BoolLit(false);
        }
        if (NamesActors(target, scope)) values = [.. values.SelectMany(v => WithRole(Values.Text(v), ExprParser.Describe(target), scope) ?? [v]).Distinct()];
        if (ChoicesOf(target, scope) is { } words)
            foreach (var v in values.Where(v => !words.Contains(Values.Text(v)))) Unknown(Values.Text(v), words, ExprParser.Describe(target), scope);
        // A value counts only in the form the target has it in: the word '2' is not the number 2.
        switch (KindOf(target, scope))
        {
            case Kind.Flag:
                foreach (var v in values.Where(v => Values.Text(v) is not ("true" or "false"))) Once($"{scope.Where}: '{said}' is true or false, never '{Values.Text(v)}'");
                return target is ParamRef ? new InSet(target, [.. values.Select(Values.Text)]) : new InSet(Truth(target, scope), [.. values.Select(v => (object)(Values.Text(v) == "true"))]);
            case Kind.Number:
                foreach (var v in values.Where(v => v is not long)) Once($"{scope.Where}: '{said}' is a number, never '{Values.Text(v)}'");
                break;
            case Kind.Word or Kind.Text:
                return new InSet(target, [.. values.Select(Values.Text)]);
        }
        return new InSet(target, values);
    }

    /// <summary>The actors a role names (<c>approver is lead</c>), or null for a word that is no role, or is an actor's name.</summary>
    private IReadOnlyList<object>? WithRole(string word, string of, Scope scope)
    {
        var having = model.Actors.Where(a => a.Role == word).Select(a => a.Name).ToList();
        if (having.Count == 0 || having is [var only] && only == word) return null;
        if (model.Actor(word) == null) return having;
        problems.Add($"{scope.Where}: '{word}' is an actor and a role of others too, so '{of} is {word}' could mean either; rename one");
        return null;
    }

    private bool NamesActors(Expr e, Scope scope) => e switch
    {
        ParamRef p => Param(p, scope)?.NamesActors == true,
        FieldRef f => Field(f, scope)?.NamesActors == true,
        If i => NamesActors(i.Then, scope) || NamesActors(i.Else, scope),
        _ => false,
    };

    /// <summary>What stands where a set is wanted: another one, or a value for the set of it alone.</summary>
    private Expr Held(Expr e, IReadOnlyList<string> members, string of, Scope scope)
    {
        if (e is Only) return e; // Read before, in a let.
        if (e is If i) return new If(Condition(i.Condition, scope), Held(i.Then, members, of, scope), Held(i.Else, members, of, scope));
        var x = Names(e, scope);
        if (SetOf(x, scope) is not { } others) return new Only(Word(e, [SetValue.Empty, .. members], of, scope));
        if (!others.Intersect(members).Any()) problems.Add($"{scope.Where}: '{ExprParser.Describe(x)}' and '{of}' have no value in common");
        return x;
    }

    /// <summary>What stands where one of the words of a choice is wanted.</summary>
    private Expr Word(Expr e, IReadOnlyList<string> words, string of, Scope scope)
    {
        if (e is If i) return new If(Condition(i.Condition, scope), Word(i.Then, words, of, scope), Word(i.Else, words, of, scope));
        var x = Names(e, scope);
        if (e is SelfName or ItName or FieldRef { Instance: null, Field: "self" })
        {
            var who = e is ItName ? scope.It?.Machine : scope.Machine?.Name;
            if (who != null && !model.Machine(who).Instances.Any(i => words.Contains(i.Name))) problems.Add($"{scope.Where}: '{of}' is never a {who}");
            return x;
        }
        if (e is FieldRef { Instance: null or "it" } bare)
        {
            var named = x is not FieldRef || Known(x, scope);
            if (named && words.Contains(bare.Field))
                problems.Add($"{scope.Where}: '{bare.Field}' is a value of '{of}' and a {(x is ParamRef ? "param" : "field")} too; write '{bare.Field}' in single quotes for the value, or {(x is ParamRef ? "param" : "self")}.{bare.Field}");
            if (!named)
            {
                if (!words.Contains(bare.Field)) Unknown(bare.Field, words, of, scope);
                return new StrLit(bare.Field);
            }
        }
        if (x is StrLit s && !words.Contains(s.Value)) Unknown(s.Value, words, of, scope);
        if (x is IntLit n) Unknown(n.Value.ToString(CultureInfo.InvariantCulture), words, of, scope);
        if (ChoicesOf(x, scope) is { } others && !others.Intersect(words).Any())
            problems.Add($"{scope.Where}: '{ExprParser.Describe(x)}' and '{of}' have no value in common");
        return x;
    }

    private void Unknown(string word, IReadOnlyList<string> words, string of, Scope scope) =>
        problems.Add($"{scope.Where}: '{word}' is no value of '{of}' ({string.Join(", ", words)})");

    private bool Known(Expr e, Scope scope) => e is ParamRef p && Param(p, scope) != null || e is FieldRef f && Field(f, scope) != null || e is If i && Known(i.Then, scope);

    private IReadOnlyList<string>? ChoicesOf(Expr e, Scope scope) => e switch
    {
        ParamRef p when Param(p, scope) is { Type: "choice" } def => def.Choices,
        FieldRef f when Field(f, scope) is { Type: "choice" } def => def.OneOf,
        If i => ChoicesOf(i.Then, scope) ?? ChoicesOf(i.Else, scope),
        _ => null,
    };

    /// <summary>What a set may hold, or null for an expression that is none.</summary>
    private IReadOnlyList<string>? SetOf(Expr e, Scope scope) => e switch
    {
        FieldRef f when Field(f, scope) is { Type: "set" } def => def.OneOf,
        If i => SetOf(i.Then, scope) ?? SetOf(i.Else, scope),
        _ => null,
    };

    /// <summary>A parameter of the action, or whoever performs it, as if that were one.</summary>
    private ParamDef? Param(ParamRef p, Scope scope) => scope.Action?.Params.FirstOrDefault(x => x.Name == p.Name)
        ?? (p.Name == ActionDef.Actor && scope.Action is { Follows: false } ? new ParamDef(ActionDef.Actor, "choice", null, [.. model.Actors.Select(a => a.Name)]) { NamesActors = true } : null);

    private bool Asked(string name, Scope scope) => Param(new ParamRef(name), scope) != null;

    private FieldDef? Field(FieldRef f, Scope scope) =>
        f.Instance is null or "self" ? scope.Machine?.Field(f.Field) : model.IndexOf(f.Instance) < 0 ? null : model.MachineOf(f.Instance).Field(f.Field);
}
