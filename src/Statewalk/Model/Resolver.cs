using System.Globalization;

namespace Statewalk.Model;

/// <summary>
/// Says what each bare name of an expression means, once every machine is read. A name is a field of the acting machine,
/// else a parameter of the action, else a word of the choice it is compared with or set to: <c>saw == spins</c>,
/// <c>set "notice" "closed"</c>. A field or parameter that is true or false is a condition by itself. An expression that
/// was complete without this comes out as it went in.
/// </summary>
internal sealed class Resolver(Model model, List<string> problems)
{
    private sealed record Scope(MachineDef? Machine, ActionDef? Action, string Where);

    public Model Run()
    {
        var file = model.SourceFile;
        var machines = model.Machines.Select(m => m with
        {
            States = [.. m.States.Select(s => s.When == null ? s : s with { When = Condition(s.When, new Scope(m, null, $"{file}: state '{m.Name}.{s.Name}'")) })],
            Actions = [.. m.Actions.Select(a => Resolved(m, a, new Scope(m, a, $"{file}: action '{m.Name}.{a.Name}'")))],
        }).ToList();
        var invariants = model.Invariants.Select(i => i with { Expr = Condition(i.Expr, new Scope(i.Machine == null ? null : model.Machine(i.Machine), null, $"{file}: invariant '{i.Name}'")) }).ToList();
        var eventually = model.Eventually.Select(e => e with { Expr = Condition(e.Expr, new Scope(null, null, $"{file}: eventually '{e.Name}'")) }).ToList();
        return new Model(model.Name, model.Fixture, machines, model.Actors, invariants, file) { Eventually = eventually };
    }

    private ActionDef Resolved(MachineDef m, ActionDef a, Scope scope)
    {
        IReadOnlyList<DataOp> Ops(IReadOnlyList<DataOp> ops) => [.. ops.Select(o => o.Value == null ? o : o with { Value = Value(m, o, scope with { Where = $"{scope.Where} line {o.Line}: {o.Kind} {o.Target}" }) })];
        return a with
        {
            Requires = a.Requires == null ? null : Condition(a.Requires, scope),
            DataOps = Ops(a.DataOps),
            Moves = [.. a.Moves.Select(mv => mv.Data == null ? mv : mv with { Data = Ops(mv.Data) })],
            Cases = [.. a.Cases.Select(c => c with { When = c.When == null ? null : Condition(c.When, scope with { Where = $"{scope.Where}: {c}" }), DataOps = Ops(c.DataOps) })],
        };
    }

    private Expr Value(MachineDef m, DataOp op, Scope scope)
    {
        var target = op.Instance == null ? m.Field(op.Field) : model.IndexOf(op.Instance) < 0 ? null : model.MachineOf(op.Instance).Field(op.Field);
        if (target?.Type == "bool") return Condition(op.Value!, scope);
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
            case FieldRef { Instance: null } f when scope.Machine != null && scope.Machine.Field(f.Field) == null && scope.Action?.Params.Any(p => p.Name == f.Field) == true:
                return new ParamRef(f.Field);
            case InState s when s.Instance != "self" && model.IndexOf(s.Instance) < 0 && Names(new FieldRef(null, s.Instance), scope) is var target && ChoicesOf(target, scope) is var words && (words != null || Known(target, scope)):
                return Set(target, [.. s.States.Select(ExprParser.Literal)], scope);
            case InSet s:
                return Set(s.Target, s.Values, scope);
            case Logic l:
                return l with { Left = Condition(l.Left, scope), Right = l.Right == null ? null : Condition(l.Right, scope) };
            case Plus p:
                return new Plus(Names(p.Left, scope), Names(p.Right, scope));
            case If i:
                return new If(Condition(i.Condition, scope), Names(i.Then, scope), Names(i.Else, scope));
            case Compare c:
                var (left, right) = (Names(c.Left, scope), Names(c.Right, scope));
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

    private InSet Set(Expr target, IReadOnlyList<object> values, Scope scope)
    {
        if (ChoicesOf(target, scope) is { } words)
            foreach (var v in values.Where(v => !words.Contains(Values.Text(v)))) Unknown(Values.Text(v), words, ExprParser.Describe(target), scope);
        return new InSet(target, values);
    }

    /// <summary>What stands where one of the words of a choice is wanted.</summary>
    private Expr Word(Expr e, IReadOnlyList<string> words, string of, Scope scope)
    {
        if (e is If i) return new If(Condition(i.Condition, scope), Word(i.Then, words, of, scope), Word(i.Else, words, of, scope));
        var x = Names(e, scope);
        if (e is FieldRef { Instance: null } bare)
        {
            var named = Known(x, scope);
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

    private bool Known(Expr e, Scope scope) => e is ParamRef p && Param(p, scope) != null || e is FieldRef f && Field(f, scope) != null;

    private IReadOnlyList<string>? ChoicesOf(Expr e, Scope scope) => e switch
    {
        ParamRef p when Param(p, scope) is { Type: "choice" } def => def.Choices,
        FieldRef f when Field(f, scope) is { Type: "choice" } def => def.OneOf,
        _ => null,
    };

    private static ParamDef? Param(ParamRef p, Scope scope) => scope.Action?.Params.FirstOrDefault(x => x.Name == p.Name);

    private FieldDef? Field(FieldRef f, Scope scope) =>
        f.Instance is null or "self" ? scope.Machine?.Field(f.Field) : model.IndexOf(f.Instance) < 0 ? null : model.MachineOf(f.Instance).Field(f.Field);
}
