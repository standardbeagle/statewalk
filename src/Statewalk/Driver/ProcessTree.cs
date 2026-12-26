using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Statewalk.Driver;

/// <summary>Ends a process and what it started: SIGTERM, time to finish, then SIGKILL for whatever is left.</summary>
internal static class ProcessTree
{
    private const int SigKill = 9, SigTerm = 15;

    /// <summary>A process, told from a later one with the same number by when it started.</summary>
    public readonly record struct Member(int Pid, ulong Started);

    /// <summary>
    /// The process and what is below it now; empty when it has exited, and where there is no /proc to find children in.
    /// </summary>
    public static List<Member> Of(Process root)
    {
        if (!OperatingSystem.IsLinux() || root.HasExited) return [];
        try { return Members(root.Id); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>
    /// Ends <paramref name="members"/>, then whatever is left below <paramref name="root"/>. Where there are no members to be
    /// found, the tree is killed at once: a SIGTERM to the root alone would leave its children behind.
    /// </summary>
    public static async Task EndAsync(IReadOnlyList<Member> members, Process root, TimeSpan grace)
    {
        foreach (var m in members) Signal(m, SigTerm);
        var since = Stopwatch.GetTimestamp();
        while (members.Any(Lives) && Stopwatch.GetElapsedTime(since) < grace) await Task.Delay(50);
        try
        {
            // What was started since is still below its parent.
            foreach (var m in members.Where(Lives).SelectMany(m => Members(m.Pid)).ToHashSet()) Signal(m, SigKill);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        try { root.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { }
    }

    /// <summary>Asks this one process to end, and leaves what it started to it.</summary>
    public static void Terminate(Process process)
    {
        if (!OperatingSystem.IsWindows() && !process.HasExited) _ = kill(process.Id, SigTerm);
    }

    private static void Signal(Member m, int signal)
    {
        if (Lives(m)) _ = kill(m.Pid, signal);
    }

    private static bool Lives(Member m) => Read(m.Pid) is { } now && now.Started == m.Started;

    /// <summary>The process and everything below it.</summary>
    private static List<Member> Members(int root)
    {
        if (Read(root) is not { } top) return [];
        var children = new Dictionary<int, List<Member>>();
        foreach (var dir in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(dir), NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || Read(pid) is not { } p) continue;
            if (!children.TryGetValue(p.Parent, out var list)) children[p.Parent] = list = [];
            list.Add(new Member(pid, p.Started));
        }
        var found = new List<Member> { new(root, top.Started) };
        for (var i = 0; i < found.Count; i++) found.AddRange(children.GetValueOrDefault(found[i].Pid) ?? []);
        return found;
    }

    /// <summary>Null for a process that is gone, or has ended and only waits to be collected.</summary>
    private static (int Parent, ulong Started)? Read(int pid)
    {
        string stat;
        try { stat = File.ReadAllText($"/proc/{pid}/stat"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        // "pid (name) state ppid ..."; the name may hold spaces and brackets. The start time is the 22nd field.
        var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
        return fields[0] is "Z" or "X" ? null : (int.Parse(fields[1], CultureInfo.InvariantCulture), ulong.Parse(fields[19], CultureInfo.InvariantCulture));
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int signal);
}
