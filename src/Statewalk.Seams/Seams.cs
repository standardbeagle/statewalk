using System.Diagnostics;

namespace Statewalk.Seams;

/// <summary>
/// Pause points: a named place in product code where one thread or process can be stopped while another runs, so a
/// statewalk race model's interleavings happen exactly, every time, with no load and no sleeps.
/// <para>
/// <c>Seams.At("lease.proven")</c> is <see cref="ConditionalAttribute">conditional</see> on <see cref="Symbol"/>: in a
/// build that does not define it (every normal build, every release) the compiler removes the call, its argument
/// and the reference to this assembly, so the shipped product carries no seam, not even a disabled check. A build
/// with <c>-p:StatewalkSeams=true</c> (the package's targets define the symbol) keeps them, and there a point does
/// nothing until a driver arms it: in-process through a <see cref="SeamControl"/>, or across processes through a
/// <see cref="SeamDirectory"/> the process was started with (<see cref="DirectoryVariable"/>).
/// </para>
/// </summary>
public static class Seams
{
    /// <summary>The compilation symbol that keeps pause points in a build.</summary>
    public const string Symbol = "STATEWALK_SEAMS";

    /// <summary>The variable naming a <see cref="SeamDirectory"/>, for a process the driver started.</summary>
    public const string DirectoryVariable = "STATEWALK_SEAMS_DIR";

    /// <summary>The variable naming the actor a process is, in a scenario (<see cref="SeamDirectory.EnvironmentFor"/>).</summary>
    public const string ActorVariable = "STATEWALK_SEAMS_ACTOR";

    /// <summary>The longest a point waits for a cross-process driver that stopped answering, so a dead driver never wedges a product.</summary>
    public static readonly TimeSpan MaxPause = TimeSpan.FromMinutes(2);

    private static Action<string>? s_hook;

    internal static Action<string>? Hook
    {
        get => Volatile.Read(ref s_hook);
        set => Volatile.Write(ref s_hook, value);
    }

    /// <summary>
    /// A pause point. The thread that reaches it stops here when a driver armed <paramref name="point"/> for its actor,
    /// until the driver lets it go; otherwise it goes straight on. Removed by the compiler unless <see cref="Symbol"/>
    /// is defined in the calling project.
    /// </summary>
    [Conditional(Symbol)]
    public static void At(string point)
    {
        if (Hook is { } hook)
        {
            hook(point);
            return;
        }
        if (Environment.GetEnvironmentVariable(DirectoryVariable) is { Length: > 0 } directory)
            SeamDirectory.Reach(directory, Environment.GetEnvironmentVariable(ActorVariable) ?? "", point);
    }
}

/// <summary>Where an actor's work stands after <see cref="SeamControl.SettleAsync"/>: parked at a point, ended, or blocked.</summary>
public enum SettleKind
{
    /// <summary>It reached an armed point and is parked there.</summary>
    Parked,

    /// <summary>Its work finished (returned or threw).</summary>
    Ended,

    /// <summary>It neither parked nor ended within <see cref="SeamControl.Settle"/>: it waits on something (a lock, a gate).</summary>
    Blocked,
}

/// <summary>What <see cref="SeamControl.SettleAsync"/> saw: the kind, and the point when it parked.</summary>
public readonly record struct Settled(SettleKind Kind, string? Point = null)
{
    public override string ToString() => Kind == SettleKind.Parked ? $"parked at {Point}" : Kind.ToString().ToLowerInvariant();
}
