using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;

namespace Statewalk.Seams;

/// <summary>
/// The proof that a build carries no pause point and no probe: its assembly references nothing of Statewalk.Seams (no assembly
/// reference, no type reference) and holds none of the points' names, in its string literals or anywhere in its
/// bytes. Call it from a test over the assembly a normal build makes, the one that ships:
/// <code>[Fact] public void A_normal_build_carries_no_pause_point() =&gt;
///     SeamsAbsence.Assert(typeof(Daemon).Assembly.Location, ["lease.proven", "lease.restore"]);</code>
/// </summary>
public static class SeamsAbsence
{
    private const string Package = "Statewalk.Seams";

    /// <summary>What in <paramref name="assemblyPath"/> says pause points or probes were compiled in; empty when none. <paramref name="points"/> takes their names, of one whose name is put together the fixed part.</summary>
    public static IReadOnlyList<string> Findings(string assemblyPath, IEnumerable<string>? points = null)
    {
        var findings = new List<string>();
        var bytes = File.ReadAllBytes(assemblyPath);
        using (var pe = new PEReader(new MemoryStream(bytes)))
        {
            if (!pe.HasMetadata) return [$"{assemblyPath} is not a .NET assembly"];
            var md = pe.GetMetadataReader();
            foreach (var handle in md.AssemblyReferences)
                if (md.GetString(md.GetAssemblyReference(handle).Name) == Package)
                    findings.Add($"it references the {Package} assembly");
            foreach (var handle in md.TypeReferences)
            {
                var type = md.GetTypeReference(handle);
                if (md.GetString(type.Namespace) == Package)
                    findings.Add($"it references the type {Package}.{md.GetString(type.Name)}");
            }
            foreach (var handle in md.TypeDefinitions)
            {
                var type = md.GetTypeDefinition(handle);
                if (md.GetString(type.Namespace) == Package || md.GetString(type.Name) is "Seams" or "StatewalkSeams")
                    findings.Add($"it defines the type {md.GetString(type.Namespace)}.{md.GetString(type.Name)}");
            }
        }
        foreach (var point in points ?? [])
        {
            // Metadata names are UTF-8, string literals UTF-16: neither may hold a point's name.
            if (bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(point)) >= 0 || bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(point)) >= 0)
                findings.Add($"it holds the pause point or probe name '{point}'");
        }
        return findings;
    }

    /// <summary>Throws <see cref="SeamsPresentException"/> naming what <see cref="Findings"/> found.</summary>
    public static void Assert(string assemblyPath, IEnumerable<string>? points = null)
    {
        if (Findings(assemblyPath, points) is { Count: > 0 } found)
            throw new SeamsPresentException($"{Path.GetFileName(assemblyPath)} carries pause points or probes, which only a build with "
                + $"-p:StatewalkSeams=true ({Seams.Symbol}) may: {string.Join("; ", found)}");
    }
}

/// <summary>A build that should carry no pause point carries one.</summary>
public sealed class SeamsPresentException(string message) : Exception(message);
