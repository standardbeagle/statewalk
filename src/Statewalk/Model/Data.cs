using System.Globalization;
using Statewalk.Engine;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Statewalk.Model;

/// <summary>The value of every (instance, field) slot of a model, in <see cref="Model.DataSlots"/> order. Immutable, compared by value.</summary>
public sealed class DataValues : IEquatable<DataValues>
{
    private readonly object[] _values;
    private readonly int _hash;

    public DataValues(object[] values)
    {
        _values = values;
        var h = new HashCode();
        foreach (var v in values) h.Add(v);
        _hash = h.ToHashCode();
    }

    public object this[int i] => _values[i];

    public int Count => _values.Length;

    public DataValues With(int i, object value)
    {
        if (Equals(_values[i], value)) return this;
        var copy = (object[])_values.Clone();
        copy[i] = value;
        return new DataValues(copy);
    }

    public bool Equals(DataValues? other)
    {
        if (other == null || other._values.Length != _values.Length) return false;
        for (var i = 0; i < _values.Length; i++)
            if (!Equals(_values[i], other._values[i])) return false;
        return true;
    }

    public override bool Equals(object? obj) => obj is DataValues d && Equals(d);

    public override int GetHashCode() => _hash;

    public override string ToString() => string.Join("|", _values.Select(Values.Text));

    public string Describe(Model model) =>
        string.Join(", ", model.DataSlots.Select((s, i) => $"{s.Instance.Name}.{s.Field.Name}={Values.Format(_values[i])}"));
}

/// <summary>
/// The value of a <c>set-of</c> field: its members in one order with a comma between, or <c>none</c>. Two sets with the same members are the same text,
/// which is also what a scenario shows.
/// </summary>
public static class SetValue
{
    public const string Empty = "none";

    public static string Of(IEnumerable<string> members) =>
        string.Join(", ", members.Distinct().Order(StringComparer.Ordinal)) is { Length: > 0 } text ? text : Empty;

    public static IReadOnlyList<string> Members(string text) =>
        text.Trim() == Empty ? [] : text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>Typed values: parsing what a scenario or a driver says, formatting, and comparing with a field's tolerance.</summary>
public static class Values
{
    /// <summary>
    /// Reads a value of a type: an <c>int</c> is a whole number; <c>minutes</c> is a whole number of minutes
    /// or <c>H:MM</c>; <c>string</c> and <c>choice</c> are the text itself; <c>bool</c> is true or false. Null when it is not one.
    /// </summary>
    public static object? Parse(string type, string? text)
    {
        if (text == null) return null;
        switch (type)
        {
            case "int":
                return long.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n : null;
            case "minutes":
                var t = text.Trim();
                if (long.TryParse(t, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var m)) return m;
                var colon = t.IndexOf(':');
                if (colon > 0 && long.TryParse(t[..colon], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var h)
                              && t.Length - colon - 1 == 2 && long.TryParse(t[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var mm) && mm < 60)
                    return h < 0 || t.StartsWith('-') ? -(Math.Abs(h) * 60 + mm) : h * 60 + mm;
                return null;
            case "bool":
                return text is "true" or "false" ? text == "true" : null;
            case "set":
                return SetValue.Of(SetValue.Members(text));
            default:
                return text;
        }
    }

    /// <summary>Reads a value a driver reported as JSON: a number or a string of the field's type, or a list of strings for a set. Null when it is absent or not one.</summary>
    public static object? FromJson(string type, JsonNode? node)
    {
        if (node == null) return null;
        if (type == "set" && node is JsonArray list)
            return list.All(m => m is JsonValue s && s.GetValueKind() == JsonValueKind.String) ? SetValue.Of(list.Select(m => m!.GetValue<string>())) : null;
        if (node is JsonValue v)
        {
            if (v.GetValueKind() == JsonValueKind.Number)
                return type is "int" or "minutes" && v.TryGetValue<long>(out var n) ? n : type == "string" ? node.ToJsonString() : null;
            if (v.GetValueKind() == JsonValueKind.String) return Parse(type, v.GetValue<string>());
            if (v.GetValueKind() is JsonValueKind.True or JsonValueKind.False) return type == "bool" ? v.GetValue<bool>() : type == "string" ? (v.GetValue<bool>() ? "true" : "false") : null;
        }
        return null;
    }

    public static string Format(object? v) => v switch
    {
        null => "null",
        Unknown => "?",
        long n => n.ToString(CultureInfo.InvariantCulture),
        string s => "'" + s + "'",
        bool b => b ? "true" : "false",
        _ => v.ToString() ?? "",
    };

    /// <summary>The value as a scenario writes it.</summary>
    public static string Text(object v) => v is string s ? s : Format(v);

    public static JsonNode? ToJson(object? v) => v switch
    {
        long n => JsonValue.Create(n),
        string s => JsonValue.Create(s),
        bool b => JsonValue.Create(b),
        _ => null,
    };

    /// <summary>True when an observed value agrees with the model's, within the field's tolerance for ints.</summary>
    public static bool Agree(FieldDef field, object expected, object observed)
    {
        if (expected is Unknown) return true;
        if (expected is long e && observed is long o) return Int128.Abs((Int128)e - o) <= field.Tolerance;
        return Equals(expected, observed);
    }

    /// <summary>The value type an expression has in a model, or null when it cannot be told: "int", "string", "bool" or "set".</summary>
    public static string? TypeOf(Expr e, Model model, string? selfMachine, ActionDef? action) => e switch
    {
        IntLit or Count => "int",
        NoneRead => null,
        StrLit or SelfName => "string",
        Only => "set",
        BoolLit or InState or InSet or Member or SelfIs or Compare or Logic => "bool",
        If i => TypeOf(i.Then, model, selfMachine, action) ?? TypeOf(i.Else, model, selfMachine, action),
        FieldRef f => FieldOf(model, f, selfMachine)?.ValueType,
        ParamRef p => action?.Params.FirstOrDefault(x => x.Name == p.Name) is { } pd ? pd.IsInt ? "int" : "string" : p.Name == ActionDef.Actor ? "string" : null,
        ReportedRef r => action?.Reports.FirstOrDefault(x => x.Name == r.Name) is { } rd ? rd.Type is "int" or "minutes" ? "int" : "string" : null,
        Plus p => TypeOf(p.Left, model, selfMachine, action) == "int" && TypeOf(p.Right, model, selfMachine, action) == "int" ? "int" : "string",
        _ => null,
    };

    public static FieldDef? FieldOf(Model model, FieldRef f, string? selfMachine)
    {
        if (f.Instance is null or "self") return selfMachine == null ? null : model.Machine(selfMachine).Field(f.Field);
        var i = model.IndexOf(f.Instance);
        return i < 0 ? null : model.MachineOf(f.Instance).Field(f.Field);
    }
}

/// <summary>Parameter domains: what is in them, their boundary and class values, and the values model checking tries.</summary>
public static class Params
{
    /// <summary>The value a scenario's text means for a parameter, or null when it is outside the type.</summary>
    public static object? Value(ParamDef p, string text) => p.Type switch
    {
        "int" or "minutes" => Values.Parse(p.Type, text),
        "bool" => text is "true" or "false" ? text : null,
        _ => text,
    };

    /// <summary>True when the text is a value of the parameter's domain.</summary>
    public static bool InDomain(ParamDef p, string text)
    {
        var v = Value(p, text);
        switch (p.Type)
        {
            case "int" or "minutes":
                if (v is not long n) return false;
                return (p.Min == null || n >= p.Min) && (p.Max == null || n <= p.Max);
            case "bool":
                return v != null;
            case "choice":
                return p.Choices.Contains(text);
            default:
                return (p.MinLength == null || text.Length >= p.MinLength) && (p.MaxLength == null || text.Length <= p.MaxLength);
        }
    }

    /// <summary>The text of a parameter in a step: the one given, else the one the action is bound to (<see cref="ActionDef.Bound"/>), else its default.</summary>
    public static string TextOf(ActionDef a, ParamDef p, IReadOnlyDictionary<string, string>? args = null) =>
        args != null && args.TryGetValue(p.Name, out var v) ? v : a.Bound?[p.Name] is { } bound ? Values.Text(bound) : p.Default!;

    /// <summary>The full arguments of a step (<see cref="TextOf"/>).</summary>
    public static Dictionary<string, string> Full(ActionDef a, IReadOnlyDictionary<string, string>? args)
    {
        var full = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in a.Params) full[p.Name] = TextOf(a, p, args);
        return full;
    }

    /// <summary>The first parameter whose given value is outside its domain, or null when all are in it.</summary>
    public static ParamDef? FirstOutOfDomain(ActionDef a, IReadOnlyDictionary<string, string>? args) =>
        a.Params.FirstOrDefault(p => !InDomain(p, TextOf(a, p, args)));

    /// <summary>The typed values of the full arguments, for data ops.</summary>
    public static Dictionary<string, object> Typed(ActionDef a, IReadOnlyDictionary<string, string>? args)
    {
        var d = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var (k, text) in Full(a, args))
            if (a.Params.First(p => p.Name == k) is var p && Value(p, text) is { } v) d[k] = v;
        if (a.BoundActor is { } actor) d[ActionDef.Actor] = actor;
        return d;
    }

    /// <summary>
    /// The values generation tries, with the class each stands for. In the domain: its boundary values
    /// (min and max, or the length bounds) and one value of each class (the default; every choice; true
    /// and false). Outside it, only when the parameter declares the refusal the product answers with:
    /// one past each bound (and the empty string under a minimum length).
    /// </summary>
    public static IReadOnlyList<(string Value, string Class, bool InDomain)> Variants(ParamDef p)
    {
        var list = new List<(string, string, bool)>();
        void Add(string v, string cls, bool inDomain)
        {
            if (list.All(x => x.Item1 != v)) list.Add((v, cls, inDomain));
        }
        switch (p.Type)
        {
            case "int" or "minutes":
                if (p.Min is { } min) Add(I(min), "min", true);
                if (p.Default != null) Add(p.Default, "default", true);
                if (p.Max is { } max) Add(I(max), "max", true);
                if (p.Refusal != null)
                {
                    if (p.Min is { } lo) Add(I(lo - 1), "below min", false);
                    if (p.Max is { } hi) Add(I(hi + 1), "above max", false);
                }
                break;
            case "bool":
                Add("true", "true", true);
                Add("false", "false", true);
                break;
            case "choice":
                foreach (var c in p.Choices) Add(c, "choice", true);
                break;
            default:
                if (p.Default != null) Add(p.Default, "default", true);
                if (p.MinLength is { } ml && ml > 0) Add(new string('x', (int)ml), "min length", true);
                if (p.MaxLength is { } xl) Add(new string('x', (int)xl), "max length", true);
                if (p.Refusal != null)
                {
                    if (p.MinLength is { } ml2 && ml2 > 0) Add(ml2 > 1 ? new string('x', (int)ml2 - 1) : "", "below min length", false);
                    if (p.MaxLength is { } xl2) Add(new string('x', (int)xl2 + 1), "above max length", false);
                }
                break;
        }
        return list;
    }

    /// <summary>The values model checking tries for a parameter: its in-domain variants, typed.</summary>
    public static IReadOnlyList<object> CheckValues(ParamDef p) =>
        Variants(p).Where(v => v.InDomain).Select(v => Value(p, v.Value)!).Distinct().ToList();

    public static IReadOnlyList<object> CheckValues(ReportDef r)
    {
        var list = new List<object>();
        var isInt = r.Type is "int" or "minutes";
        foreach (var text in new[] { r.Min?.ToString(CultureInfo.InvariantCulture), r.Default, r.Max?.ToString(CultureInfo.InvariantCulture) })
            if (text != null && Values.Parse(isInt ? r.Type : "string", text) is { } v && !list.Contains(v)) list.Add(v);
        return list;
    }

    private static string I(long n) => n.ToString(CultureInfo.InvariantCulture);
}

/// <summary>How a step changes data: the ops of the acting instance's move, in order, each reading the world before the step.</summary>
public static class DataSemantics
{
    /// <summary>
    /// The data after a step. <paramref name="args"/> are the typed parameter values and <paramref name="reported"/>
    /// the values the driver reported; an op whose value reads something absent sets its target unknown. What follows the
    /// step reads the world and the data as the action before it left them.
    /// </summary>
    public static DataValues Apply(Model model, World before, DataValues data, ActionDef action, string instance,
        IReadOnlyDictionary<string, object>? args, IReadOnlyDictionary<string, object>? reported)
    {
        var next = Move(model, before, data, action, instance, args, reported);
        if (!model.HasFollows) return next;
        foreach (var t in Semantics.Take(model, before, action, instance).Skip(1)) next = Move(model, t.Before, next, t.Step.Action, t.Step.Instance, null, null);
        return next;
    }

    /// <summary>The data after the action alone.</summary>
    internal static DataValues Move(Model model, World before, DataValues data, ActionDef action, string instance,
        IReadOnlyDictionary<string, object>? args, IReadOnlyDictionary<string, object>? reported)
    {
        var env = new WorldEnv(model, before, data, instance, args ?? action.Bound, reported);
        var next = data;
        foreach (var op in action.DataOps.Concat(Semantics.MoveIn(model, before, action, instance)?.DataOps ?? []))
        {
            if (op.Kind == "keep" || op.When != null && !op.When.Holds(env)) continue;
            var slot = model.SlotOf(op.Instance ?? instance, op.Field);
            // In the search, a field nothing reads has no value to change.
            if (ReferenceEquals(data, before.Facts) && !model.IsFact(slot)) continue;
            var v = op.Value!.Eval(env);
            if (op.Kind == "set")
            {
                next = next.With(slot, v);
                continue;
            }
            var cur = next[slot];
            if (model.DataSlots[slot].Field.Type == "set")
            {
                next = next.With(slot, cur is string held && v is string more ? SetValue.Of([.. SetValue.Members(held), .. SetValue.Members(more)]) : Unknown.Value);
                continue;
            }
            if (cur is long a && v is long b)
            {
                var sum = a + b;
                next = next.With(slot, op.Cap is { } cap && sum > cap ? cap : sum);
            }
            else next = next.With(slot, Unknown.Value);
        }
        return next;
    }

    /// <summary>True when every bounded int field is within its bound: model checking explores steps only from such a world.</summary>
    public static bool InBound(Model model, DataValues data)
    {
        for (var i = 0; i < model.DataSlots.Count; i++)
            if (model.DataSlots[i].Field.Bound is { } b && data[i] is long n && n > b) return false;
        return true;
    }
}
