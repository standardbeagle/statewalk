using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Statewalk.Testability;

/// <summary>What the application left to its driver, which made the driver large.</summary>
public enum Burden
{
    /// <summary>The application does not say what state it is in: the driver remembers it or puts it together.</summary>
    State,
    /// <summary>The application does not say when it is done, or acts on a clock of its own: the driver waits, polls or moves time.</summary>
    Timing,
    /// <summary>The application has no direct way into a state: the driver stands in for a part of it or writes behind its back.</summary>
    Setup,
}

/// <summary>One place in a driver that does the application's work: <paramref name="What"/> in <paramref name="Member"/>, at these lines.</summary>
public sealed record DriverPlace(Burden Burden, string File, string Member, string What, IReadOnlyList<int> Lines);

/// <summary>A driver as its source has it. <paramref name="Lines"/> are those from its declaration to its end; for a language other than C#, the file's.</summary>
public sealed record DriverSource(string Name, string File, int Line, int Lines, IReadOnlyList<DriverPlace> Places);

/// <summary>
/// The size of each driver, and why a large one is large. That is a finding about the application, which is hard to test,
/// and no fault of the driver: it never changes a verdict or an exit code. The places are signs found in the text of the
/// source. They say where to look, and a person decides whether each is work the application should take over.
/// </summary>
public sealed partial class DriverReport
{
    public const int DefaultThreshold = 200;

    /// <summary>This many conditions in what observe runs are more than one read for a look.</summary>
    private const int ManyConditions = 3;

    /// <summary>All drivers, the largest first.</summary>
    public IReadOnlyList<DriverSource> Drivers { get; }

    public int Threshold { get; }

    public IReadOnlyList<DriverSource> Large => [.. Drivers.Where(d => d.Lines > Threshold)];

    private DriverReport(IEnumerable<DriverSource> drivers, int threshold)
    {
        Drivers = [.. drivers.OrderByDescending(d => d.Lines).ThenBy(d => d.Name, StringComparer.Ordinal).ThenBy(d => d.File, StringComparer.Ordinal)];
        Threshold = threshold;
    }

    /// <summary>Reads the drivers in these files, and in the folders among them at any depth. A path that does not exist is the caller's to report.</summary>
    public static DriverReport Read(IEnumerable<string> paths, int threshold = DefaultThreshold)
    {
        var files = paths.SelectMany(p => Directory.Exists(p) ? SourcesIn(p) : [p]).DistinctBy(Path.GetFullPath).ToList();
        var texts = files.Select(f => (File: f, Text: File.ReadAllText(f))).ToLookup(t => t.File.EndsWith(".cs", StringComparison.OrdinalIgnoreCase));
        return new DriverReport([.. CSharpDrivers(texts[true]), .. texts[false].Select(t => OtherDriver(t.File, t.Text)).OfType<DriverSource>()], threshold);
    }

    private static readonly string[] Extensions = [".cs", ".py", ".js", ".mjs", ".cjs", ".ts", ".mts", ".tsx"];

    private static IEnumerable<string> SourcesIn(string folder)
    {
        foreach (var f in Directory.GetFiles(folder).Where(f => Extensions.Contains(Path.GetExtension(f).ToLowerInvariant())).Order(StringComparer.Ordinal)) yield return f;
        foreach (var d in new DirectoryInfo(folder).GetDirectories().OrderBy(d => d.Name, StringComparer.Ordinal))
        {
            // What a build or a package manager put there is nobody's driver, and a link may lead round in a circle.
            if (d.Name is "bin" or "obj" or "node_modules" || d.Name.StartsWith('.') || d.LinkTarget != null) continue;
            foreach (var f in SourcesIn(Path.Combine(folder, d.Name))) yield return f;
        }
    }

    private static int LineOf(string text, int offset) => text.AsSpan(0, offset).Count('\n') + 1;

    private static List<int> Ordered(IEnumerable<int> lines) => [.. lines.Distinct().Order()];

    // ---- C#: a driver is a type

    /// <summary>One declaration of a type, with its text as it is and blanked. A partial type has several.</summary>
    private sealed record Part(string File, string Text, string Blank, CSharpType Type, List<CSharpMember> Members)
    {
        public int LineAt(int offset) => LineOf(Text, offset);
        public int Lines => LineAt(Type.Close) - LineAt(Type.Start) + 1;
    }

    /// <summary>
    /// A driver is a type with a perform and an observe method, whatever its interface is called, or one that inherits
    /// from such a type: a program that hosts many drivers often has an interface of its own for them.
    /// </summary>
    private static IEnumerable<DriverSource> CSharpDrivers(IEnumerable<(string File, string Text)> files)
    {
        var parts = files.SelectMany(f =>
        {
            var blank = CSharpText.Blank(f.Text);
            return CSharpText.Types(blank).Select(t => new Part(f.File, f.Text, blank, t, CSharpText.Members(blank, t)));
        });
        var types = parts.GroupBy(p => p.Type.Partial ? (p.Type.Name, "", 0) : (p.Type.Name, p.File, p.Type.Start)).Select(g => g.ToList()).ToList();
        static bool Has(List<Part> type, string method) => type.Any(p => p.Members.Any(m => m.IsCode && IsOp(m, method)));
        var drivers = types.Where(t => Has(t, "Perform") && Has(t, "Observe")).ToList();
        while (true)
        {
            var names = drivers.Select(d => d[0].Type.Name).ToHashSet(StringComparer.Ordinal);
            var more = types.Except(drivers).Where(t => t.Any(p => p.Type.Bases.Any(names.Contains))).ToList();
            if (more.Count == 0) break;
            drivers.AddRange(more);
        }
        return drivers.Select(d => new DriverSource(d[0].Type.Name, d[0].File, d[0].LineAt(d[0].Type.Start), d.Sum(p => p.Lines),
            [.. StatePlaces(d), .. d.SelectMany(TimingPlaces), .. d.SelectMany(SetupPlaces)]));
    }

    private static bool IsOp(CSharpMember m, params string[] ops) => ops.Any(op => m.Names[0] == op || m.Names[0] == op + "Async");

    private static IEnumerable<DriverPlace> StatePlaces(List<Part> driver)
    {
        var members = driver.SelectMany(p => p.Members.Select(m => (Part: p, Member: m, Body: p.Blank[m.Start..m.End]))).ToList();
        var code = members.Where(m => m.Member.IsCode).ToList();
        // What observe runs: itself and every member it names, directly or through another.
        var looks = code.Where(m => IsOp(m.Member, "Observe")).ToList();
        for (var k = 0; k < looks.Count; k++)
        {
            var words = Words(looks[k].Body);
            looks.AddRange(code.Where(m => !looks.Contains(m) && !IsOp(m.Member, "Perform") && words.Contains(m.Member.Names[0])));
        }
        var read = looks.SelectMany(l => Words(l.Body)).ToHashSet(StringComparer.Ordinal);
        var seen = looks.SelectMany(l => Writes(l.Body).Concat(Changes(l.Body))).Select(w => w.Name).ToHashSet(StringComparer.Ordinal);
        // A nested record of the driver's own holds state as a field does.
        var fields = members.Where(m => m.Member.IsField).SelectMany(m => m.Member.Names)
            .Concat(driver.SelectMany(p => CSharpText.Types(p.Blank).Where(t => t.Open > p.Type.Open && t.Close < p.Type.Close)
                .SelectMany(t => CSharpText.Members(p.Blank, t)).Where(m => !m.IsType).SelectMany(m => m.Names)))
            .ToHashSet(StringComparer.Ordinal);
        // Adding to a list is no state by itself: it is one when observe asks what is in it.
        var asked = looks.SelectMany(l => Membership().Matches(l.Body)).Select(m => m.Groups["name"].Value).ToHashSet(StringComparer.Ordinal);
        // What a reset sets is the start of a scenario, and what observe itself writes is a cache or what it saw.
        var kept = code.Where(m => !looks.Contains(m) && m.Member.Names[0] != driver[0].Type.Name && !IsOp(m.Member, "Start", "Reset", "Dispose", "Shutdown"))
            .SelectMany(m => Writes(m.Body).Where(w => w.IsState).Concat(Changes(m.Body).Where(c => asked.Contains(c.Name))).Select(w => (m.Part.File, w.Name, Line: m.Part.LineAt(m.Member.Start + w.At))))
            .Where(w => fields.Contains(w.Name) && read.Contains(w.Name) && !seen.Contains(w.Name));
        foreach (var f in kept.GroupBy(w => (w.Name, w.File)))
            yield return new(Burden.State, f.Key.File, f.Key.Name, "remembered from what the driver did, and observe answers from it", Ordered(f.Select(w => w.Line)));
        foreach (var l in looks)
            if (Condition().Matches(l.Body) is { Count: >= ManyConditions } conditions)
                yield return new(Burden.State, l.Part.File, l.Member.Names[0], $"observe puts the state together under {conditions.Count} conditions", Ordered(conditions.Select(c => l.Part.LineAt(l.Member.Start + c.Index))));
    }

    private static HashSet<string> Words(string text) => Word().Matches(text).Select(w => w.Value).ToHashSet(StringComparer.Ordinal);

    /// <summary>The collections a body adds to or takes from.</summary>
    private static IEnumerable<(string Name, bool IsState, int At)> Changes(string body) =>
        Change().Matches(body).Select(m => (m.Groups["name"].Value, true, m.Index));

    /// <summary>The names a body assigns to. <c>IsState</c>: it writes a word, a truth or nothing, and not a thing the product gave, such as an id.</summary>
    private static IEnumerable<(string Name, bool IsState, int At)> Writes(string body)
    {
        foreach (Match m in Count().Matches(body)) yield return (m.Groups["name"].Value, true, m.Index);
        foreach (Match m in Assignment().Matches(body))
        {
            var from = m.Index + m.Length;
            var value = CSharpText.Expression(body, from);
            if (m.Groups["name"].Success)
            {
                yield return (m.Groups["name"].Value, IsState(value), m.Index);
                continue;
            }
            // (_item, _state) = (item, "Listed"): each its own, when both sides have as many.
            var to = CSharpText.Split(m.Groups["tuple"].Value, ',');
            var values = value.StartsWith('(') && value.EndsWith(')') ? CSharpText.Split(value[1..^1], ',') : [];
            for (var k = 0; k < to.Count; k++)
                if (LastWord().Match(to[k]) is { Success: true } target) yield return (target.Value, values.Count == to.Count && IsState(values[k]), m.Index);
        }
    }

    private static bool IsState(string value) => Literal().IsMatch(NotTheValue().Replace(value, ""));

    // Moving the clock when the model says that time passes is an action like any other.
    private static IEnumerable<DriverPlace> TimingPlaces(Part part) =>
        InMembers(part, Burden.Timing, m => IsOp(m, "Advance") ? [] : Timing().Matches(part.Blank[m.Start..m.End]));

    private static IEnumerable<DriverPlace> SetupPlaces(Part part)
    {
        var plays = part.Type.Bases.Where(b => InterfaceName().IsMatch(b) && !DriverInterface().IsMatch(b)).ToList();
        if (plays.Count > 0)
            yield return new(Burden.Setup, part.File, part.Type.Name, $"the driver itself stands in for {string.Join(", ", plays)}", [part.LineAt(part.Type.Start)]);
        // SQL is inside a string, so it is looked for in the text as it is.
        foreach (var p in InMembers(part, Burden.Setup, m => Faked().Matches(part.Blank[m.Start..m.End]).Concat(Sql().Matches(part.Text[m.Start..m.End])))) yield return p;
    }

    private static IEnumerable<DriverPlace> InMembers(Part part, Burden burden, Func<CSharpMember, IEnumerable<Match>> signs) =>
        part.Members.Select(m => Place(burden, part.File, m.Names[0], signs(m), at => part.LineAt(m.Start + at))).OfType<DriverPlace>();

    private static DriverPlace? Place(Burden burden, string file, string member, IEnumerable<Match> signs, Func<int, int> lineAt) =>
        signs.OrderBy(s => s.Index).ToList() is { Count: > 0 } found
            ? new(burden, file, member, string.Join(", ", found.Select(s => s.Value.Trim('.', '(')).Distinct()), Ordered(found.Select(s => lineAt(s.Index))))
            : null;

    // ---- other languages: a driver is a file

    /// <summary>A file that knows both ops of the protocol is a driver. Its state is not judged: that takes knowing what observe runs.</summary>
    private static DriverSource? OtherDriver(string file, string text)
    {
        if (!PerformOp().IsMatch(text) || !ObserveOp().IsMatch(text)) return null;
        var name = Path.GetFileNameWithoutExtension(file);
        var code = LineComment().Replace(text, m => new string(' ', m.Length));
        DriverPlace? Look(Burden burden, IEnumerable<Match> signs) => Place(burden, file, name, signs, at => LineOf(text, at));
        var places = new[] { Look(Burden.Timing, Timing().Matches(code)), Look(Burden.Setup, Faked().Matches(code).Concat(Sql().Matches(code))) };
        return new DriverSource(name, file, 1, LineOf(text, text.TrimEnd().Length), [.. places.OfType<DriverPlace>()]);
    }

    // ---- the report

    private static string Heading(Burden b) => b switch
    {
        Burden.State => "state it had to work out",
        Burden.Timing => "timing it had to control",
        _ => "setup it had to fake",
    };

    private double Median => Drivers.Count == 0 ? 0 : (Drivers[Drivers.Count / 2].Lines + Drivers[(Drivers.Count - 1) / 2].Lines) / 2.0;

    public void Write(TextWriter o)
    {
        var large = Large;
        o.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{Drivers.Count} driver{(Drivers.Count == 1 ? "" : "s")}, median {Median} lines, {large.Count} over {Threshold}"));
        if (large.Count == 0) return;
        o.WriteLine("Finding about the application: it is hard to test where its driver is large. No verdict or exit code changes by it.");
        foreach (var d in large)
        {
            o.WriteLine();
            o.WriteLine($"{d.Name}: {d.Lines} lines ({d.File}:{d.Line})");
            foreach (var burden in d.Places.GroupBy(p => p.Burden))
            {
                o.WriteLine($"  {Heading(burden.Key)}:");
                foreach (var p in burden)
                    o.WriteLine($"    {p.Member}: {p.What} ({(p.File == d.File ? "" : p.File + " ")}line{(p.Lines.Count == 1 ? "" : "s")} {string.Join(", ", p.Lines)})");
            }
            if (d.Places.Count == 0) o.WriteLine("  no sign of a reason found in its source: read it to see what the application leaves to it");
        }
        o.WriteLine();
        o.WriteLine("Each place the application should take over is a refactoring task of its own, in the application's project: make the state");
        o.WriteLine("explicit and give it a direct way in. Look for an open task first. A shorter driver alone only hides the problem.");
    }

    public JsonObject ToJson() => new()
    {
        ["threshold"] = Threshold,
        ["summary"] = new JsonObject { ["drivers"] = Drivers.Count, ["medianLines"] = Median, ["large"] = Large.Count },
        ["drivers"] = new JsonArray(Drivers.Select(d => (JsonNode?)new JsonObject
        {
            ["name"] = d.Name,
            ["file"] = d.File,
            ["line"] = d.Line,
            ["lines"] = d.Lines,
            ["large"] = d.Lines > Threshold,
            ["places"] = new JsonArray(d.Places.Select(p => (JsonNode?)new JsonObject
            {
                ["reason"] = p.Burden.ToString().ToLowerInvariant(),
                ["file"] = p.File,
                ["member"] = p.Member,
                ["what"] = p.What,
                ["lines"] = new JsonArray(p.Lines.Select(l => (JsonNode?)l).ToArray()),
            }).ToArray()),
        }).ToArray()),
    };

    // ---- the signs

    [GeneratedRegex(@"[A-Za-z_]\w*")]
    private static partial Regex Word();

    [GeneratedRegex(@"[A-Za-z_]\w*(?=\s*$)")]
    private static partial Regex LastWord();

    [GeneratedRegex(@"&&|\|\||\bwhen\b|\s\?\s")]
    private static partial Regex Condition();

    /// <summary>`_x = `, `a.State = `, `_x[i] = `, `_x += ` and `(_x, _y) = `; no declaration, comparison or lambda.</summary>
    [GeneratedRegex(@"(?:(?<![\w>\]?]\s+)\b(?<name>[A-Za-z_]\w*)(?:\[[^\]\n]*\])?|(?<![\w)])\((?<tuple>[^()\n]*,[^()\n]*)\))\s*(?:[-+|&]=|\?\?=|=(?![=>]))")]
    private static partial Regex Assignment();

    [GeneratedRegex(@"\b(?<name>[A-Za-z_]\w*)(?:\+\+|--)")]
    private static partial Regex Count();

    [GeneratedRegex(@"\b(?<name>[A-Za-z_]\w*)\.(?:Add|Remove|TryAdd|TryRemove|Clear)\(")]
    private static partial Regex Change();

    [GeneratedRegex(@"\b(?<name>[A-Za-z_]\w*)\.Contains(?:Key)?\(")]
    private static partial Regex Membership();

    [GeneratedRegex(@"""|\b(?:true|false|null)\b|==|!=|\bis\b")]
    private static partial Regex Literal();

    /// <summary>What a call or an index is given, and what stands in for a missing value, say nothing about the value.</summary>
    [GeneratedRegex(@"(?<=\w)\((?>[^()]|(?<o>\()|(?<-o>\)))*(?(o)(?!))\)|(?<=\w)\[[^\]]*\]|\?\?[^,;]*")]
    private static partial Regex NotTheValue();

    [GeneratedRegex(@"^I[A-Z]\w*$")]
    private static partial Regex InterfaceName();

    [GeneratedRegex(@"^I\w*Driver\w*$|^I(?:Async)?Disposable$")]
    private static partial Regex DriverInterface();

    [GeneratedRegex(@"\b(?:FakeTimeProvider|ManualTimeProvider|Task\.Delay|Thread\.Sleep|SpinWait|Stopwatch|DateTime(?:Offset)?\.(?:Utc)?Now|TaskCompletionSource|ManualResetEvent(?:Slim)?|AutoResetEvent|SemaphoreSlim|Barrier|CountdownEvent|CancelAfter|Seams\.\w+|time\.(?:sleep|monotonic|time)|asyncio\.(?:sleep|wait_for)|threading\.(?:Event|Barrier)|setTimeout|setInterval|useFakeTimers|advanceTimersByTime|waitForTimeout|mock\.timers|performance\.now|Date\.now)\b|\.(?:Advance|WaitAsync)\(")]
    private static partial Regex Timing();

    [GeneratedRegex(@"\b(?!FakeTimeProvider\b)\w*(?:Fake(?!Timers)|Mock|Stub|Dummy)(?:[A-Z]\w*)?\b|\bBindingFlags\b|\bFile\.(?:WriteAll\w+|AppendAll\w+|Delete|Move|Copy)\b|\bEnvironment\.SetEnvironmentVariable\b|\b(?:vi|jest)\.(?:mock|fn|spyOn)\b|\bunittest\.mock\b|\bmonkeypatch\b|\bos\.environ\b")]
    private static partial Regex Faked();

    /// <summary>Data written past the application.</summary>
    [GeneratedRegex(@"\b(?:INSERT INTO|DELETE FROM|UPDATE \w+ SET)\b")]
    private static partial Regex Sql();

    [GeneratedRegex(@"[""'`]perform[""'`]|\bperform\s*(?::|\()")]
    private static partial Regex PerformOp();

    [GeneratedRegex(@"[""'`]observe[""'`]|\bobserve\s*(?::|\()")]
    private static partial Regex ObserveOp();

    [GeneratedRegex(@"^[ \t]*(?://|#|\*|/\*)[^\r\n]*", RegexOptions.Multiline)]
    private static partial Regex LineComment();
}
