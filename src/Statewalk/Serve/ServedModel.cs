using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Statewalk.Binders;
using Statewalk.Gen;
using Statewalk.Scenarios;

namespace Statewalk.Serve;

/// <summary>One scenario as a test runner knows it. <see cref="Inputs"/> is a digest of everything its result depends on.</summary>
public sealed record ServedScenario(string Id, string Feature, Scenario Scenario, string File, string Inputs);

/// <summary>
/// A model whose scenarios are served, and the driver they run on. Its scenarios are made when they are first asked for:
/// a server that is sent one model's scenarios does not explore the others.
/// </summary>
public sealed class ServedModel
{
    private readonly Lazy<(IReadOnlyList<ServedScenario> Served, IReadOnlyList<string> LeftOut)> _scenarios;

    /// <summary>The model the scenarios run against: the binder's part of it when there is a binder.</summary>
    public Model.Model Model { get; }

    /// <summary>The first part of every id, and the group: <c>model</c>, or <c>model@binder</c>.</summary>
    public string Name { get; }

    public string Command { get; }
    public string? Adapter { get; }
    public BinderDef? Binder { get; }
    public IReadOnlyList<ServedScenario> Scenarios => _scenarios.Value.Served;

    /// <summary>The scenarios of the files that are not for the binder: it does not perform a step of them, or does not observe a machine they name.</summary>
    public IReadOnlyList<string> LeftOut => _scenarios.Value.LeftOut;

    /// <param name="modelDigest">Of the text <paramref name="model"/> was read from (<see cref="Evidence.DigestOf"/>).</param>
    /// <param name="files">Scenario files to serve; none for the scenarios <c>gen</c> writes.</param>
    /// <param name="rest">What else a result depends on: the driver's build, the options of the run.</param>
    public ServedModel(Model.Model model, string modelDigest, string command, string? adapter,
        (Placement Placement, BinderSpace Binder)? placed, IReadOnlyList<string> files, Func<IReadOnlyList<string>> rest)
    {
        Binder = placed?.Binder.Binder;
        Model = placed?.Binder.Model ?? model;
        Name = Binder == null ? model.Name : $"{model.Name}@{Binder.Name}";
        Command = Binder?.Driver ?? command;
        Adapter = Binder?.Adapter ?? adapter;
        _scenarios = new(() =>
        {
            IReadOnlyList<ScenarioFile> read = files.Count > 0 ? [.. files.Select(ScenarioParser.Load)]
                : [.. (placed is { } p ? [Generator.ForBinder(p.Placement, p.Binder)] : Generator.Generate(model)).Select(g => ScenarioParser.Parse(g.Text, g.FileName))];
            // As `run` does: a scenario must fit the whole model, and a binder gets those it can perform and see.
            var problems = files.Count == 0 ? [] : read.SelectMany(f => f.Scenarios).SelectMany(s => ScenarioParser.Validate(model, s)).ToList();
            var leftOut = new List<string>();
            string[] shared = [Program.Version, modelDigest, Command, Adapter ?? "", Binder?.Digest ?? "", .. rest()];
            var all = new List<ServedScenario>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var f in read)
            {
                var feature = Path.GetFileNameWithoutExtension(f.Path);
                foreach (var s in f.Scenarios)
                {
                    if (placed is { } b && !b.Binder.Takes(s))
                    {
                        leftOut.Add(s.Name);
                        continue;
                    }
                    var id = $"{Name}/{feature}/{s.Name}";
                    if (!ids.Add(id)) problems.Add($"{s.File}:{s.Line}: '{s.Name}' is the name of an earlier scenario of a file called {feature}: a test runner could not tell them apart");
                    all.Add(new ServedScenario(id, feature, s, files.Count > 0 ? s.File : model.SourceFile, Digest([.. shared, .. s.Steps.Select(x => x.Text)])));
                }
            }
            return problems.Count > 0 ? throw new ScenarioException(problems) : (all, leftOut);
        });
    }

    /// <summary>Lengths are part of what is hashed (the texts stand in a JSON array), so moving a boundary changes the digest.</summary>
    private static string Digest(string[] parts) => Evidence.Sha(JsonSerializer.Serialize(parts));

    /// <summary>
    /// A digest of a file, or of a folder's files by name and content. A link counts by where it points and by what is there.
    /// A folder that is reached again, by a link to one above it or a second link, counts by which one it is.
    /// </summary>
    public static string DigestOfPath(string path)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Text(string s)
        {
            var bytes = Encoding.UTF8.GetBytes(s);
            hash.AppendData(BitConverter.GetBytes(bytes.Length));
            hash.AppendData(bytes);
        }
        var folders = new Dictionary<string, int>(StringComparer.Ordinal);
        void Add(FileSystemInfo x, string name)
        {
            Text(name);
            if (x.LinkTarget is { } to)
            {
                Text("link " + to);
                // A link that leads nowhere, or in a circle, is its text alone; so is one Windows does not follow, a file's link that names a folder.
                // Anywhere else a refusal is one: what may not be read must not go missing from the digest unnoticed.
                FileSystemInfo? there;
                try { there = x.ResolveLinkTarget(returnFinalTarget: true); }
                catch (IOException) { there = null; }
                catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows() && x is FileInfo) { there = null; }
                if (there is not { Exists: true }) return;
                x = there;
            }
            if (x is DirectoryInfo d)
            {
                if (!folders.TryAdd(Path.TrimEndingDirectorySeparator(d.FullName), folders.Count))
                {
                    Text($"folder {folders[Path.TrimEndingDirectorySeparator(d.FullName)]} again");
                    return;
                }
                Text("folder");
                foreach (var c in d.EnumerateFileSystemInfos().OrderBy(c => c.Name, StringComparer.Ordinal)) Add(c, name + "/" + c.Name);
                Text("end");
                return;
            }
            Text("file");
            using var s = File.OpenRead(x.FullName);
            hash.AppendData(SHA256.HashData(s));
        }
        // The folder that is named is looked into even when the name is a link: a build output often is one.
        FileSystemInfo top = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
        if (top is DirectoryInfo && top.ResolveLinkTarget(returnFinalTarget: true) is { } real) top = real;
        Add(top, "");
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
