using System.Globalization;

namespace Statewalk.Model;

/// <summary>What an expression reads: states, instances, fields, parameters and reported values.</summary>
public interface IEnv
{
    string? StateOf(string instance);

    IReadOnlyList<string> InstancesOf(string machine);

    /// <summary>An instance's field (null instance: <see cref="Self"/>), as a long or string, or <see cref="Unknown.Value"/>.</summary>
    object FieldOf(string? instance, string field);

    /// <summary>The instance <c>self</c> and bare field names mean: the acting instance, or the instance a machine invariant is judged for.</summary>
    string? Self { get; }

    object Param(string name);

    object Reported(string name);
}

/// <summary>A value nothing has established (a field the driver did not report, data a control-only check does not track).</summary>
public sealed class Unknown
{
    public static readonly Unknown Value = new();

    /// <summary>What a read through a reference that is none gives: a fault of the model, found by the search.</summary>
    public static readonly Unknown None = new();

    private Unknown()
    {
    }

    public override string ToString() => "?";
}

/// <summary>
/// The small expression language of guards (<c>requires</c>), invariants and data values:
/// <c>owner is Active</c>, <c>link1 in (Current, Expired)</c>, <c>count(Invitation, Current) &lt;= 1</c>,
/// field reads (<c>minutes</c>, <c>entryP.notes</c>), literals (<c>30</c>, <c>'text'</c>),
/// <c>param.NAME</c>, <c>reported.NAME</c>, <c>$instance</c> (the acting instance's name) and
/// <c>a + b</c>, <c>if(condition, a, b)</c>, <c>saw in (calm, waits)</c>, joined with <c>and</c>, <c>or</c>, <c>not</c>, <c>=&gt;</c> and parentheses.
/// An expression that reads something unknown evaluates to <see cref="Unknown.Value"/>: it neither holds
/// nor is broken.
/// </summary>
public abstract record Expr
{
    public abstract object Eval(IEnv env);

    public bool Holds(IEnv env) => Eval(env) is true;

    /// <summary>False only when the expression is known to be false (an unknown read is not a break).</summary>
    public bool IsBroken(IEnv env) => Eval(env) is false;

    public bool Holds(Model model, World world) => Holds(new WorldEnv(model, world, null));

    /// <summary>Holds over a world, with <c>self</c> naming the acting instance (a guard on its own state: <c>self is Open</c>).</summary>
    public bool Holds(Model model, World world, string? self) => Holds(new WorldEnv(model, world, null, self));

    /// <summary>Every name the expression reads, for validation: (kind, name, scope).</summary>
    public abstract IEnumerable<(string Kind, string Name, string? Scope)> Names();
}

/// <summary>An environment over a world and, when given, its data. Without data every field reads unknown.</summary>
public sealed class WorldEnv(Model model, World world, DataValues? data, string? self = null,
    IReadOnlyDictionary<string, object>? args = null, IReadOnlyDictionary<string, object>? reported = null) : IEnv
{
    public string? StateOf(string instance)
    {
        var name = instance == "self" ? self : instance;
        if (name == null) return null;
        var i = model.IndexOf(name);
        return i < 0 ? null : world[i];
    }

    public IReadOnlyList<string> InstancesOf(string machine) => model.InstancesOf(machine);

    public object FieldOf(string? instance, string field)
    {
        var name = instance is null or "self" ? self : instance;
        if (name == null || (data ?? world.Facts) is not { } values) return Unknown.Value;
        var slot = model.SlotOf(name, field);
        return slot < 0 ? Unknown.Value : values[slot];
    }

    public string? Self => self;

    public object Param(string name) => args != null && args.TryGetValue(name, out var v) ? v : Unknown.Value;

    public object Reported(string name) => reported != null && reported.TryGetValue(name, out var v) ? v : Unknown.Value;
}

public sealed record BoolLit(bool Value) : Expr
{
    public override object Eval(IEnv env) => Value;
    public override IEnumerable<(string, string, string?)> Names() => [];
}

public sealed record IntLit(long Value) : Expr
{
    public override object Eval(IEnv env) => Value;
    public override IEnumerable<(string, string, string?)> Names() => [];
}

public sealed record StrLit(string Value) : Expr
{
    public override object Eval(IEnv env) => Value;
    public override IEnumerable<(string, string, string?)> Names() => [];
}

/// <summary><c>instance is State</c> or <c>instance in (A, B)</c>; the instance may be <c>self</c>.</summary>
public sealed record InState(string Instance, IReadOnlyList<string> States) : Expr
{
    public override object Eval(IEnv env) => env.StateOf(Instance) is { } state && States.Contains(state);

    public override IEnumerable<(string, string, string?)> Names() =>
        new[] { ("instance", Instance, (string?)null) }.Concat(States.Select(st => ("state", st, (string?)Instance)));
}

/// <summary>
/// <c>self == pA</c>, <c>self != pA</c>, or <c>self is pA</c> / <c>self in (pA, pB)</c> when the names are instances of the
/// acting machine rather than its states: whether the acting instance is one of <see cref="Instances"/>.
/// </summary>
public sealed record SelfIs(IReadOnlyList<string> Instances, bool Negated = false) : Expr
{
    public override object Eval(IEnv env) => env.Self is { } self ? Instances.Contains(self) != Negated : Unknown.Value;

    public override IEnumerable<(string, string, string?)> Names() => Instances.Select(i => ("self-instance", i, (string?)null));

    /// <summary>
    /// <paramref name="e"/> with each <c>self is X</c> whose names are instances of the acting machine, not its states,
    /// read as <see cref="SelfIs"/>. A name that is both reads as the state, as it always has.
    /// </summary>
    public static Expr Resolve(Expr e, Func<string, bool> isState, Func<string, bool> isInstance) => e switch
    {
        InState { Instance: "self" } s when s.States.Any(n => !isState(n) && isInstance(n)) =>
            s.States.Where(isState).ToList() is { Count: > 0 } states
                ? new Logic("or", new InState("self", states), new SelfIs([.. s.States.Where(n => !isState(n))]))
                : new SelfIs([.. s.States]),
        Logic l => l with { Left = Resolve(l.Left, isState, isInstance), Right = l.Right is null ? null : Resolve(l.Right, isState, isInstance) },
        _ => e,
    };
}

/// <summary><c>count(Machine, A, B)</c>: how many instances of the machine are in any of the states.</summary>
public sealed record Count(string Machine, IReadOnlyList<string> States) : Expr
{
    public override object Eval(IEnv env) => CountIn(env);

    private long CountIn(IEnv env)
    {
        var n = 0L;
        foreach (var i in env.InstancesOf(Machine))
            if (env.StateOf(i) is { } st && States.Contains(st)) n++;
        return n;
    }

    public override IEnumerable<(string, string, string?)> Names() =>
        new[] { ("machine", Machine, (string?)null) }.Concat(States.Select(st => ("machine-state", st, (string?)Machine)));
}

/// <summary>A field read: <c>minutes</c> (self's) or <c>entryP.minutes</c>.</summary>
public sealed record FieldRef(string? Instance, string Field) : Expr
{
    /// <summary>Written with whose field it is (<c>it.size</c>, <c>on.size</c>): then it is a field and never a parameter with the same name.</summary>
    public bool Named { get; init; }

    public override object Eval(IEnv env) => env.FieldOf(Instance, Field);

    public override IEnumerable<(string, string, string?)> Names() => [("field", Field, Instance)];
}

public sealed record ParamRef(string Name) : Expr
{
    public override object Eval(IEnv env) => env.Param(Name);
    public override IEnumerable<(string, string, string?)> Names() => [("param", Name, null)];
}

public sealed record ReportedRef(string Name) : Expr
{
    public override object Eval(IEnv env) => env.Reported(Name);
    public override IEnumerable<(string, string, string?)> Names() => [("reported", Name, null)];
}

/// <summary><c>$instance</c>: the acting instance's name, as a string.</summary>
public sealed record SelfName : Expr
{
    public override object Eval(IEnv env) => (object?)env.Self ?? Unknown.Value;
    public override IEnumerable<(string, string, string?)> Names() => [("self", "$instance", null)];
}

/// <summary><c>a + b</c>: a sum of ints, or a concatenation when either side is a string.</summary>
public sealed record Plus(Expr Left, Expr Right) : Expr
{
    public override object Eval(IEnv env)
    {
        var l = Left.Eval(env);
        var r = Right.Eval(env);
        return (l, r) switch
        {
            (Unknown u, _) => u,
            (_, Unknown u) => u,
            (long a, long b) => a + b,
            _ => Convert.ToString(l, CultureInfo.InvariantCulture) + Convert.ToString(r, CultureInfo.InvariantCulture),
        };
    }

    public override IEnumerable<(string, string, string?)> Names() => Left.Names().Concat(Right.Names());
}

public sealed record Compare(string Op, Expr Left, Expr Right) : Expr
{
    public override object Eval(IEnv env)
    {
        var lv = Left.Eval(env);
        var rv = Right.Eval(env);
        if (lv is Unknown) return lv;
        if (rv is Unknown) return rv;
        if (lv is long l && rv is long r)
            return Op switch
            {
                "==" => l == r,
                "!=" => l != r,
                "<" => l < r,
                "<=" => l <= r,
                ">" => l > r,
                ">=" => l >= r,
                _ => throw new InvalidOperationException(Op),
            };
        var ls = Convert.ToString(lv, CultureInfo.InvariantCulture);
        var rs = Convert.ToString(rv, CultureInfo.InvariantCulture);
        return Op switch
        {
            "==" => ls == rs,
            "!=" => ls != rs,
            _ => Unknown.Value,
        };
    }

    public override IEnumerable<(string, string, string?)> Names() => Left.Names().Concat(Right.Names());
}

public sealed record Logic(string Op, Expr Left, Expr? Right) : Expr
{
    public override object Eval(IEnv env)
    {
        var l = Left.Eval(env);
        if (Op == "not") return l is bool b ? !b : l;
        // What the left side settles leaves the right one unread: `item != none and item.holder == self`.
        if (ReferenceEquals(l, Unknown.None)) return l;
        if (Op == "and" ? l is false : Op == "or" ? l is true : l is false) return Op != "and";
        var r = Right!.Eval(env);
        if (ReferenceEquals(r, Unknown.None)) return r;
        return Op switch
        {
            "and" => l is false || r is false ? false : l is true && r is true ? true : Unknown.Value,
            "or" => l is true || r is true ? true : l is false && r is false ? false : Unknown.Value,
            "=>" => l is false || r is true ? true : l is true && r is false ? false : Unknown.Value,
            _ => throw new InvalidOperationException(Op),
        };
    }

    public override IEnumerable<(string, string, string?)> Names() => Right == null ? Left.Names() : Left.Names().Concat(Right.Names());
}

/// <summary><c>notice in (warning, error)</c>: whether a field or parameter has one of the values.</summary>
public sealed record InSet(Expr Target, IReadOnlyList<object> Values) : Expr
{
    public override object Eval(IEnv env) => Target.Eval(env) is var v && v is Unknown ? v : Values.Contains(v);

    public override IEnumerable<(string, string, string?)> Names() => Target.Names();
}

/// <summary><c>actor in signers</c>: whether a set field holds the value.</summary>
public sealed record Member(Expr Who, Expr Set) : Expr
{
    public override object Eval(IEnv env)
    {
        var who = Who.Eval(env);
        if (who is Unknown) return who;
        return Set.Eval(env) switch { string held => SetValue.Members(held).Contains(Values.Text(who)), var unknown => unknown };
    }

    public override IEnumerable<(string, string, string?)> Names() => Who.Names().Concat(Set.Names());
}

/// <summary>One value where a set is wanted (<c>set "signers" "actor"</c>): the set of it alone, empty for none.</summary>
public sealed record Only(Expr Value) : Expr
{
    public override object Eval(IEnv env) => Value.Eval(env) is var v && v is Unknown ? v : Values.Text(v);

    public override IEnumerable<(string, string, string?)> Names() => Value.Names();
}

/// <summary><c>if(condition, a, b)</c>: one of two values.</summary>
public sealed record If(Expr Condition, Expr Then, Expr Else) : Expr
{
    public override object Eval(IEnv env) => Condition.Eval(env) switch { true => Then.Eval(env), false => Else.Eval(env), var unknown => unknown };

    public override IEnumerable<(string, string, string?)> Names() => Condition.Names().Concat(Then.Names()).Concat(Else.Names());
}

/// <summary>
/// <c>count(Job where state is Admitted)</c>, <c>sum(Job.cores where class == self.class)</c>, <c>any(Move where it != self and copy == held)</c>,
/// <c>all(...)</c>: over the records of a machine that exist. Inside, a bare name is a field of the record looked at, <c>state</c> its
/// state and <c>it</c> the record itself; <c>self.</c> reads the acting one. <see cref="Resolver"/> writes it out over the
/// instances, so nothing after it meets one.
/// </summary>
public sealed record Over(string Op, string Machine, string? Field, Expr Where) : Expr
{
    public override object Eval(IEnv env) => throw new InvalidOperationException($"{Op}({Machine} ...) was not written out");

    public override IEnumerable<(string, string, string?)> Names() => throw new InvalidOperationException($"{Op}({Machine} ...) was not written out");
}

/// <summary><c>it</c>: the record a <see cref="Over"/> or a change looks at. Written out as its name.</summary>
public sealed record ItName : Expr
{
    public override object Eval(IEnv env) => throw new InvalidOperationException("'it' was not written out");

    public override IEnumerable<(string, string, string?)> Names() => throw new InvalidOperationException("'it' was not written out");
}

/// <summary>Where a read through a reference ends when the reference is none.</summary>
public sealed record NoneRead(string What) : Expr
{
    public override object Eval(IEnv env) => Unknown.None;

    public override IEnumerable<(string, string, string?)> Names() => [("none", What, null)];
}

public sealed class ExprException(string message) : Exception(message);

/// <summary>A recursive-descent parser for <see cref="Expr"/>.</summary>
public sealed class ExprParser
{
    private readonly List<string> _tokens;
    private int _i;

    /// <summary>Inside the condition of a <see cref="Over"/>, where a bare name is the looked-at record's.</summary>
    private bool _where;

    private ExprParser(List<string> tokens) => _tokens = tokens;

    /// <summary>Parses a boolean expression: a guard or an invariant.</summary>
    public static Expr Parse(string text)
    {
        var p = new ExprParser(Tokenize(text));
        var e = p.Implication();
        if (p._i < p._tokens.Count) throw new ExprException($"unexpected '{p._tokens[p._i]}' in '{text}'");
        return e;
    }

    /// <summary>Parses a value: a term, or a condition for a field that is true or false, as a data op's value.</summary>
    public static Expr ParseValue(string text)
    {
        var p = new ExprParser(Tokenize(text));
        var e = p._tokens.FirstOrDefault() == "not" ? p.Implication() : p.Term();
        if (p._i < p._tokens.Count && (Comparisons.Contains(p._tokens[p._i]) || p._tokens[p._i] is "is" or "in" or "and" or "or" or "=>"))
        {
            p._i = 0;
            e = p.Implication();
        }
        if (p._i < p._tokens.Count) throw new ExprException($"unexpected '{p._tokens[p._i]}' in '{text}'");
        return e;
    }

    /// <summary>Parses what may be either: a condition or a value (<c>let</c>).</summary>
    public static Expr ParseAny(string text)
    {
        try
        {
            return Parse(text);
        }
        catch (ExprException)
        {
            return ParseValue(text);
        }
    }

    /// <summary>Parses the condition on the records a change is about, read as the one inside <c>any(Machine where ...)</c>.</summary>
    public static Expr ParseWhere(string text)
    {
        var p = new ExprParser(Tokenize(text)) { _where = true };
        var e = p.Implication();
        if (p._i < p._tokens.Count) throw new ExprException($"unexpected '{p._tokens[p._i]}' in '{text}'");
        return e;
    }

    private static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }
            if (c is '(' or ')' or ',' or '+')
            {
                tokens.Add(c.ToString());
                i++;
                continue;
            }
            if (c == '\'')
            {
                var end = text.IndexOf('\'', i + 1);
                if (end < 0) throw new ExprException($"a string is not closed in '{text}'");
                tokens.Add(text[i..(end + 1)]);
                i = end + 1;
                continue;
            }
            var two = i + 1 < text.Length ? text.Substring(i, 2) : "";
            if (two is "=>" or "==" or "!=" or "<=" or ">=")
            {
                tokens.Add(two);
                i += 2;
                continue;
            }
            if (c is '<' or '>')
            {
                tokens.Add(c.ToString());
                i++;
                continue;
            }
            if (char.IsLetterOrDigit(c) || c is '_' or '-' or '.' or '$')
            {
                var start = i;
                i++;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or '-' or '.')) i++;
                tokens.Add(text[start..i]);
                continue;
            }
            throw new ExprException($"unexpected character '{c}' in '{text}'");
        }
        return tokens;
    }

    private string? Peek => _i < _tokens.Count ? _tokens[_i] : null;

    private string? PeekAt(int k) => _i + k < _tokens.Count ? _tokens[_i + k] : null;

    private string Next() => _i < _tokens.Count ? _tokens[_i++] : throw new ExprException("the expression ends early");

    private void Expect(string t)
    {
        var n = Next();
        if (n != t) throw new ExprException($"expected '{t}', found '{n}'");
    }

    private Expr Implication()
    {
        var left = Or();
        if (Peek == "=>")
        {
            _i++;
            return new Logic("=>", left, Implication());
        }
        return left;
    }

    private Expr Or()
    {
        var left = And();
        while (Peek == "or")
        {
            _i++;
            left = new Logic("or", left, And());
        }
        return left;
    }

    private Expr And()
    {
        var left = Unary();
        while (Peek == "and")
        {
            _i++;
            left = new Logic("and", left, Unary());
        }
        return left;
    }

    private Expr Unary()
    {
        if (Peek == "not")
        {
            _i++;
            return new Logic("not", Unary(), null);
        }
        return Primary();
    }

    private static readonly HashSet<string> Comparisons = ["==", "!=", "<", "<=", ">", ">="];

    private Expr Primary()
    {
        if (Peek == "(")
        {
            _i++;
            var e = Implication();
            Expect(")");
            return e;
        }
        if (Peek is "true" or "false") return new BoolLit(Next() == "true");
        if (Peek is "any" or "all" && PeekAt(1) == "(") return Atom();
        if (_where && Peek == "state" && PeekAt(1) is "is" or "in")
        {
            _i++;
            return Next() == "is" ? new InState("it", [Next()]) : new InState("it", Names());
        }
        // actor in signers: a set field, not a list of names.
        if (PeekAt(1) == "in" && PeekAt(2) is not (null or "("))
        {
            var one = Atom();
            _i++;
            return new Member(one, Atom());
        }
        // entry.notice in (warning, error): a field of an instance, which has no states of its own.
        if (Peek is { } dotted && dotted.Contains('.') && PeekAt(1) == "in")
        {
            var target = Atom();
            _i++;
            return new InSet(target, [.. Names().Select(Literal)]);
        }
        // instance is State / instance in (A, B)
        if (Peek != null && IsIdent(Peek) && PeekAt(1) is "is" or "in")
        {
            var instance = Next();
            var verb = Next();
            if (verb == "is") return new InState(instance, [Next()]);
            return new InState(instance, Names());
        }
        // self == pA / self != pA: which instance acts.
        if (Peek == "self" && PeekAt(1) is "==" or "!=" && PeekAt(2) is { } who && IsIdent(who))
        {
            _i++;
            var negated = Next() == "!=";
            return new SelfIs([Next()], negated);
        }
        var left = Term();
        // A field or parameter that is true or false stands for itself: `not unread`. The loader holds it to its type.
        if (left is FieldRef or ParamRef or If && (Peek == null || !Comparisons.Contains(Peek))) return left;
        var op = Peek == null ? throw new ExprException("the expression ends early") : Next();
        if (!Comparisons.Contains(op))
            throw new ExprException($"expected a comparison or 'is'/'in' after '{Describe(left)}', found '{op}'");
        var right = Term();
        return new Compare(op, left, right);
    }

    private List<string> Names()
    {
        Expect("(");
        var names = new List<string> { Next() };
        while (Peek == ",")
        {
            _i++;
            names.Add(Next());
        }
        Expect(")");
        return names;
    }

    /// <summary>A value as a list writes it: a number, a quoted string or a bare word.</summary>
    internal static object Literal(string token) =>
        long.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n
        : token.Length > 1 && token[0] == '\'' ? token[1..^1] : token;

    internal static string Describe(Expr e) => e switch
    {
        FieldRef f => f.Instance == null ? f.Field : $"{f.Instance}.{f.Field}",
        Count c => $"count({c.Machine}, ...)",
        IntLit i => i.Value.ToString(CultureInfo.InvariantCulture),
        ParamRef p => p.Name,
        StrLit s => s.Value,
        BoolLit b => b.Value ? "true" : "false",
        _ => e.GetType().Name,
    };

    private Over Where(string op, string machine, string? field)
    {
        Expect("where");
        var outer = _where;
        _where = true;
        var condition = Implication();
        _where = outer;
        Expect(")");
        return new Over(op, machine, field, condition);
    }

    private static bool IsIdent(string t) =>
        t.Length > 0 && (char.IsLetter(t[0]) || t[0] == '_') && !t.Contains('.') && t is not ("count" or "not" or "and" or "or" or "true" or "false");

    private Expr Term()
    {
        var left = Atom();
        while (Peek == "+")
        {
            _i++;
            left = new Plus(left, Atom());
        }
        return left;
    }

    private Expr Atom()
    {
        var t = Peek ?? throw new ExprException("the expression ends early");
        if (t == "(")
        {
            _i++;
            var e = Term();
            Expect(")");
            return e;
        }
        if (t == "count")
        {
            _i++;
            Expect("(");
            var machine = Next();
            if (Peek == "where") return Where("count", machine, null);
            var states = new List<string>();
            while (Peek == ",")
            {
                _i++;
                states.Add(Next());
            }
            Expect(")");
            if (states.Count == 0) throw new ExprException($"count({machine}) names no state");
            return new Count(machine, states);
        }
        if (t is "sum" or "any" or "all" && PeekAt(1) == "(")
        {
            _i += 2;
            var over = Next();
            var at = over.IndexOf('.');
            if (t == "sum" != at > 0) throw new ExprException(t == "sum" ? $"sum adds up a field: sum({over}.field where ...)" : $"{t} takes a machine: {t}({over[..Math.Max(at, 0)]} where ...)");
            if (Peek != "where") throw new ExprException($"{t}({over} ...) needs where and a condition");
            return t == "sum" ? Where(t, over[..at], over[(at + 1)..]) : Where(t, over, null);
        }
        if (t == "if" && PeekAt(1) == "(")
        {
            _i += 2;
            var condition = Implication();
            Expect(",");
            var then = Term();
            Expect(",");
            var otherwise = Term();
            Expect(")");
            return new If(condition, then, otherwise);
        }
        _i++;
        if (t is "true" or "false") return new BoolLit(t == "true");
        if (t.StartsWith('\'')) return new StrLit(t[1..^1]);
        if (long.TryParse(t, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)) return new IntLit(n);
        if (t == "$instance") return new SelfName();
        if (t.StartsWith('$')) throw new ExprException($"'{t}' is not a name statewalk knows (did you mean $instance?)");
        if (t is "(" or ")" or "," or "+" || Comparisons.Contains(t) || t is "=>" or "and" or "or" or "not")
            throw new ExprException($"unexpected '{t}'");
        var dot = t.IndexOf('.');
        if (dot < 0)
        {
            if (!IsIdent(t)) throw new ExprException($"unexpected '{t}'");
            return t == "it" ? new ItName() : new FieldRef(_where && t != "self" ? "it" : null, t);
        }
        var head = t[..dot];
        var tail = t[(dot + 1)..];
        if (tail.Length == 0 || tail.Contains('.')) throw new ExprException($"'{t}' is not a field, param.NAME or reported.NAME");
        return head switch
        {
            "param" => new ParamRef(tail),
            "reported" => new ReportedRef(tail),
            "self" => new FieldRef(null, tail),
            _ => new FieldRef(head, tail) { Named = head == "it" },
        };
    }
}
