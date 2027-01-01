using System.Text;
using Statewalk.Engine;
using Statewalk.Model;
using static Statewalk.Export.TlaExport;

namespace Statewalk.Export;

/// <summary>
/// What a TLA+ module says of the time without end: <c>Spec</c> with the declared <see cref="Fairness"/>, and each rule without a step
/// bound (<see cref="Model.Model.InTheEnd"/>) as a temporal property that TLC judges as <see cref="Eventually"/> does.
/// </summary>
internal static class TlaInTheEnd
{
    /// <summary>
    /// The model the temporal properties are about. Where data decides nothing, <see cref="StateSpace"/> leaves it out, and a step that
    /// only counts something up is no way on; so it is left out here as well, in a module of its own.
    /// </summary>
    public static Model.Model ModelOf(Model.Model model)
    {
        if (!model.InTheEnd.Any() || !model.HasData || model.Decides) return model;
        var machines = model.Machines.Select(m => m with
        {
            Fields = [],
            Actions = [.. m.Actions.Select(a => a with { DataOps = [], Changes = [], Reports = [], Moves = [.. a.Moves.Select(mv => mv with { Data = null })] })],
        }).ToList();
        return new Model.Model($"{model.Name}-control", model.Fixture, machines, model.Actors, [], model.SourceFile) { Kind = model.Kind, Eventually = [.. model.InTheEnd] };
    }

    /// <summary>The rules that are properties of this model's module; those without a bound that are not are in the one of <see cref="ModelOf"/>.</summary>
    public static IReadOnlyList<EventuallyDef> Properties(Model.Model model) => ReferenceEquals(ModelOf(model), model) ? [.. model.InTheEnd] : [];

    /// <param name="actions">The module's name for each action on each instance.</param>
    /// <param name="capacity">Where the model has no more instances to create, for any creation but one that is a fault.</param>
    public static void Write(StringBuilder sb, Model.Model model, IReadOnlyList<(ActionDef Action, string Name)> actions, string capacity)
    {
        var rules = Properties(model);
        var other = ModelOf(model);
        var fair = actions.Where(a => a.Action.Fair != Fairness.None).ToList();
        if (!ReferenceEquals(other, model)) sb.AppendLine($"\\* What has to come true in the end is in {ModuleName(other)}.tla, which leaves out the data that decides nothing.");
        if (rules.Count == 0 && (fair.Count == 0 || !ReferenceEquals(other, model)))
        {
            sb.AppendLine("Spec == Init /\\ [][Next]_vars");
            sb.AppendLine();
            return;
        }
        var goes = actions.Where(a => !a.Action.Fault).Select(a => a.Name).ToList();
        sb.AppendLine("\\* Every step but a fault.");
        sb.AppendLine("Goes ==");
        foreach (var n in goes.DefaultIfEmpty("FALSE")) sb.AppendLine($"    \\/ {n}");
        sb.AppendLine();
        sb.AppendLine("\\* Something goes on as long as it can. Whose turn it is, only the fairness that the model declares says.");
        sb.AppendLine("Spec == Init /\\ [][Next]_vars");
        sb.AppendLine("    /\\ WF_vars(Goes)");
        foreach (var (a, name) in fair) sb.AppendLine($"    /\\ {(a.Fair == Fairness.Strong ? "SF" : "WF")}_vars({name})");
        sb.AppendLine();
        if (rules.Count == 0) return;
        sb.AppendLine("\\* Nothing goes on, and a creating action waits only for an instance the model does not declare.");
        sb.AppendLine($"ModelEnds == ~ENABLED <<Goes>>_vars /\\ ({capacity})");
        sb.AppendLine();
        // A fault may happen any number of times; the rule is about the ways on which that ends.
        var calm = model.Actions.Any(a => a.Fault) ? "<>[][Goes]_vars => " : "";
        foreach (var e in rules)
        {
            sb.AppendLine($"\\* in the end, again and again: {e.Text}");
            // As one value, or TLC would take the sides of the or apart and read each where the other has settled it.
            sb.AppendLine($"{PropertyName(e)} == {calm}[]<>((({Expr(e.Expr, model)}) \\/ ModelEnds) = TRUE)");
        }
        sb.AppendLine();
    }
}
