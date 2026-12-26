using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Statewalk.Seams;

/// <summary>
/// Probes across processes: one file per name, holding the name and its last value as JSON. A value is written beside it and
/// renamed over it, so a reader sees the old one or the new one, never a part. The file is called by a hash of the name:
/// names may differ in case alone, hold any character and be of any length.
/// <para>
/// They lie in a folder of their own below the pause points', whose watchers do not look there: a product that probes often
/// must not crowd out the event a parked process waits for.
/// </para>
/// </summary>
internal static class ProbeFiles
{
    private const string Folder = "probes";
    private const string Suffix = ".probe";
    private const int Tries = 100;

    private static readonly Lock s_writing = new();

    /// <summary>The driver's side, before any process starts.</summary>
    internal static void Prepare(string directory) => Directory.CreateDirectory(Path.Combine(directory, Folder));

    /// <summary>
    /// The product's side. A value that cannot be written throws: the driver would otherwise read an older one and take it for
    /// this one. A folder that is gone means the driver is too, and nobody asks any more.
    /// </summary>
    internal static void Write(string directory, string name, JsonNode? value)
    {
        var file = FileOf(directory, name);
        var fresh = $"{file}.{Environment.ProcessId}.new";
        var text = new JsonObject { ["name"] = name, ["value"] = value }.ToJsonString();
        // One at a time in this process, so the last call is the value that stays.
        lock (s_writing)
        {
            try
            {
                File.WriteAllText(fresh, text);
                Retry(() => File.Move(fresh, file, overwrite: true));
            }
            catch (DirectoryNotFoundException) { }
        }
    }

    internal static bool TryRead(string directory, string name, out JsonNode? value)
    {
        value = null;
        var file = FileOf(directory, name);
        string? text = null;
        Retry(() => text = File.Exists(file) ? File.ReadAllText(file) : null);
        if (text == null) return false;
        value = JsonNode.Parse(text)!["value"]?.DeepClone();
        return true;
    }

    internal static void Clear(string directory)
    {
        foreach (var file in Directory.EnumerateFiles(Path.Combine(directory, Folder), "*" + Suffix)) Retry(() => File.Delete(file));
    }

    private static string FileOf(string directory, string name) =>
        Path.Combine(directory, Folder, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name))) + Suffix);

    // On Windows a file that is open for a moment on the other side can be neither renamed over nor opened.
    private static void Retry(Action act)
    {
        for (var k = 1; ; k++)
        {
            try
            {
                act();
                return;
            }
            catch (Exception e) when (k < Tries && e is not DirectoryNotFoundException && (e is IOException or UnauthorizedAccessException)) { }
            Thread.Sleep(1);
        }
    }
}
