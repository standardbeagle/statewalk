using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Statewalk.Binders;
using Statewalk.Contract;
using Statewalk.Driver;
using Statewalk.Engine;
using Statewalk.Export;
using Statewalk.Gen;
using Statewalk.Kdl;
using Statewalk.Model;
using Statewalk.Runner;
using Statewalk.Scenarios;
using Statewalk.Serve;
using Statewalk.Spaces;
using Statewalk.Terminal;
using Statewalk.Testability;
using Statewalk.Tlc;
using Statewalk.Traces;

namespace Statewalk;

/// <summary>
/// The command line. Exit codes are stable: 0 pass, 1 failures (a violation, a failed scenario, a TLC
/// finding), 2 a model, scenario or usage error, 3 a driver fault, or a tool (docker, TLC) that could not run
/// or a file that could not be read or written, 4 a search that needs more memory than its bound. With <c>--json</c> every command prints exactly one JSON object on stdout (its <c>schema</c>
/// names the shape, docs/cli.md documents it) and its progress goes to stderr.
/// </summary>
public static class Program
{
    public const int ExitPass = 0, ExitFailures = 1, ExitInput = 2, ExitFault = 3, ExitMemory = 4;

    private const string Usage = """
        statewalk — deterministic, model-based state navigation tests

          statewalk check <model.kdl> [--variant NAME | --variants] [--out DIR] [--json]
              Validate the model, explore its states (invariants, deadlocks, unreachable moves) and, when it
              declares data, its data within bounds; write <name>.tla, <name>.cfg and <name>.mmd to DIR
              (default: a folder of its own in the user's cache, printed at the end; never the current one).
              --variants also checks every variant the model declares: each must break the rules its
              expect names.
          statewalk tlc <model.kdl> [--variant NAME] [--out DIR] [--image IMAGE] [--json]
              Export and run TLC in a container (default eclipse-temurin:21-jre, --rm, labelled
              tman.run=$TMAN_RUN_ID) of at most --memory SIZE (default 1024m, at least 256m). Reports invariant violations and deadlocks with the shortest trace.
          statewalk spaces <spaces.kdl> [--space NAME [--seed N] [--walk N] [--requests N] [--minutes N] [--driver "<command>"]]
                        [--estimate] [--out DIR] [--deadline SECONDS] [--image IMAGE] [--json]
              Judge each state space of a project by the kind of evidence it claims (complete, partial, fuzzed, proved,
              concept) and the rules that span them, and report by kind. --estimate only says how large each is
              and which kind would fit. --walk N runs that one walk of a seed again.
          statewalk gen <model.kdl> [--variant NAME] [--binders FILE [--binder NAME]] --out DIR
                        [--combinations N] [--seed N] [--browser-pairs] [--json]
              Write transitions.feature, pairs.feature, refusals.feature and, when an action has
              parameters, params.feature and, when a guard waits, waits.feature; with a binder, binder-NAME.feature: what is placed there.
              combinations.feature has every two values of an action's parameters together, in at most
              --combinations scenarios per action (default 200); --seed (default 1) says which.
              When a state supports a browser step or an action sends something, browser.feature has each such step
              once; --browser-pairs also writes each with every step before and after it, browser-pairs.feature.
          statewalk plan <model.kdl> [<scenarios.feature|DIR>...] --out FILE [--variant NAME] [--json]
              Write scenarios with what must be seen after every step, for a player that runs them inside a
              component's test (drivers/react-hooks). They are what `gen` writes, ordered so that one goes on
              from the one before it, or the ones named, each played whole. The file lists what it leaves out.
          statewalk run <model.kdl> <scenarios.feature|DIR>... --driver "<command>" [--adapter NAME] [--variant NAME]
                        [--refusals] [--junit FILE] [--coverage FILE] [--deadline SECONDS] [--jobs N] [--no-confirm]
                        [--shrink-limit N] [--driver-source FILE|DIR]... [--requests N] [--minutes N] [--json]
              Run scenarios against the driver; --jobs N runs them on N driver processes at once (1-64,
              default 1), reporting in scenario order. A failure is replayed with fewer steps and simpler
              values, at most --shrink-limit times (default 100, 0 for not at all). --driver-source adds what `testability` says of
              the driver's source, which never fails the run. --requests and --minutes are a budget: no scenario
              starts once it is spent, and those left are named.
          statewalk run <model.kdl> [<scenarios.feature|DIR>...] --binders FILE --binder NAME [the options above]
              Run as one binder of the file, with its driver: what is placed there or, of the scenarios
              named, those whose steps it performs. Its --coverage file is what place reads.
          statewalk run <model.kdl> --binders FILE [the options above]
              Run a model that names its levels (levels "classes" "api" "ui") at every one of them, lowest
              first, and say per level what ran, what did not and why, and at which the product first differs.
          statewalk run <model.kdl> --binders FILE --page NAME [--checkpoint FILE [--save-checkpoint] --build PATH...]
                        [--junit FILE] [--deadline SECONDS] [--no-confirm] [--json]
              Walk one page (page "NAME" in the model) through the UI alone: the API gets to the states it
              starts from, or --checkpoint restores them, and the API reads what the page saved.
              --save-checkpoint writes the checkpoint from such a walk. One made from another model,
              --build or format of the data is refused.
          statewalk run <model.kdl> --variants (--driver "<command>" [--adapter NAME] | --binders FILE --binder NAME)
                        [--junit FILE] [--deadline SECONDS] [--json]
              Test the driver: where each variant breaks its rule, it must report that the product differs.
          statewalk place <model.kdl> [<coverage.json|DIR>...] --binders FILE [--variant NAME] [--json]
              Print where each transition, refusal, parameter value and invariant is checked: checked,
              not checked, or not bindable. A model that names its levels asks each of them for all it can
              reach; one that has not run, or where the product disagreed, fails.
          statewalk serve <model.kdl|DIR>... --driver "<command>" [--adapter NAME] [--build PATH]... [--parallel]
                       [--scenarios FILE|DIR]... [--refusals] [--no-confirm] [--shrink-limit N] [--deadline SECONDS] [--only ID]
          statewalk serve <model.kdl> --binders FILE [--binder NAME] [the same options]
              Speak testwalk's driver protocol on stdin and stdout: each scenario is a test that testwalk lists,
              orders, runs and resumes (tier: driver-command "statewalk" "serve" ...). The scenarios are what
              `gen` writes, or those of --scenarios. --build names what the driver is built to, so a result
              counts only for that build; --parallel says that several drivers may run at once. --only ID
              runs that one scenario and prints what happened.
          statewalk explain <model.kdl> <trace.jsonl|DIR>... [--variant NAME] [--unseen N] [--limit N] [--json]
              Say whether executions somebody else drove are ones the model allows: explained, broken (what
              was seen breaks a rule by itself), or not explained, which is neither pass nor failure. Up to
              --unseen steps in a row (default 5) may be missing between two events.
          statewalk testability <FILE|DIR>... [--threshold N] [--json]
              Read the source of drivers: how many lines each has and, for one of more than N (default 200),
              why: state it had to work out, timing it had to control, setup it had to fake. A large driver
              is a finding about the application, which is hard to test. The exit code stays 0.
          statewalk expand <model.kdl> [--variant NAME] [--json]
              Print the model, or that variant of it, as plain KDL that loads by itself.
          statewalk contract <model.kdl> [--variant NAME] [--json]
              Print, per machine, the observable states, the data, each action's refusal codes and
              parameters, the accessible controls and the roles with no route.
          statewalk batch
              Run one command after another in this process: each line of stdin, {"args":["check","model.kdl","--json"]},
              is answered with a line of its exitCode, stdout and stderr. Not for run, tlc, serve and spaces.
          statewalk --version

        Every command that searches a model (check, spaces, gen, plan, run, place, serve, explain) takes --memory SIZE (512m, 2g): a
        search that needs more ends the command with a message and exit code 4. Without it the bound is half of the memory that is free.

        Exit codes: 0 pass, 1 failures, 2 model/scenario/usage error, 3 driver fault, or a tool could not run or a file not be read or written,
        4 a search needs more memory than its bound (--memory).
        Reference: docs/cli.md.
        """;

    public static string Version =>
        typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(Program).Assembly.GetName().Version?.ToString() ?? "0";

    private static bool _json;
    private static ProgramStatus _status = new(null, "");
    private static TextWriter Out => _json ? Console.Error : Console.Out;

    public static async Task<int> Main(string[] args)
    {
        _json = args.Contains("--json");
        // The terminal gives this secret to the program it starts (OSC 7577), and statewalk makes no use of it: no driver and no container client gets it.
        Environment.SetEnvironmentVariable("OSC7577_TOKEN", null);
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            Console.WriteLine(Usage);
            return args.Length == 0 ? ExitInput : ExitPass;
        }
        if (args[0] is "--version" or "version")
        {
            Console.WriteLine(_json ? new JsonObject { ["schema"] = "statewalk.version/1", ["version"] = Version, ["protocol"] = Protocol.Version }.ToJsonString() : $"statewalk {Version} (driver protocol {Protocol.Version})");
            return ExitPass;
        }
        try
        {
            SearchBound.Current = Bound(args);
            return args[0] switch
            {
                "check" => Check(args[1..]),
                "tlc" => await StoppableAsync(stop => TlcAsync(args[1..], stop)),
                "spaces" => await StoppableAsync(stop => SpacesAsync(args[1..], stop)),
                "gen" => Gen(args[1..]),
                "plan" => Plan(args[1..]),
                "run" => await StoppableAsync(stop => RunAsync(args[1..], stop)),
                "contract" => ContractCmd(args[1..]),
                "expand" => Expand(args[1..]),
                "place" => Place(args[1..]),
                "serve" => await StoppableAsync(stop => ServeAsync(args[1..], stop)),
                "explain" => Explain(args[1..]),
                "testability" => TestabilityCmd(args[1..]),
                "batch" => BatchCmd(args[1..]),
                _ => throw new UsageException($"unknown command '{args[0]}'\n{Usage}"),
            };
        }
        catch (ModelException e)
        {
            return Error(ExitInput, "model", "the model has problems:", e.Problems);
        }
        catch (ScenarioException e)
        {
            return Error(ExitInput, "scenarios", "the scenarios have problems:", e.Problems);
        }
        catch (TraceException e)
        {
            return Error(ExitInput, "trace", "the traces have problems:", e.Problems);
        }
        catch (UsageException e)
        {
            return Error(ExitInput, "usage", e.Message, []);
        }
        catch (SearchBoundException e)
        {
            return Error(ExitMemory, "memory", $"{e.Message} (--memory SIZE sets the bound)", []);
        }
        catch (FaultException e)
        {
            return Error(ExitFault, "fault", e.Message, []);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A full disk or a folder that may not be written to is no fault of the model or of this program.
            return Error(ExitFault, "fault", $"a file could not be read or written: {e.Message}", []);
        }
        finally
        {
            _status.Dispose();
        }
    }

    /// <summary>Runs a command that starts processes: told to stop, it ends them and then exits as the signal would have ended it.</summary>
    private static async Task<int> StoppableAsync(Func<StopSignal, Task<int>> command)
    {
        using var stop = new StopSignal();
        try
        {
            var code = await command(stop);
            return stop.Exit ?? code;
        }
        // Whatever it is: a driver that got the same Ctrl-C and died is no fault of the driver.
        catch (Exception) when (stop.Exit is { } exit)
        {
            _status.Stopped();
            Told(() => Console.Error.WriteLine("statewalk: stopped before it finished"));
            return exit;
        }
    }

    private static void Told(Action write)
    {
        try { write(); }
        catch (IOException) { }
    }

    private static int BatchCmd(string[] argv)
    {
        if (Args.Parse(argv, []).Positional.Count > 0) throw new UsageException("batch takes its commands from stdin, one line each");
        var utf8 = new UTF8Encoding(false);
        using var input = new StreamReader(Console.OpenStandardInput(), utf8);
        using var output = new StreamWriter(Console.OpenStandardOutput(), utf8);
        new Batch(args => Main(args).GetAwaiter().GetResult(), (args, why) =>
        {
            _json = args.Contains("--json");
            return Error(ExitInput, "usage", why, []);
        }).Run(input, output);
        return ExitPass;
    }

    private sealed class UsageException(string message) : Exception(message);

    private sealed class FaultException(string message) : Exception(message);

    private static int Error(int code, string kind, string message, IReadOnlyList<string> problems)
    {
        _status.Failed(problems.Count == 0 ? message : $"{message} {problems[0]}");
        // The output itself can be on the disk that is full: the exit code is told all the same.
        Told(() =>
        {
            Console.Error.WriteLine("statewalk: " + message);
            foreach (var p in problems) Console.Error.WriteLine("  " + p);
        });
        if (_json)
            Told(() => Emit(new JsonObject
            {
                ["schema"] = "statewalk.error/1",
                ["exitCode"] = code,
                ["kind"] = kind,
                ["message"] = message,
                ["problems"] = Strings(problems),
            }));
        return code;
    }

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private static void Emit(JsonObject o) => Console.WriteLine(o.ToJsonString(Indented));

    private static JsonArray Strings(IEnumerable<string> xs) => new(xs.Select(x => (JsonNode?)x).ToArray());

    private sealed class Args
    {
        public readonly List<string> Positional = [];
        public readonly Dictionary<string, string?> Options = new(StringComparer.Ordinal);
        private readonly List<(string Key, string Value)> _all = [];

        public static Args Parse(string[] args, string[] known, params string[] flags)
        {
            var a = new Args();
            for (var i = 0; i < args.Length; i++)
            {
                if (!args[i].StartsWith("--", StringComparison.Ordinal))
                {
                    a.Positional.Add(args[i]);
                    continue;
                }
                if (args[i] == "--json" || flags.Contains(args[i])) a.Options[args[i]] = null;
                else if (!known.Contains(args[i])) throw new UsageException($"unknown option {args[i]}");
                else if (i + 1 < args.Length)
                {
                    a._all.Add((args[i], args[i + 1]));
                    a.Options[args[i]] = args[++i];
                }
                else throw new UsageException($"{args[i]} needs a value");
            }
            return a;
        }

        public string? this[string key] => Options.TryGetValue(key, out var v) ? v : null;
        public bool Has(string key) => Options.ContainsKey(key);

        /// <summary>Every value of an option that may be given more than once.</summary>
        public IReadOnlyList<string> All(string key) => [.. _all.Where(o => o.Key == key).Select(o => o.Value)];
    }

    /// <summary>
    /// Where check and tlc write without --out: the user's cache, not the current folder, which is often somebody's checkout.
    /// The hash of the model's full path keeps models of the same name in two checkouts apart.
    /// </summary>
    private static string DefaultOut(string file, Model.Model model) => OutUnder(file, TlaExport.ModuleName(model));

    private static string OutUnder(string file, string name)
    {
        var xdg = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var cache = Path.IsPathFullyQualified(xdg ?? "") ? xdg!
            : OperatingSystem.IsWindows() ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : home.Length > 0 ? Path.Combine(home, ".cache") : "";
        if (cache.Length == 0) throw new UsageException("no home folder to write to: name one with --out DIR");
        var path = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(file)));
        return Path.Combine(cache, "statewalk", "out", $"{name}-{Convert.ToHexStringLower(path)[..8]}");
    }

    private const string NothingRan = "no application code ran; 'statewalk run' with the application's driver tests it";

    /// <summary>Says which kind of model this is, so that nobody counts a design, or a model no driver has run, as a test of the application.</summary>
    private static void SayKind(Model.Model model, string ifApplication) =>
        Out.WriteLine(model.Kind == ModelKind.Concept ? ConceptOnly : $"application model: {ifApplication}");

    private const string ConceptOnly = "concept model: it is about a design, and nothing here tests the application";

    private static Model.Model LoadModel(string path, string? variant = null)
    {
        if (!File.Exists(path)) throw new UsageException($"no model file '{path}'");
        return ModelLoader.Load(path, variant);
    }

    /// <summary>The model and the digest of the very text it was read from: the file may change while a run goes on.</summary>
    private static (Model.Model Model, string Digest) LoadWithDigest(string path, string? variant)
    {
        if (!File.Exists(path)) throw new UsageException($"no model file '{path}'");
        var text = File.ReadAllText(path);
        return (ModelLoader.Parse(text, path, variant), Evidence.DigestOf(text, path, variant));
    }

    private static int Expand(string[] argv)
    {
        var a = Args.Parse(argv, ["--variant"]);
        if (a.Positional.Count != 1) throw new UsageException("expand takes one model file");
        var model = LoadModel(a.Positional[0], a["--variant"]);
        var text = KdlWriter.Write(ModelLoader.Expand(a.Positional[0], a["--variant"]));
        if (_json) Emit(new JsonObject { ["schema"] = "statewalk.expand/1", ["ok"] = true, ["exitCode"] = ExitPass, ["model"] = model.Name, ["kind"] = model.KindName, ["variant"] = a["--variant"], ["text"] = text });
        else Console.Write(text);
        return ExitPass;
    }

    private static JsonArray ViolationsJson(IEnumerable<Found> violations) =>
        new(violations.Select(v => (JsonNode?)WithWay(v, new JsonObject
        {
            ["kind"] = v.Kind,
            ["rule"] = v.Rule,
            ["instance"] = v.Instance,
            ["state"] = v.State,
            ["path"] = Strings(v.Path),
        })).ToArray());

    private static JsonObject WithWay(Found v, JsonObject o)
    {
        if (v.Way == null) return o;
        o["way"] = Strings(v.Way);
        o["why"] = v.Why;
        return o;
    }

    private static void WritePath(TextWriter o, Found v)
    {
        o.WriteLine($"  shortest path: init{string.Concat(v.Path.Select(s => " → " + s))}");
        if (v.Way != null) o.WriteLine($"  and on without it: {(v.Way.Count == 0 ? "" : string.Join(" → ", v.Way) + ": ")}{v.Why}");
    }

    /// <summary>Explores each variant and holds it to its <c>expect</c>. Returns what was found, as JSON.</summary>
    private static (bool Ok, JsonArray? Json) CheckVariants(string file, Model.Model model, TextWriter o)
    {
        var allOk = true;
        var json = new JsonArray();
        foreach (var def in model.Variants)
        {
            var variant = new VariantCheck(def, Explore(LoadModel(file, def.Name)));
            var check = variant.Check;
            allOk &= variant.Ok;
            if (ModelCheck.Assumed(check.Model) is { } assumed && assumed != ModelCheck.Assumed(model)) o.WriteLine($"variant {def.Name}: assumed for {assumed}");
            foreach (var r in def.Expect)
            {
                if (variant.Breaking(r) is not { } v)
                {
                    o.WriteLine($"VARIANT {def.Name}: {r} does not break{(check.Truncated ? " within the state limit" : "")}, and it must");
                    continue;
                }
                o.WriteLine($"variant {def.Name}: breaks {r}, as expected");
                WritePath(o, v);
            }
            if (variant.AlsoBreaks.Count > 0) o.WriteLine($"  also breaks: {string.Join(", ", variant.AlsoBreaks)}");
            var one = new JsonObject
            {
                ["name"] = def.Name,
                ["model"] = check.Model.Name,
                ["ok"] = variant.Ok,
                ["expect"] = Strings(def.Expect),
                ["missing"] = Strings(variant.Missing),
                ["alsoBreaks"] = Strings(variant.AlsoBreaks),
                ["states"] = check.Space.States.Count,
                ["truncated"] = check.Truncated,
                ["violations"] = ViolationsJson(check.Violations),
            };
            if (check.Model.InTheEnd.Any()) one["assumed"] = AssumedJson(check.Model);
            json.Add(one);
        }
        return (allOk, json);
    }

    /// <summary>What the rules without a step bound rely on. Besides the fairness that is listed: something goes on as long as it can.</summary>
    private static JsonObject AssumedJson(Model.Model model) => new()
    {
        ["eventually"] = Strings(model.InTheEnd.Select(e => e.Name)),
        ["strong"] = Strings(ModelCheck.Names(model, Fairness.Strong)),
        ["weak"] = Strings(ModelCheck.Names(model, Fairness.Weak)),
    };

    /// <summary>Explores the model; the terminal is told how many states there are so far.</summary>
    private static ModelCheck Explore(Model.Model model) => ModelCheck.Of(model, (states, withData) =>
        _status.Working(string.Create(CultureInfo.InvariantCulture, $"{model.Name}: {states:N0} states{(withData ? " with data" : "")} explored")));

    /// <summary>
    /// What --memory lets the searches of a command hold; without it, a share of what is free. Read here for all commands, so that none
    /// searches without a bound: one that does not list the option still refuses it.
    /// </summary>
    private static SearchBound Bound(string[] args) => Array.LastIndexOf(args, "--memory") is var at && (at < 0 || at == args.Length - 1) ? SearchBound.OfFreeMemory()
        : TlcRunner.MemoryMb(args[at + 1], least: 1) is { } mb ? new SearchBound(mb * 1024L * 1024) : throw new UsageException($"--memory takes a size like 512m or 2g, not '{args[at + 1]}'");

    private static int Check(string[] argv)
    {
        var a = Args.Parse(argv, ["--out", "--variant", "--memory"], "--variants");
        if (a.Positional.Count != 1) throw new UsageException("check takes one model file");
        if (a.Has("--variants") && a.Has("--variant")) throw new UsageException("check takes --variant NAME (that one, as a model) or --variants (all, each against its expect), not both");
        var model = LoadModel(a.Positional[0], a["--variant"]);
        _status = ProgramStatus.Begin($"checking {model.Name}");
        var check = Explore(model);
        var (space, data) = (check.Space, check.Data);
        var outDir = a["--out"] ?? DefaultOut(a.Positional[0], model);
        Directory.CreateDirectory(outDir);
        var name = TlaExport.ModuleName(model);
        var written = TlaExport.Files(model).ToList();
        written.Insert(2, (name + ".mmd", MermaidExport.Render(model, space)));
        foreach (var (file, text) in written) File.WriteAllText(Path.Combine(outDir, file), text);
        var files = written.Select(f => Path.Combine(outDir, f.Name)).ToList();
        var (t, p, r) = Coverage.Targets(space);
        var pt = Coverage.ParamTargets(model);
        var (warnings, violations, truncated) = (check.Warnings(), check.Violations, check.Truncated);
        var o = Out;
        o.WriteLine($"model {model.Name}: {model.Machines.Count} machines, {model.Instances.Count} instances, {model.Actions.Count()} actions, {model.Invariants.Count} invariants{(model.Eventually.Count > 0 ? $", {model.Eventually.Count} eventually" : "")}, {model.DataSlots.Count} data fields");
        SayKind(model, NothingRan);
        if (model.Levels.Count > 0) o.WriteLine($"levels it has to run at: {string.Join(", ", model.Levels)}");
        o.WriteLine($"explored {space.States.Count} reachable states, {space.Edges.Count} steps{(space.Truncated ? " (truncated at the state limit)" : "")}");
        if (data != null)
            o.WriteLine($"explored {data.States.Count} reachable states with data, {data.Steps} steps, {data.OutOfBound} past a field's bound{(data.Truncated ? " (truncated at the state limit)" : "")}");
        if (model.Decides)
        {
            var unread = model.DataSlots.Where((_, i) => !model.IsFact(i)).Select(s => $"{s.Field.Machine}.{s.Field.Name}").Distinct().ToList();
            o.WriteLine($"  a state holds the fields a guard or rule reads{(unread.Count > 0 ? $"; nothing reads {string.Join(", ", unread)}, which only a run compares" : "")}{(space.OutOfBound > 0 ? $"; {space.OutOfBound} states past a field's bound" : "")}");
        }
        if (ModelCheck.Assumed(model) is { } assumed) o.WriteLine($"assumed for {assumed}");
        o.WriteLine($"coverage targets: {t.Count} transitions, {p.Count} transition pairs, {r.Count} refusal probes{(pt.Count > 0 ? $", {pt.Count} parameter values" : "")}");
        var browser = BrowserSteps.Declares(model) ? (Steps: Coverage.BrowserTargets(space), States: BrowserSteps.SilentStates(model), Actions: BrowserSteps.SilentActions(model)) : default;
        if (browser.Steps != null)
        {
            o.WriteLine($"browser steps: {browser.Steps.Count}");
            if (browser.States.Count > 0) o.WriteLine($"  states that do not say what they support (supports, unsupported): {string.Join(", ", browser.States)}");
            if (browser.Actions.Count > 0) o.WriteLine($"  actions that do not say whether they send something (sends=): {string.Join(", ", browser.Actions)}");
        }
        foreach (var w in warnings) o.WriteLine($"warning: {w}");
        foreach (var v in violations)
        {
            o.WriteLine($"VIOLATION {v.Kind} {v.Rule}{(v.Instance == null ? "" : $" for {v.Instance}")} in {v.State}");
            WritePath(o, v);
        }
        o.WriteLine($"wrote {outDir}/{name}.tla, .cfg, .mmd{string.Concat(written.Skip(3).Select(f => $", {f.Name}"))}");
        var variants = a.Has("--variants") ? CheckVariants(a.Positional[0], model, o) : (Ok: true, Json: (JsonArray?)null);
        var exit = check.Ok && variants.Ok ? ExitPass : ExitFailures;
        if (_json)
        {
            var report = new JsonObject
            {
                ["schema"] = "statewalk.check/1",
                ["ok"] = exit == ExitPass,
                ["exitCode"] = exit,
                ["model"] = model.Name,
                ["kind"] = model.KindName,
                ["counts"] = new JsonObject
                {
                    ["machines"] = model.Machines.Count,
                    ["instances"] = model.Instances.Count,
                    ["actions"] = model.Actions.Count(),
                    ["invariants"] = model.Invariants.Count,
                    ["dataFields"] = model.DataSlots.Count,
                },
                ["states"] = space.States.Count,
                ["steps"] = space.Edges.Count,
                ["truncated"] = truncated,
                ["data"] = data == null ? null : new JsonObject
                {
                    ["states"] = data.States.Count,
                    ["steps"] = data.Steps,
                    ["outOfBound"] = data.OutOfBound,
                    ["truncated"] = data.Truncated,
                },
                ["targets"] = new JsonObject { ["transitions"] = t.Count, ["pairs"] = p.Count, ["refusals"] = r.Count, ["params"] = pt.Count },
                ["warnings"] = Strings(warnings),
                ["violations"] = ViolationsJson(violations),
                ["files"] = Strings(files),
            };
            // Only where it was asked for: the report of a plain check stays as it was.
            if (variants.Json != null) report["variants"] = variants.Json;
            if (browser.Steps != null) report["browser"] = new JsonObject { ["steps"] = Strings(browser.Steps), ["silentStates"] = Strings(browser.States), ["silentActions"] = Strings(browser.Actions) };
            if (model.Levels.Count > 0) report["levels"] = Strings(model.Levels);
            if (model.InTheEnd.Any()) report["assumed"] = AssumedJson(model);
            Emit(report);
        }
        _status.Done(violations.Count > 0 ? $"{model.Name}: violation found: {violations[0].Rule}"
            : truncated ? $"{model.Name}: the state limit was reached, no violation up to there"
            : !variants.Ok ? $"{model.Name}: a variant does not break the rule it must"
            : string.Create(CultureInfo.InvariantCulture, $"{model.Name}: {space.States.Count:N0} states, no violation"));
        return exit;
    }

    private static async Task<int> TlcAsync(string[] argv, StopSignal stop)
    {
        var a = Args.Parse(argv, ["--out", "--image", "--variant", "--memory"]);
        if (a.Positional.Count != 1) throw new UsageException("tlc takes one model file");
        var model = LoadModel(a.Positional[0], a["--variant"]);
        var outDir = a["--out"] ?? DefaultOut(a.Positional[0], model);
        var memoryMb = a["--memory"] is not { } size ? TlcRunner.DefaultMemoryMb
            : TlcRunner.MemoryMb(size) ?? throw new UsageException($"--memory takes a size like 1536m or 2g, at least {TlcRunner.LeastMemoryMb}m, not '{size}'");
        TlcResult result;
        _status = ProgramStatus.Begin($"TLC checks {model.Name}");
        try
        {
            result = await TlcRunner.RunAsync(model, outDir, a["--image"] ?? TlcRunner.DefaultImage, Console.Error, stop.Token, memoryMb);
            stop.Over();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or HttpRequestException or InvalidOperationException or IOException)
        {
            throw new FaultException($"TLC could not run: {e.Message}");
        }
        Out.Write(TlcRunner.Report(result));
        SayKind(model, NothingRan);
        if (ModelCheck.Assumed(model) is { } assumed) Out.WriteLine($"assumed for {assumed}");
        var bounded = model.Eventually.Where(e => e.Within != null).Select(e => e.Name).ToList();
        if (bounded.Count > 0) Out.WriteLine($"not in the TLA+ module, checked by 'statewalk check' alone: eventually {string.Join(", ", bounded)} (with within=)");
        var output = Path.Combine(outDir, "tlc.out");
        Out.WriteLine($"TLC output: {output}");
        var exit = result.Findings.Count > 0 ? ExitFailures : result.Completed && result.NotJudged.Count == 0 ? ExitPass : ExitFault;
        if (_json)
            Emit(new JsonObject
            {
                ["schema"] = "statewalk.tlc/1",
                ["ok"] = exit == ExitPass,
                ["exitCode"] = exit,
                ["model"] = model.Name,
                ["kind"] = model.KindName,
                ["completed"] = result.Completed,
                ["tlcExitCode"] = result.ExitCode,
                ["statesGenerated"] = result.StatesGenerated,
                ["distinctStates"] = result.DistinctStates,
                ["notJudged"] = Strings(result.NotJudged),
                ["findings"] = new JsonArray(result.Findings.Select(f => (JsonNode?)new JsonObject
                {
                    ["kind"] = f.Kind,
                    ["rule"] = f.Rule,
                    ["backTo"] = f.BackTo,
                    ["trace"] = new JsonArray(f.Trace.Select(s => (JsonNode?)new JsonObject
                    {
                        ["number"] = s.Number,
                        ["action"] = s.Action,
                        ["values"] = new JsonObject(s.Values.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))),
                    }).ToArray()),
                }).ToArray()),
                ["output"] = output,
            });
        if (exit == ExitFault) _status.Failed(result.OutOfMemory ? $"{model.Name}: TLC ran out of memory" : $"{model.Name}: TLC did not complete");
        else _status.Done(result.Findings.Count > 0 ? $"{model.Name}: violation found: {result.Findings[0].Rule}" : $"{model.Name}: TLC found no violation");
        return exit;
    }

    private static async Task<int> SpacesAsync(string[] argv, StopSignal stop)
    {
        var a = Args.Parse(argv, ["--space", "--seed", "--walk", "--requests", "--minutes", "--driver", "--out", "--deadline", "--image", "--memory"], "--estimate");
        if (a.Positional.Count != 1) throw new UsageException("spaces takes one spaces file");
        if (!File.Exists(a.Positional[0])) throw new UsageException($"no spaces file '{a.Positional[0]}'");
        var only = a["--space"];
        if (only == null && new[] { "--seed", "--walk", "--requests", "--minutes", "--driver" }.FirstOrDefault(a.Has) is { } ofOne) throw new UsageException($"{ofOne} belongs to one space: --space NAME");
        var file = SpaceFile.Load(a.Positional[0]);
        if (only != null && file.Space(only) == null) throw new UsageException($"{a.Positional[0]} has no space '{only}' (it has {string.Join(", ", file.Spaces.Select(s => s.Name))})");
        ulong? seed = a["--seed"] is not { } given ? null : ulong.TryParse(given, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : throw new UsageException("--seed takes a whole number");
        var overrides = only == null ? null : new SpaceOverrides(seed, a.Has("--requests") ? Number(a, "--requests", 1, 1) : null, Minutes(a), a.Has("--walk") ? Number(a, "--walk", 1, 1) : null, a["--driver"]);
        var deadline = Deadline(a);
        var outDir = a["--out"] ?? OutUnder(a.Positional[0], Path.GetFileNameWithoutExtension(a.Positional[0]));
        _status = ProgramStatus.Begin("judging the spaces");
        var judge = new SpaceJudge(file, outDir, command => ProcessDriver.Start(command, deadline, Console.Error, stop: stop.Token), m => _status.Working(m), a["--image"] ?? ApalacheRunner.DefaultImage, Out.WriteLine);
        var result = await judge.JudgeAsync(only, a.Has("--estimate"), overrides, stop.Token);
        stop.Over();
        var exit = result.Ok || a.Has("--estimate") ? ExitPass : result.Spaces.Any(s => s.Problems.Count > 0) || result.Rules.Any(r => !r.Ok && result.Spaces.All(s => s.Fault == null || s.Def.Name != r.Rule.Home)) ? ExitFailures : ExitFault;
        if (!a.Has("--estimate")) Out.WriteLine();
        SpaceReport.Write(Out, result, a.Has("--estimate"));
        if (_json) Emit(SpaceReport.ToJson(result, a.Has("--estimate"), exit));
        // As for a run: what does not hold is a result, and a driver or a proof that could not do its part is none.
        if (exit == ExitFault) _status.Failed($"{result.Spaces.First(s => s.Fault != null).Def.Name}: nothing is known");
        else _status.Done($"{result.Spaces.Count(s => s.Ok)} of {result.Spaces.Count} spaces hold, {result.Rules.Count(r => r.Ok)} of {result.Rules.Count} rules");
        return exit;
    }

    private static int Gen(string[] argv)
    {
        var a = Args.Parse(argv, ["--out", "--variant", "--binders", "--binder", "--combinations", "--seed", "--memory"], "--browser-pairs");
        if (a.Positional.Count != 1 || a["--out"] == null) throw new UsageException("gen takes one model file and --out DIR");
        if ((a.Has("--binders") || a.Has("--binder")) && a.Has("--browser-pairs"))
            throw new UsageException("--browser-pairs is for a gen without --binders: a binder gets what is placed there, each browser step once");
        if ((a.Has("--binders") || a.Has("--binder")) && (a.Has("--combinations") || a.Has("--seed")))
            throw new UsageException("--combinations and --seed are for a gen without --binders: a binder gets what is placed there, and no combinations");
        var combinations = Number(a, "--combinations", 1, Generator.DefaultCombinations);
        var seed = Number(a, "--seed", 0, Generator.DefaultSeed);
        var model = LoadModel(a.Positional[0], a["--variant"]);
        if (a.Has("--browser-pairs") && !model.BrowserSteps.Any()) throw new UsageException($"--browser-pairs: model '{model.Name}' declares no browser step (supports in a state, sends=#true on an action)");
        Directory.CreateDirectory(a["--out"]!);
        var written = new JsonArray();
        foreach (var g in PlacementsFor(a, model) is { } at ? [.. at.Select(p => Generator.ForBinder(p.Placement, p.Binder))] : Generator.Generate(model, combinations, seed, a.Has("--browser-pairs")))
        {
            var path = Path.Combine(a["--out"]!, g.FileName);
            File.WriteAllText(path, g.Text);
            Out.WriteLine($"wrote {path}: {g.Scenarios} scenarios");
            var file = new JsonObject { ["path"] = path, ["scenarios"] = g.Scenarios };
            written.Add(file);
            if (g.NotCombined is not { } not) continue;
            Out.WriteLine($"  every two values of an action's parameters together at least once{(not.PairsNotReached == 0 ? "" : $", but for {not.PairsNotReached} pairs of values that --combinations {combinations} did not reach")}; {not.LeftOut} more combinations are left out");
            if (not.AllowedNowhere > 0) Out.WriteLine($"  {not.AllowedNowhere} combinations are allowed in no state the model reaches, and are not tried");
            (file["combinations"], file["seed"]) = (combinations, seed);
            // As many digits as it takes: with many parameters there are more than any integer type holds.
            (file["combinationsLeftOut"], file["combinationsAllowedNowhere"]) = (JsonNode.Parse(not.LeftOut.ToString(CultureInfo.InvariantCulture)), JsonNode.Parse(not.AllowedNowhere.ToString(CultureInfo.InvariantCulture)));
            file["pairsNotReached"] = not.PairsNotReached;
        }
        SayKind(model, NothingRan);
        if (_json) Emit(new JsonObject { ["schema"] = "statewalk.gen/1", ["ok"] = true, ["exitCode"] = ExitPass, ["model"] = model.Name, ["kind"] = model.KindName, ["files"] = written });
        return ExitPass;
    }

    private static int Plan(string[] argv)
    {
        var a = Args.Parse(argv, ["--out", "--variant", "--memory"]);
        if (a.Positional.Count == 0 || a["--out"] is not { } path) throw new UsageException("plan takes one model file, the scenarios to plan (default: what gen writes) and --out FILE");
        var model = LoadModel(a.Positional[0], a["--variant"]);
        var generated = a.Positional.Count == 1;
        var made = generated ? Generator.Generate(model) : [];
        List<ScenarioFile> files = generated
            ? [.. made.Select(g => ScenarioParser.Parse(g.Text, g.FileName))]
            : [.. Files([.. a.Positional.Skip(1)], "*.feature", "scenario").Select(ScenarioParser.Load)];
        var problems = files.SelectMany(f => f.Scenarios).SelectMany(s => ScenarioParser.Validate(model, s)).ToList();
        if (problems.Count > 0) throw new ScenarioException(problems);
        var plan = new PlayerPlan(model, joined: generated).Write(files, made.Select(g => g.NotCombined).FirstOrDefault(n => n != null));
        File.WriteAllText(path, plan.ToJsonString());
        var (scenarios, notChecked) = (plan["scenarios"]!.AsArray(), plan["notChecked"]!.AsArray());
        var fresh = scenarios.Count(s => s!["join"] == null);
        Out.WriteLine($"wrote {path}: {scenarios.Count} scenarios, in {fresh} walk{(fresh == 1 ? "" : "s")} when each goes on from the one before");
        foreach (var n in notChecked) Out.WriteLine($"  not checked: {n!["what"]}: {n["why"]}");
        SayKind(model, NothingRan);
        if (_json)
            Emit(new JsonObject
            {
                ["schema"] = "statewalk.planned/1", ["ok"] = true, ["exitCode"] = ExitPass, ["model"] = model.Name, ["kind"] = model.KindName, ["path"] = path,
                ["scenarios"] = scenarios.Count, ["walks"] = fresh, ["notChecked"] = notChecked.DeepClone(),
            });
        return ExitPass;
    }

    /// <summary>The binder that --binders and --binder name, placed in its file; without --binder the one at each level the model names. Null when neither is given.</summary>
    private static IReadOnlyList<(Placement Placement, BinderSpace Binder)>? PlacementsFor(Args a, Model.Model model)
    {
        if (!a.Has("--binders") && !a.Has("--binder")) return null;
        if (a["--binders"] is not { } path || !a.Has("--binder") && model.Levels.Count == 0) throw new UsageException("--binder NAME and --binders FILE go together (only a model that names its levels runs as all of them)");
        var file = LoadBinders(path, model);
        var of = new ModelObligations(model);
        return [.. (a["--binder"] is { } name ? [Named(file, name, path)] : file.Levels.Select(l => l.Binder)).Select(b => Placed(of, file.GroupOf(b), b.Name))];
    }

    /// <summary>Where the binder's obligations are, once it is known that no step of its flow lacks something another has to give.</summary>
    private static (Placement Placement, BinderSpace Binder) Placed(ModelObligations of, BinderFile group, string name)
    {
        var placement = new Placement(of, group);
        var at = placement.Binder(name);
        return Handed.Lacks(at) is { Count: > 0 } lacks ? throw new ModelException(lacks) : (placement, at);
    }

    private static BinderDef Named(BinderFile file, string name, string path) =>
        file.Binders.FirstOrDefault(b => b.Name == name)
        ?? throw new UsageException($"{path} has no binder '{name}' (it has {string.Join(", ", file.Binders.Select(b => b.Name))})");

    private static BinderFile LoadBinders(string path, Model.Model model)
    {
        if (!File.Exists(path)) throw new UsageException($"no binders file '{path}'");
        return BinderFile.Load(path, model);
    }

    private static int Place(string[] argv)
    {
        var a = Args.Parse(argv, ["--binders", "--variant", "--memory"]);
        if (a.Positional.Count < 1 || a["--binders"] is not { } path) throw new UsageException("place takes a model, --binders FILE and any coverage files of binder runs");
        var (model, digest) = LoadWithDigest(a.Positional[0], a["--variant"]);
        var file = LoadBinders(path, model);
        var of = new ModelObligations(model);
        var placements = file.Groups.Select(g => new Placement(of, g)).ToList();
        var spaces = placements.SelectMany(p => p.Binders).ToList();
        var evidence = new Dictionary<string, Evidence>(StringComparer.Ordinal);
        var warnings = new List<string>();
        foreach (var p in a.Positional.Skip(1))
        {
            var folder = Directory.Exists(p);
            if (!folder && !File.Exists(p)) throw new UsageException($"no coverage file or directory '{p}'");
            foreach (var f in folder ? Directory.GetFiles(p, "*.json").Order(StringComparer.Ordinal).ToArray() : [p])
            {
                var shown = Evidence.ReadAll(File.ReadAllText(f));
                if (shown.Count == 0)
                {
                    if (!folder) throw new UsageException($"'{f}' is not the coverage of a binder's run (run --binder NAME --coverage FILE)");
                    warnings.Add($"{f} is not the coverage of a binder's run: left out");
                }
                foreach (var e in shown)
                {
                    if (e.Digest != digest) warnings.Add($"{f} is from another version of the model: left out");
                    else if (spaces.All(b => b.Binder.Name != e.Binder)) warnings.Add($"{f} is of binder '{e.Binder}', which {path} does not have: left out");
                    else if (file.DigestOf(spaces.First(b => b.Binder.Name == e.Binder).Binder) != e.BinderDigest) warnings.Add($"{f} is of binder '{e.Binder}' as it was declared before {path} changed: left out");
                    else if (evidence.TryGetValue(e.Binder, out var before)) before.Add(e);
                    else evidence[e.Binder] = e;
                }
            }
        }
        warnings.AddRange(spaces.SelectMany(Handed.Lacks));
        if (file.Rows.Count > 0) warnings.AddRange(evidence.Values.SelectMany(e => e.BesideTheModel(placements)));
        warnings.AddRange(placements.SelectMany(p => p.IdleRules).Select(r => $"{r} decides nothing: no obligation is like that, or an earlier rule takes it"));
        warnings.AddRange(file.BesideTheLevels.Select(b => $"binder '{b.Name}' is at no level the model names: nothing asks for it"));
        var levels = placements.Where(p => p.Level != null).Select(p => LevelReport.Of(p, evidence.GetValueOrDefault(p.Binders[0].Binder.Name))).ToList();
        var truncated = placements.Any(p => p.Truncated);
        if (truncated) warnings.Add("the exploration stopped at the state limit: what lies past it is not listed");
        // A configuration answers for itself: what it cannot reach is not another's to check.
        var rows = placements.SelectMany(p => PlaceReport.Rows(p, evidence).Select(r => r.Binder == null && p.Binders is [{ Binder: { IsConfiguration: true } alone }] ? r with { Binder = alone.Name } : r)).ToList();
        var obligations = placements.Sum(p => p.Obligations.Count);
        var o = Out;
        // A level is named as the model names it, whatever its binder is called.
        string Who(string binder) => levels.FirstOrDefault(l => l.Binder == binder)?.Level ?? binder;
        var wide = Math.Max("binder".Length, spaces.Max(b => Who(b.Binder.Name).Length));
        o.WriteLine($"{"status",-12}  {(levels.Count > 0 ? "level" : "binder").PadRight(wide)}  {"kind",-10}  obligation");
        foreach (var r in rows)
            o.WriteLine($"{r.Status,-12}  {(r.Binder is { } at ? Who(at) : "-").PadRight(wide)}  {r.Kind,-10}  {r.What}{(r.Note == null ? "" : $"  ({r.Note})")}");
        o.WriteLine();
        int Count(string status, bool wiring) => rows.Count(r => r.Status == status && r.Wiring == wiring);
        o.WriteLine($"model {model.Name}: {obligations} obligations: {Count(PlaceReport.Checked, false)} checked, {Count(PlaceReport.NotChecked, false)} not checked, {Count(PlaceReport.NotBindable, false)} not bindable");
        SayKind(model, "an obligation counts as checked only where a run with the application's driver checked it");
        LevelReport.WriteAll(o, levels);
        foreach (var b in spaces.Where(_ => levels.Count == 0))
        {
            var here = rows.Where(r => r.Binder == b.Binder.Name).ToList();
            var wiring = here.Where(r => r.Wiring).ToList();
            o.WriteLine($"  {b.Binder.Name.PadRight(wide)}  {here.Count(r => !r.Wiring && r.Status == PlaceReport.Checked)}/{here.Count(r => !r.Wiring)} checked" +
                        (wiring.Count > 0 ? $", wiring {wiring.Count(r => r.Status == PlaceReport.Checked)}/{wiring.Count}" : ""));
        }
        foreach (var w in warnings) o.WriteLine($"warning: {w}");
        var exit = truncated || levels.Any(l => l.Outcome != LevelReport.Passed) ? ExitFailures : ExitPass;
        if (_json)
        {
            var report = new JsonObject
            {
                ["schema"] = "statewalk.place/1",
                ["ok"] = exit == ExitPass,
                ["exitCode"] = exit,
                ["model"] = model.Name,
                ["kind"] = model.KindName,
                ["modelDigest"] = digest,
                ["binders"] = Strings(spaces.Select(b => b.Binder.Name)),
                ["counts"] = new JsonObject
                {
                    ["obligations"] = obligations,
                    ["checked"] = Count(PlaceReport.Checked, false),
                    ["notChecked"] = Count(PlaceReport.NotChecked, false),
                    ["notBindable"] = Count(PlaceReport.NotBindable, false),
                },
                ["rows"] = new JsonArray(rows.Select(r => (JsonNode?)new JsonObject
                {
                    ["status"] = r.Status.Replace(' ', '_'),
                    ["binder"] = r.Binder,
                    ["kind"] = r.Kind,
                    ["obligation"] = r.What,
                    ["note"] = r.Note,
                }).ToArray()),
                ["warnings"] = Strings(warnings),
            };
            if (levels.Count > 0) AddLevels(report, levels);
            Emit(report);
        }
        return exit;
    }

    private static void AddLevels(JsonObject report, IReadOnlyList<LevelReport> levels)
    {
        report["firstFailedLevel"] = LevelReport.FirstFailed(levels)?.Level;
        report["levels"] = new JsonArray(levels.Select(l => (JsonNode?)l.ToJson()).ToArray());
    }

    private static int Explain(string[] argv)
    {
        var a = Args.Parse(argv, ["--variant", "--unseen", "--limit", "--memory"]);
        if (a.Positional.Count < 2) throw new UsageException("explain takes a model and the traces (files, or folders of *.jsonl)");
        var model = LoadModel(a.Positional[0], a["--variant"]);
        if (model.Decides) throw new UsageException($"explain does not read a model whose guards or cases read data yet ({model.Name})");
        var unseen = Number(a, "--unseen", 0, Explainer.DefaultUnseen);
        var limit = Number(a, "--limit", 1, Explainer.DefaultLimit);
        var problems = new List<string>();
        var traces = new List<Trace>();
        foreach (var f in Files([.. a.Positional.Skip(1)], "*.jsonl", "trace"))
        {
            try { traces.AddRange(TraceFile.Read(model, f)); }
            catch (TraceException e) { problems.AddRange(e.Problems); }
        }
        if (problems.Count > 0) throw new TraceException(problems);

        var explainer = new Explainer(model, unseen, limit);
        var o = Out;
        var results = new List<TraceResult>();
        foreach (var t in traces)
        {
            var r = explainer.Explain(t);
            results.Add(r);
            var steps = r.Groups.Sum(g => g.Unseen);
            o.WriteLine($"{r.Outcome,-13}  {t.Name}  ({t.Events.Count} events{(steps > 0 ? $", {steps} unseen steps" : "")}{(r.Groups.Count > 1 ? $", in {r.Groups.Count} groups" : "")})");
            if (r.Unfit != null) o.WriteLine($"  {r.Unfit}");
            foreach (var b in r.Broken) o.WriteLine($"  line {b.Line} breaks {b.Rule}: {b.Seen}");
            foreach (var g in r.Groups.Where(g => !g.Explained))
            {
                if (g.Ids.Count > 0) o.WriteLine($"  ids {string.Join(", ", g.Ids)}:");
                o.WriteLine(g.GaveUp ? $"  gave up (--limit {limit}): there may be an explanation; the longest part found:" : "  the longest part the model has:");
                foreach (var s in g.Path) o.WriteLine($"    {(s.Line is { } line ? $"line {line}" : "unseen"),-9} {s.Text}");
                if (g.Path.Count == 0) o.WriteLine("    (nothing)");
                o.WriteLine("  and then none of:");
                foreach (var n in g.Next) o.WriteLine($"    {$"line {n.Line}",-9} {n.Text}: {n.Why}");
            }
            if (r.NotJudged.Count > 0) o.WriteLine($"  rules not judged: {string.Join(", ", r.NotJudged)}");
        }
        int Count(string outcome) => results.Count(r => r.Outcome == outcome);
        o.WriteLine();
        o.WriteLine($"model {model.Name}: {results.Count} traces: {Count(TraceResult.IsExplained)} explained, {Count(TraceResult.IsBroken)} broken, {Count(TraceResult.IsNotExplained)} not explained, {Count(TraceResult.IsNotJudged)} not judged, " +
                    $"{Count(TraceResult.IsEmpty)} empty (up to {unseen} unseen steps in a row)");
        SayKind(model, "judged by what the traces say the application did");
        var exit = Count(TraceResult.IsBroken) > 0 ? ExitFailures : ExitPass;
        if (_json)
            Emit(new JsonObject
            {
                ["schema"] = "statewalk.explain/1",
                ["ok"] = exit == ExitPass,
                ["exitCode"] = exit,
                ["model"] = model.Name,
                ["kind"] = model.KindName,
                ["unseen"] = unseen,
                ["limit"] = limit,
                ["counts"] = new JsonObject
                {
                    ["traces"] = results.Count,
                    ["explained"] = Count(TraceResult.IsExplained),
                    ["broken"] = Count(TraceResult.IsBroken),
                    ["notExplained"] = Count(TraceResult.IsNotExplained),
                    ["notJudged"] = Count(TraceResult.IsNotJudged),
                    ["empty"] = Count(TraceResult.IsEmpty),
                },
                ["traces"] = new JsonArray(results.Select(r => (JsonNode?)new JsonObject
                {
                    ["name"] = r.Trace.Name,
                    ["outcome"] = r.Outcome.Replace(' ', '_'),
                    ["reason"] = r.Unfit,
                    ["events"] = r.Trace.Events.Count,
                    ["broken"] = new JsonArray(r.Broken.Select(b => (JsonNode?)new JsonObject { ["rule"] = b.Rule, ["line"] = b.Line, ["seen"] = b.Seen }).ToArray()),
                    ["notJudged"] = Strings(r.NotJudged),
                    ["groups"] = new JsonArray(r.Groups.Select(g => (JsonNode?)new JsonObject
                    {
                        ["ids"] = Strings(g.Ids),
                        ["explained"] = g.Explained,
                        ["gaveUp"] = g.GaveUp,
                        ["path"] = new JsonArray(g.Path.Select(s => (JsonNode?)new JsonObject { ["line"] = s.Line, ["step"] = s.Text }).ToArray()),
                        ["next"] = new JsonArray(g.Next.Select(n => (JsonNode?)new JsonObject { ["line"] = n.Line, ["event"] = n.Text, ["why"] = n.Why }).ToArray()),
                    }).ToArray()),
                }).ToArray()),
            });
        return exit;
    }

    /// <summary>Reports how large drivers are, and why. That is no verdict: whatever it finds, the exit code is 0.</summary>
    private static int TestabilityCmd(string[] argv)
    {
        var a = Args.Parse(argv, ["--threshold"]);
        if (a.Positional.Count == 0) throw new UsageException("testability takes the source files of drivers, or folders of them");
        var threshold = DriverReport.DefaultThreshold;
        if (a["--threshold"] is { } n && !int.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out threshold))
            throw new UsageException("--threshold takes a whole number of lines");
        var report = ReadDrivers(a.Positional, threshold);
        if (_json)
        {
            var json = report.ToJson();
            json.Insert(0, "schema", "statewalk.testability/1");
            json.Insert(1, "ok", true);
            json.Insert(2, "exitCode", ExitPass);
            Emit(json);
        }
        else report.Write(Console.Out);
        return ExitPass;
    }

    private static DriverReport ReadDrivers(IReadOnlyList<string> paths, int threshold = DriverReport.DefaultThreshold)
    {
        if (paths.FirstOrDefault(p => !File.Exists(p) && !Directory.Exists(p)) is { } missing) throw new UsageException($"no driver source file or folder '{missing}'");
        var report = DriverReport.Read(paths, threshold);
        return report.Drivers.Count > 0 ? report : throw new UsageException($"no driver found in {string.Join(", ", paths)}: a driver has a perform and an observe");
    }

    private static int ContractCmd(string[] argv)
    {
        var a = Args.Parse(argv, ["--variant"]);
        if (a.Positional.Count != 1) throw new UsageException("contract takes one model file");
        var model = LoadModel(a.Positional[0], a["--variant"]);
        if (_json) Emit(ContractView.Json(model));
        else Console.Write(ContractView.Text(model));
        return ExitPass;
    }

    /// <summary>A pass of a run: the model as its row has it, narrowed to the binder's part, and the scenarios it runs.</summary>
    private sealed record Round(Pass Pass, Model.Model Model, IReadOnlyList<Scenario> Scenarios, (Placement Placement, BinderSpace Binder)? At)
    {
        public Coverage Seen { get; } = new();
    }

    /// <summary>All that one driver, or one binder of a file, is to run. Nothing has started yet, and every scenario fits the model.</summary>
    private sealed record PlannedRun(Model.Model Model, string Digest, (Placement Placement, BinderSpace Binder)? Placed, IReadOnlyList<Round> Rounds, long PassesLeftOut, IReadOnlyList<string> LeftOut)
    {
        public BinderDef? Binder => Placed?.Binder.Binder;

        /// <summary>What its coverage is measured against. Searched for with the plan, so that a model that is too large for its memory bound ends before a driver starts.</summary>
        public StateSpace Space { get; } = Placed?.Binder.Space ?? StateSpace.Explore(Model);

        /// <summary>The level it is a run of, when the model names levels.</summary>
        public string? Level => Placed?.Placement.Level;

        /// <summary>Somebody named the scenarios, so they may be fewer than the binder has to show.</summary>
        public bool Partial { get; init; }
    }

    /// <summary>How a run is done, whichever binder it is of.</summary>
    private sealed record RunSettings(string? Command, string? Adapter, TimeSpan Deadline, int Jobs, bool Refusals, bool ConfirmRepro, int ShrinkLimit, RunBudget? Budget = null);

    /// <summary>What a run showed.</summary>
    private sealed record FinishedRun(PlannedRun Plan, string? Driver, string? Adapter, int Workers, IReadOnlyList<ScenarioResult> Results, Coverage Coverage, Evidence? Evidence)
    {
        /// <summary>The scenarios a spent budget kept from starting.</summary>
        public IReadOnlyList<string> NotRun { get; init; } = [];

        /// <summary>What went wrong when its drivers ended, after the last scenario.</summary>
        public IReadOnlyList<string> EndFaults { get; init; } = [];

        /// <summary>What ran at the level it is a run of, and what did not.</summary>
        public LevelReport? Level { get; } = Plan.Level == null ? null
            : (Results.FirstOrDefault(r => r.Outcome == Outcome.Failed) ?? Results.FirstOrDefault(r => r.Outcome == Outcome.Error)) is { } bad
                ? LevelReport.Of(Plan.Placed!.Value.Placement, Evidence, bad.Outcome == Outcome.Failed ? LevelReport.Failed : LevelReport.Error, bad.Failure?.Message)
                : LevelReport.Of(Plan.Placed!.Value.Placement, Evidence, partial: Plan.Partial);

        /// <summary>A level the model names and that was not run through has failed, though nothing disagreed there.</summary>
        public int Exit => WithEnds(ExitOf(Results) is var exit && exit == ExitPass && Level?.Outcome == LevelReport.Incomplete ? ExitFailures : exit, EndFaults);

        public JsonObject CoverageJson()
        {
            var c = Coverage.ToJson(Plan.Space);
            if (Evidence != null) c["binder"] = Evidence.ToJson();
            return c;
        }
    }

    /// <param name="files">The scenarios somebody named; null for what is placed at the binder.</param>
    private static PlannedRun PlanRun(Model.Model model, string digest, (Placement Placement, BinderSpace Binder)? placed, IReadOnlyList<ScenarioFile>? files)
    {
        var (passes, passesLeftOut) = placed is { } castFor ? Passes.Of(castFor.Placement.File) : ([Pass.Only], 0);
        // Every scenario is checked against the model before the driver starts: an invalid one is an input error (2).
        var problems = new List<string>();
        var leftOut = new List<string>();
        var rounds = passes.Select(pass =>
        {
            var on = pass.Of(model);
            var at = pass.Data == null || placed is not { } p ? placed : Placed(new ModelObligations(on), p.Placement.File, p.Binder.Binder.Name);
            var toRun = files ?? [];
            if (at is { } to && files == null)
            {
                var g = Generator.ForBinder(to.Placement, to.Binder);
                toRun = [ScenarioParser.Parse(g.Text, g.FileName)];
            }
            var those = toRun.SelectMany(f => f.Scenarios).ToList();
            problems.AddRange(those.SelectMany(s => ScenarioParser.Validate(on, s)).Select(x => pass.Data == null ? x : $"{x} (with row {pass.Row})"));
            if (at is not { } narrow) return new Round(pass, on, those, at);
            // From here on the model is the binder's: its actions are all there is to plan with and to probe.
            var split = those.ToLookup(narrow.Binder.Takes);
            leftOut.AddRange(split[false].Select(s => s.Name).Where(n => !leftOut.Contains(n)));
            return new Round(pass, narrow.Binder.Model, [.. split[true]], at);
        }).ToList();
        if (problems.Count > 0) throw new ScenarioException([.. problems.Distinct()]);
        return new PlannedRun(placed?.Binder.Model ?? model, digest, placed, rounds, passesLeftOut, leftOut) { Partial = files != null };
    }

    /// <summary>Starts the drivers of one planned run, runs its scenarios and ends the drivers.</summary>
    private static async Task<FinishedRun> ExecuteAsync(PlannedRun plan, RunSettings settings, StopSignal stop)
    {
        var (model, binder, rounds) = (plan.Model, plan.Binder, plan.Rounds);
        var adapter = binder?.Adapter ?? settings.Adapter;
        var total = rounds.Sum(r => r.Scenarios.Count);
        var o = Out;
        foreach (var name in plan.LeftOut) o.WriteLine($"not for binder {binder!.Name}: {name}");
        if (rounds.Count > 1) o.WriteLine($"{rounds.Count} passes over the casts and rows{(plan.PassesLeftOut == 0 ? ": each with each" : $": every value, and every two together, at least once; {plan.PassesLeftOut} more combinations are left out")}");
        // No more drivers than scenarios: a driver with nothing to run would only start and stop.
        var workers = Math.Clamp(rounds.Max(r => r.Scenarios.Count), 1, settings.Jobs);
        var options = new RunOptions { Refusals = settings.Refusals, ConfirmRepro = settings.ConfirmRepro, ShrinkLimit = settings.ShrinkLimit, Binder = binder };
        var coverage = new Coverage { Adapter = adapter };
        var results = new List<ScenarioResult>();
        var notRun = new List<string>();
        string? driverName;
        var drivers = new List<IDriver>();
        void Progress(int over) => _status.Working($"{model.Name}: {results.Count + over} of {total} scenarios", (results.Count + over) * 100 / Math.Max(1, total));
        // The level before this one had a status of its own.
        _status.Dispose();
        _status = ProgramStatus.Begin($"{model.Name}: starting the driver");
        try
        {
            for (var k = 0; k < workers; k++)
            {
                var number = workers == 1 ? "" : $" {k + 1}";
                IDriver Start(string command, string name) => ProcessDriver.Start(command, settings.Deadline, Console.Error, name: $"{name}{number}", stop: stop.Token);
                drivers.Add(binder is { IsConfiguration: true } or { HasBinds: true } ? binder.Start(model, Start) : Start(binder?.Driver ?? settings.Command!, "driver"));
            }
            var hello = await GreetAsync(drivers, model.Name, adapter, ct: stop.Token);
            Progress(0);
            driverName = hello.Driver;
            if (workers > 1) o.WriteLine($"{workers} drivers, one scenario each at a time; reported in scenario order");
            options = options.For(hello) with { Adapter = adapter };
            if (options.Ready == null && model.Actions.Any(x => x.Environment))
                o.WriteLine("the driver does not say which steps the product is about to take (capability 'ready'): one that the model does not have would go unseen");
            foreach (var r in rounds)
            {
                if (rounds.Count > 1) o.WriteLine($"pass: {r.Pass}{(r.Scenarios.Count == 0 ? ": no scenario runs with it, so nothing was checked" : "")}");
                var run = await new ScenarioScheduler(r.Model, options, o, Console.Error, Progress, settings.Budget).RunAsync(r.Scenarios, [.. drivers.Select(d => r.Pass.On(settings.Budget?.On(d) ?? d))], adapter, stop.Token);
                notRun.AddRange(run.NotRun);
                results.AddRange(rounds.Count == 1 ? run.Results : run.Results.Select(x => x with { Name = $"{x.Name} [{r.Pass}]" }));
                coverage.Add(run.Coverage);
                r.Seen.Add(run.Coverage);
            }
        }
        finally
        {
            await Task.WhenAll(drivers.Select(d => d.DisposeAsync().AsTask()));
        }
        // A stop that came with the last answer, too: what the drivers said then is no result.
        stop.Over();
        var evidence = binder == null ? null
            : rounds.Count == 1 ? Evidence.Of(binder, plan.Digest, coverage, plan.Placed!.Value.Placement.File.DigestOf(binder))
            : Evidence.Of(binder, plan.Digest, plan.Placed!.Value.Placement.File.DigestOf(binder), [.. rounds.Select(r => (r.Pass, r.At!.Value.Placement, r.At.Value.Binder, r.Seen))]);
        return new FinishedRun(plan, driverName, adapter, workers, results, coverage, evidence) { NotRun = notRun, EndFaults = EndFaultsOf(drivers) };
    }

    private static void WriteRun(TextWriter o, FinishedRun run)
    {
        var (model, binder, results) = (run.Plan.Model, run.Plan.Binder, run.Results);
        o.WriteLine();
        var notCheckedRefusals = results.SelectMany(r => r.NotChecked ?? []).Select(n => n.Split(':')[0]).Distinct().Count();
        int Count(Outcome x) => results.Count(r => r.Outcome == x);
        o.WriteLine($"{results.Count} scenarios: {Count(Outcome.Passed)} passed, {Count(Outcome.Failed)} failed, {Count(Outcome.Error)} errors, {Count(Outcome.NotChecked)} not checked" +
                    (notCheckedRefusals > 0 ? $"; {notCheckedRefusals} distinct expected refusals{(model.Actions.Any(x => x.RequiresWaits) ? " and waits" : "")} not checked" : ""));
        if (run.NotRun.Count > 0) o.WriteLine($"{run.NotRun.Count} more were not run, the budget was spent: {string.Join(", ", run.NotRun.Take(10))}{(run.NotRun.Count > 10 ? $" and {run.NotRun.Count - 10} more" : "")}");
        SayKind(model, "what passed says as much about the application as the driver runs of its real code");
        if (results.Sum(r => r.Disagreements.Count) is > 0 and var differ)
            o.WriteLine($"{differ} finding{(differ == 1 ? "" : "s")} ({Disagreement.Kind}) in {results.Count(r => r.Disagreements.Count > 0)} scenarios: what the product shows is not what it holds inside. No verdict changes by it.");
        WriteEnds(o, run.EndFaults);
        o.WriteLine(run.Coverage.Summary(run.Plan.Space));
        if (binder == null && model.Levels.Count > 0) o.WriteLine($"the model has to run at the levels {string.Join(", ", model.Levels)}, and this run counts for none of them: name their binders with --binders FILE");
        if (run.Evidence is not { } evidence) return;
        var placement = run.Plan.Placed!.Value.Placement;
        if (run.Level is { } level) level.Write(o);
        else
        {
            var here = PlaceReport.Rows(placement, new Dictionary<string, Evidence> { [binder!.Name] = evidence }).Where(r => r.Binder == binder.Name).ToList();
            o.WriteLine($"binder {binder.Name}: {here.Count(r => r.Status == PlaceReport.Checked)} of the {here.Count} obligations and wiring placed here checked");
            foreach (var r in here.Where(r => r.Status != PlaceReport.Checked)) o.WriteLine($"  {r.Status}: {r.Kind} {r.What} ({r.Note})");
        }
        if (placement.File.Rows.Count > 0) foreach (var x in evidence.BesideTheModel([placement])) o.WriteLine($"  {x}");
    }

    /// <summary>Runs one model at each of its levels, lowest first. A level whose driver does not start is an error there, and the others still run.</summary>
    private static async Task<int> RunLevelsAsync(Args a, IReadOnlyList<PlannedRun> plans, RunSettings settings, DriverReport? testability, StopSignal stop)
    {
        var o = Out;
        var model = plans[0].Placed!.Value.Placement.Model;
        var runs = new List<FinishedRun>();
        foreach (var plan in plans)
        {
            o.WriteLine($"{(runs.Count == 0 ? "" : "\n")}== level {plan.Level} (binder {plan.Binder!.Name}): {Level.Depth(plan.Level!)}");
            try
            {
                runs.Add(await ExecuteAsync(plan, settings, stop));
                WriteRun(o, runs[^1]);
            }
            catch (FaultException e) when (stop.Exit == null)
            {
                var fault = new ScenarioResult($"level {plan.Level}", $"binder-{plan.Binder.Name}.feature", Outcome.Error, new Failure("driver-fault", e.Message, null, [], [], [], null, []), [], TimeSpan.Zero);
                o.WriteLine(Reports.Text(fault));
                runs.Add(new FinishedRun(plan, null, plan.Binder.Adapter, 0, [fault], new Coverage(), null));
            }
        }
        var levels = runs.Select(r => r.Level!).ToList();
        o.WriteLine();
        LevelReport.WriteAll(o, levels);
        foreach (var b in plans[0].Placed!.Value.Placement.File.BesideTheLevels) o.WriteLine($"warning: binder '{b.Name}' is at no level the model names: nothing asks for it");
        if (testability != null)
        {
            o.WriteLine();
            testability.Write(o);
        }
        WriteJUnit(a, runs.Select(r => (r.Plan.Model, r.Plan.Binder, r.Plan.Level, r.Results)));
        if (a["--coverage"] is { } cov) File.WriteAllText(cov, Evidence.OfLevels(runs.Where(r => r.Evidence != null).Select(r => (r.Plan.Level!, r.CoverageJson()))).ToJsonString(Indented));
        var results = runs.SelectMany(r => r.Results).ToList();
        // As for scenarios: a disagreement outweighs a fault of the driver.
        var exits = runs.Select(r => r.Exit).ToList();
        var exit = exits.Contains(ExitFailures) ? ExitFailures : exits.Max();
        if (_json)
        {
            var report = RunJson(model, null, null, runs.Max(r => r.Workers), results, exit, [.. runs.SelectMany(r => r.EndFaults.Select(f => $"level {r.Plan.Level}: {f}"))]);
            report["scenarios"] = new JsonArray(runs.SelectMany(r => r.Results.Select(x =>
            {
                var s = ScenarioJson(x);
                s["level"] = r.Plan.Level;
                return (JsonNode?)s;
            })).ToArray());
            // Each level has its own.
            report["coverage"] = null;
            AddLevels(report, levels);
            foreach (var (r, l) in runs.Zip(report["levels"]!.AsArray()))
            {
                l!["driver"] = r.Driver;
                l["adapter"] = r.Adapter;
                l["leftOut"] = Strings(r.Plan.LeftOut);
                l["coverage"] = r.CoverageJson();
            }
            if (testability != null) report["testability"] = testability.ToJson();
            Emit(report);
        }
        if (LevelReport.FirstFailed(levels) is { } first) _status.Done($"{model.Name}: the product first differs at level {first.Level}");
        else Ended(model.Name, results, "scenarios", runs.Any(r => r.EndFaults.Count > 0));
        return exit;
    }

    private static async Task<int> RunAsync(string[] argv, StopSignal stop)
    {
        var a = Args.Parse(argv, ["--driver", "--adapter", "--junit", "--coverage", "--deadline", "--jobs", "--variant", "--binders", "--binder", "--driver-source", "--page", "--checkpoint", "--build", "--shrink-limit", "--requests", "--minutes", "--memory"], "--refusals", "--no-confirm", "--variants", "--save-checkpoint");
        if (a.Has("--page")) return await RunPageAsync(a, stop);
        if (new[] { "--checkpoint", "--save-checkpoint", "--build" }.FirstOrDefault(a.Has) is { } ofPage) throw new UsageException($"{ofPage} belongs to a run of one page: --page NAME");
        if (a.Has("--variants")) return await RunVariantsAsync(a, stop);
        var asBinder = a.Has("--binders") || a.Has("--binder");
        if (asBinder && (a.Has("--driver") || a.Has("--adapter"))) throw new UsageException("a binder names its own driver and adapter: --binder does not go with --driver or --adapter");
        if (a.Positional.Count < (asBinder ? 1 : 2) || !asBinder && a["--driver"] == null)
            throw new UsageException("run takes a model, one or more scenario files or directories, and --driver \"<command>\"; or a model, --binders FILE and --binder NAME (without it, a model runs at all its levels)");
        var (model, digest) = LoadWithDigest(a.Positional[0], a["--variant"]);
        var placed = PlacementsFor(a, model);
        var files = new List<string>();
        foreach (var p in a.Positional.Skip(1))
        {
            if (Directory.Exists(p)) files.AddRange(Directory.GetFiles(p, "*.feature").Order(StringComparer.Ordinal));
            else if (File.Exists(p)) files.Add(p);
            else throw new UsageException($"no scenario file or directory '{p}'");
        }
        IReadOnlyList<ScenarioFile>? named = a.Positional.Count == 1 ? null : [.. files.Select(ScenarioParser.Load)];
        List<PlannedRun> plans = placed == null ? [PlanRun(model, digest, null, named)] : [.. placed.Select(p => PlanRun(model, digest, p, named))];
        var deadline = Deadline(a);
        if (!int.TryParse(a["--jobs"] ?? "1", NumberStyles.None, CultureInfo.InvariantCulture, out var jobs) || jobs is < 1 or > ScenarioScheduler.MaxJobs)
            throw new UsageException($"--jobs takes a whole number of drivers from 1 to {ScenarioScheduler.MaxJobs}");
        // Read before the driver starts, so that a wrong path is told at once.
        var testability = a.Has("--driver-source") ? ReadDrivers(a.All("--driver-source")) : null;
        if (asBinder && (a.Has("--requests") || a.Has("--minutes"))) throw new UsageException("a budget (--requests, --minutes) goes with --driver: a binder's run has to go through all it is asked for");
        var budget = a.Has("--requests") || a.Has("--minutes") ? new RunBudget(a.Has("--requests") ? Number(a, "--requests", 1, 1) : null, Minutes(a)) : null;
        var settings = new RunSettings(a["--driver"], a["--adapter"], deadline, jobs, a.Has("--refusals"), !a.Has("--no-confirm"), ShrinkLimit(a), budget);
        if (asBinder && !a.Has("--binder")) return await RunLevelsAsync(a, plans, settings, testability, stop);
        var plan = plans[0];
        var run = await ExecuteAsync(plan, settings, stop);
        var o = Out;
        WriteRun(o, run);
        if (testability != null)
        {
            o.WriteLine();
            testability.Write(o);
        }
        WriteJUnit(a, [(plan.Model, plan.Binder, plan.Level, run.Results)]);
        if (a["--coverage"] is { } cov) File.WriteAllText(cov, run.CoverageJson().ToJsonString(Indented));
        var exit = run.Exit;
        if (_json)
        {
            var report = RunJson(plan.Model, run.Driver, run.Adapter, run.Workers, run.Results, exit, run.EndFaults);
            report["coverage"] = run.CoverageJson();
            if (budget != null) report["notRun"] = Strings(run.NotRun);
            // Only in a binder's run: the report of any other stays as it was.
            if (plan.Binder != null) report["leftOut"] = Strings(plan.LeftOut);
            if (run.Level != null) AddLevels(report, [run.Level]);
            if (testability != null) report["testability"] = testability.ToJson();
            if (plan.Rounds.Count > 1)
            {
                report["passes"] = new JsonArray(plan.Rounds.Select(r => (JsonNode?)new JsonObject { ["name"] = r.Pass.ToString(), ["scenarios"] = r.Scenarios.Count }).ToArray());
                report["combinationsLeftOut"] = plan.PassesLeftOut;
            }
            Emit(report);
        }
        Ended(plan.Model.Name, run.Results, "scenarios", run.EndFaults.Count > 0);
        return exit;
    }

    /// <summary>Walks one page through the UI, from where the API or a checkpoint gets it.</summary>
    private static async Task<int> RunPageAsync(Args a, StopSignal stop)
    {
        string[] takes = ["--page", "--binders", "--checkpoint", "--save-checkpoint", "--build", "--junit", "--deadline", "--no-confirm", "--memory", "--json"];
        if (a.Options.Keys.FirstOrDefault(k => !takes.Contains(k)) is { } odd) throw new UsageException($"a run of one page takes no {odd}");
        if (a.Positional.Count != 1 || a["--binders"] is not { } bindersFile) throw new UsageException("run --page takes a model and --binders FILE, and no scenarios: the page says what is walked");
        var (path, saving) = (a["--checkpoint"], a.Has("--save-checkpoint"));
        if (saving && path == null) throw new UsageException("--save-checkpoint needs --checkpoint FILE, the file to write");
        if ((path != null) != a.Has("--build")) throw new UsageException("--checkpoint FILE and --build PATH go together: a checkpoint counts for one build of the application");
        var (model, digest) = LoadWithDigest(a.Positional[0], null);
        var file = LoadBinders(bindersFile, model);
        if (file.Casts.Count > 0 || file.Rows.Count > 0) throw new UsageException($"a page is walked once, and {bindersFile} has casts or rows to run it with: use run without --page");
        var page = new PageRun(model, file, a["--page"]!);
        var deadline = Deadline(a);
        CheckpointSource? source = path == null ? null : new(digest, page.Api.Digest, Evidence.Sha(string.Join('\n', BuildDigests(a.All("--build")))), "");
        Checkpoint? from = null;
        const string again = "make it again with --save-checkpoint";
        void Refuse(CheckpointSource now)
        {
            if (from!.Source.ChangedIn(now) is { Count: > 0 } changed) throw new UsageException($"the checkpoint '{path}' is stale: {string.Join(" and ", changed)} changed since it was made; {again}");
        }
        if (path != null && !saving)
        {
            if (!File.Exists(path)) throw new UsageException($"no checkpoint '{path}': {again}");
            from = Checkpoint.Read(File.ReadAllText(path)) ?? throw new UsageException($"'{path}' is no checkpoint as a run wrote it: {again}");
            // The format is the driver's to say. All else is known before one starts.
            Refuse(source! with { DataFormat = from.Source.DataFormat });
            if (page.Starts.FirstOrDefault(s => !from.States.ContainsKey(s.Name)) is { } unsaved) throw new UsageException($"the checkpoint '{path}' has no state '{unsaved.Name}', which the page starts from now: {again}");
        }
        var o = Out;
        PageResult result;
        _status = ProgramStatus.Begin($"{model.Name}: starting the drivers");
        var drivers = new ConfiguredDriver(page.Both, model, b => ProcessDriver.Start(b.Driver, deadline, Console.Error, name: b.Name, stop: stop.Token));
        await using (drivers)
        {
            var api = await GreetAsync([drivers.Through(page.Api)], model.Name, page.Api.Adapter, ct: stop.Token);
            var ui = await GreetAsync([drivers.Through(page.Ui)], model.Name, page.Ui.Adapter, ct: stop.Token);
            if (source != null)
            {
                if (!api.Can("checkpoint") || api.DataFormat == null) throw new FaultException($"the driver of binder '{page.Api.Name}' keeps no checkpoints: its hello has to list the capability 'checkpoint' and name its dataFormat");
                source = source with { DataFormat = api.DataFormat };
                if (from != null) Refuse(source);
            }
            var options = new RunOptions { ConfirmRepro = !a.Has("--no-confirm"), Clock = ui.Can("clock"), ObserveAll = ui.Can("observe-all") || api.Can("observe-all") };
            result = await page.RunAsync(drivers, options, o, from, saving ? source : null, ct: stop.Token);
        }
        stop.Over();
        if (result.Saved is { } made)
        {
            // Whole or not at all: another run may read it.
            File.WriteAllText(path + ".new", made.Write());
            File.Move(path + ".new", path!, overwrite: true);
        }
        var (report, results) = (result.Report, result.Results);
        var ways = page.Starts.Sum(s => s.Way.Count * s.Scenarios.Count);
        var endFaults = EndFaultsOf([drivers]);
        var exit = WithEnds(ExitOf(results) is var code && code == ExitPass && report.Outcome == LevelReport.Incomplete ? ExitFailures : code, endFaults);
        o.WriteLine();
        o.WriteLine($"page {page.Page.Name}: {report.Outcome.ToUpperInvariant()}{(report.Message == null ? "" : $" ({report.Message})")}, {results.Count} scenarios from {page.Starts.Count} states");
        report.Write(o);
        WriteEnds(o, endFaults);
        o.WriteLine(string.Create(CultureInfo.InvariantCulture, $"getting there {result.Arriving.TotalSeconds:0.000} s, on the page {result.OnPage.TotalSeconds:0.000} s; {ways} steps before the page did not go through the UI"));
        if (saving) o.WriteLine(result.Saved == null ? $"no checkpoint written: the run did not get to every state the page starts from" : $"checkpoint written: {path}");
        SayKind(model, "what passed says as much about the application as the driver runs of its real code");
        WriteJUnit(a, [(model, page.Ui, Level.Ui, results)]);
        if (_json)
        {
            var json = RunJson(model, null, page.Ui.Adapter, 1, results, exit, endFaults);
            json["coverage"] = null;
            var told = report.ToJson();
            told["name"] = page.Page.Name;
            told["from"] = from == null ? "api" : "checkpoint";
            told["starts"] = new JsonArray(page.Starts.Select(s => (JsonNode?)new JsonObject { ["state"] = s.Name, ["steps"] = s.Way.Count, ["scenarios"] = s.Scenarios.Count }).ToArray());
            told["arrivingSeconds"] = Math.Round(result.Arriving.TotalSeconds, 3);
            told["pageSeconds"] = Math.Round(result.OnPage.TotalSeconds, 3);
            told["stepsBesideUi"] = ways;
            told["checkpointWritten"] = result.Saved != null;
            json["page"] = told;
            Emit(json);
        }
        Ended(model.Name, results, $"scenarios of page {page.Page.Name}", endFaults.Count > 0);
        return exit;
    }

    private static IEnumerable<string> BuildDigests(IReadOnlyList<string> build) =>
        build.Select(p => File.Exists(p) || Directory.Exists(p) ? ServedModel.DigestOfPath(p) : throw new FaultException($"--build names '{p}', which does not exist: is the driver built?"));

    /// <summary>Tells the terminal how a run ended. Failed scenarios are its result; a driver that could not be judged is not one.</summary>
    private static void Ended(string model, IReadOnlyList<ScenarioResult> results, string what, bool endFault)
    {
        int Count(Outcome x) => results.Count(r => r.Outcome == x);
        if (Count(Outcome.Failed) is > 0 and var failed) _status.Done($"{model}: {failed} of {results.Count} {what} failed");
        else if (Count(Outcome.Error) is > 0 and var errors) _status.Failed($"{model}: the driver failed in {errors} of {results.Count} {what}");
        else if (endFault) _status.Failed($"{model}: the driver failed after its last of {results.Count} {what}");
        else _status.Done($"{model}: {Count(Outcome.Passed)} of {results.Count} {what} passed");
    }

    /// <summary>What went wrong when these drivers, which are disposed, ended.</summary>
    private static IReadOnlyList<string> EndFaultsOf(IReadOnlyList<IDriver> drivers) =>
        [.. drivers.Select((d, k) => d is IDriverLifetime { EndFault: { } fault } ? drivers.Count == 1 ? fault : $"driver {k + 1}: {fault}" : null).OfType<string>()];

    private static void WriteEnds(TextWriter o, IReadOnlyList<string> endFaults)
    {
        foreach (var fault in endFaults) o.WriteLine($"driver fault: {fault}. What the scenarios showed stands");
    }

    /// <summary>A driver that failed at its end makes a run that is otherwise good a driver fault; a disagreement outweighs it.</summary>
    private static int WithEnds(int exit, IReadOnlyList<string> endFaults) => exit == ExitPass && endFaults.Count > 0 ? ExitFault : exit;

    /// <summary>Tests the driver itself: on the path where each variant breaks its rule, it must tell the variant from the product.</summary>
    private static async Task<int> RunVariantsAsync(Args a, StopSignal stop)
    {
        if (a.Positional.Count != 1) throw new UsageException("run --variants takes a model and no scenarios: the variants give the paths");
        foreach (var no in new[] { "--variant", "--coverage", "--refusals", "--jobs", "--no-confirm", "--shrink-limit", "--driver-source", "--requests", "--minutes" })
            if (a.Has(no)) throw new UsageException($"{no} does not go with run --variants");
        var model = LoadModel(a.Positional[0]);
        BinderDef? binder = null;
        var cast = new Dictionary<string, string>(StringComparer.Ordinal);
        if (a.Has("--binders") || a.Has("--binder"))
        {
            if (a["--binders"] is not { } path || a["--binder"] is not { } name) throw new UsageException("--binder NAME and --binders FILE go together");
            if (a.Has("--driver") || a.Has("--adapter")) throw new UsageException("a binder names its own driver and adapter: --binder does not go with --driver or --adapter");
            var file = LoadBinders(path, model);
            foreach (var (actor, players) in file.Casts) cast[actor] = players[0];
            binder = Named(file, name, path);
            if (binder.HasBinds) Placed(new ModelObligations(model), file.GroupOf(binder), name);
        }
        var command = binder?.Driver ?? a["--driver"] ?? throw new UsageException("run --variants takes --driver \"<command>\", or --binders FILE and --binder NAME");
        var adapter = binder?.Adapter ?? a["--adapter"];
        var deadline = Deadline(a);
        var o = Out;
        var test = new VariantTest(model, binder, adapter, name => LoadModel(a.Positional[0], name));
        var results = new List<ScenarioResult>();
        string? driverName = null;
        IDriver? tested = null;
        if (test.Cases.Count == 0) o.WriteLine($"model {model.Name} declares no variants: nothing to test the driver with");
        else
        {
            _status = ProgramStatus.Begin($"{model.Name}: testing the driver with {test.Cases.Count} broken rules");
            IDriver Start(string line, string name) => ProcessDriver.Start(line, deadline, Console.Error, name: name, stop: stop.Token);
            await using var driver = tested = binder is { IsConfiguration: true } or { HasBinds: true } ? binder.Start(model, Start) : Start(command, "driver");
            // Somebody has to play each actor here too: the first who is cast.
            var played = new Pass(cast, 0, null).On(driver);
            var hello = await GreetAsync([driver], model.Name, adapter, ct: stop.Token);
            driverName = hello.Driver;
            var options = new RunOptions().For(hello);
            foreach (var c in test.Cases)
            {
                var r = await test.RunAsync(c, played, options, stop.Token);
                results.Add(r);
                _status.Working($"{model.Name}: {results.Count} of {test.Cases.Count} broken rules", results.Count * 100 / test.Cases.Count);
                o.WriteLine(r.Outcome == Outcome.Passed ? $"{r.Name}: {r.Performed[^1]}" : $"{r.Label} {r.Name}: {r.Failure!.Message}");
                foreach (var d in r.Disagreements) o.WriteLine($"  {d}");
            }
            int Count(Outcome x) => results.Count(r => r.Outcome == x);
            o.WriteLine();
            o.WriteLine($"{results.Count} rules broken by variants: {Count(Outcome.Passed)} seen, {Count(Outcome.Failed)} failed, {Count(Outcome.Error)} errors, {Count(Outcome.NotChecked)} not checked");
        }
        SayKind(model, "this tests the driver");
        stop.Over();
        var endFaults = EndFaultsOf(tested == null ? [] : [tested]);
        WriteEnds(o, endFaults);
        WriteJUnit(a, [(model, binder, null, results)]);
        var exit = WithEnds(ExitOf(results), endFaults);
        if (_json) Emit(RunJson(model, driverName, adapter, 1, results, exit, endFaults));
        Ended(model.Name, results, "broken rules", endFaults.Count > 0);
        return exit;
    }

    /// <summary>Serves the scenarios of one or more models to a test runner (testwalk's driver protocol), or runs one of them by its id.</summary>
    private static async Task<int> ServeAsync(string[] argv, StopSignal stop)
    {
        var a = Args.Parse(argv, ["--driver", "--adapter", "--binders", "--binder", "--scenarios", "--build", "--deadline", "--only", "--shrink-limit", "--memory"], "--refusals", "--no-confirm", "--parallel");
        if (a.Has("--json")) throw new UsageException("serve speaks the driver protocol, which is JSON lines: it takes no --json");
        var asBinder = a.Has("--binders") || a.Has("--binder");
        if (asBinder && (a.Has("--driver") || a.Has("--adapter"))) throw new UsageException("a binder names its own driver and adapter: --binder does not go with --driver or --adapter");
        if (a.Positional.Count == 0 || !asBinder && a["--driver"] == null)
            throw new UsageException("serve takes one or more models (files, or folders of them) and --driver \"<command>\", or --binders FILE and --binder NAME");
        var paths = Files(a.Positional, "*.kdl", "model");
        var scenarios = Files(a.All("--scenarios"), "*.feature", "scenario");
        if (paths.Count > 1 && (asBinder || a.Has("--scenarios"))) throw new UsageException("--binder and --scenarios belong to one model: serve that one alone");
        var build = a.All("--build");
        var deadline = Deadline(a);
        var options = new RunOptions { Refusals = a.Has("--refusals"), ConfirmRepro = !a.Has("--no-confirm"), ShrinkLimit = ShrinkLimit(a) };
        // Read when the scenarios are asked for, once for all models: a build can be large.
        var rest = new Lazy<IReadOnlyList<string>>(() =>
        [
            $"refusals={options.Refusals}",
            .. BuildDigests(build),
        ]);
        var models = new List<ServedModel>();
        foreach (var path in paths)
        {
            var (model, digest) = LoadWithDigest(path, null);
            foreach (var placed in PlacementsFor(a, model)?.Select(p => ((Placement Placement, BinderSpace Binder)?)p) ?? [null])
            {
                if (placed is { } p && (p.Placement.File.Casts.Count > 0 || p.Placement.File.Rows.Count > 0)) throw new UsageException($"serve runs each scenario once, and {a["--binders"]} has casts or rows to run them with: use run");
                var served = new ServedModel(model, digest, a["--driver"] ?? "", a["--adapter"], placed, scenarios, () => rest.Value);
                if (models.Any(m => m.Name == served.Name)) throw new UsageException($"two of the models are called '{served.Name}', the second in {path}: their scenarios would have the same ids");
                models.Add(served);
                if (model.Kind == ModelKind.Concept) Console.Error.WriteLine($"{served.Name}: {ConceptOnly}");
            }
        }
        async Task<StartedDriver> Start(ServedModel m)
        {
            IDriver Run(string command, string name) => ProcessDriver.Start(command, deadline, Console.Error, name: name, stop: stop.Token);
            var driver = m.Binder is { IsConfiguration: true } or { HasBinds: true } ? m.Binder.Start(m.Model, Run) : Run(m.Command, "driver");
            try
            {
                var hello = await GreetAsync([driver], m.Model.Name, m.Adapter, Console.Error, stop.Token);
                return new StartedDriver(driver, hello.Can("clock"), hello.Can("observe-all"), RunOptions.ReadyOf(hello));
            }
            catch
            {
                await driver.DisposeAsync();
                throw;
            }
        }
        // The same command with the id: it needs no scenario files on disk, and no runner.
        await using var server = new ScenarioServer(models, options, Start, a.Has("--parallel"), id => ["statewalk", "serve", .. argv, "--only", id], Console.Error);
        if (a["--only"] is not { } only)
        {
            // The protocol is UTF-8 whatever the machine's language is: ids and messages hold arrows.
            var utf8 = new System.Text.UTF8Encoding(false);
            using var input = new StreamReader(Console.OpenStandardInput(), utf8);
            await using var output = new StreamWriter(Console.OpenStandardOutput(), utf8);
            return await server.ServeAsync(input, output, stop.Token);
        }
        if (server.Find(only) is not { } one) throw new UsageException($"no scenario '{only}' (an id is <model>/<file>/<scenario>)");
        var (result, text) = await server.RunOneAsync(one.Model, one.Scenario, stop.Token);
        var endFault = await server.EndAsync();
        stop.Over();
        Console.Write(text);
        var exit = ExitOf([result]);
        return exit == ExitPass && endFault ? ExitFault : exit;
    }

    /// <summary>The files named, and those in the folders named.</summary>
    private static IReadOnlyList<string> Files(IReadOnlyList<string> paths, string pattern, string what)
    {
        var files = new List<string>();
        foreach (var p in paths)
        {
            if (File.Exists(p)) files.Add(p);
            else if (!Directory.Exists(p)) throw new UsageException($"no {what} file or folder '{p}'");
            else if (Directory.GetFiles(p, pattern) is { Length: > 0 } found) files.AddRange(found.Order(StringComparer.Ordinal));
            else throw new UsageException($"folder '{p}' has no {what} file ({pattern})");
        }
        return files;
    }

    private static TimeSpan Deadline(Args a) =>
        double.TryParse(a["--deadline"] ?? "120", NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            ? TimeSpan.FromSeconds(seconds)
            : throw new UsageException("--deadline takes a number of seconds");

    private static int Number(Args a, string option, int least, int otherwise) => a[option] is not { } text ? otherwise
        : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= least ? n
        : throw new UsageException($"{option} takes a whole number, {least} or more");

    private static double? Minutes(Args a) => a["--minutes"] is not { } text ? null
        : double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var m) && m > 0 && double.IsFinite(m) ? m
        : throw new UsageException("--minutes takes a number above 0");

    private static int ShrinkLimit(Args a) =>
        a["--shrink-limit"] is not { } text ? RunOptions.DefaultShrinkLimit
            : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var limit) ? limit
            : throw new UsageException("--shrink-limit takes a whole number of attempts, 0 for no shrinking");

    /// <summary>Says hello to every driver and returns the first one's answer; one that refuses is a fault.</summary>
    private static async Task<Reply> GreetAsync(IReadOnlyList<IDriver> drivers, string model, string? adapter, TextWriter? to = null, CancellationToken ct = default)
    {
        var request = new Request { Op = "hello", Protocol = Protocol.Version, Model = model, Adapter = adapter };
        var hellos = await Task.WhenAll(drivers.Select(d => d.SendAsync(request, ct)));
        for (var k = 0; k < hellos.Length; k++)
            if (!hellos[k].Is("ok"))
                throw new FaultException($"the driver{(drivers.Count == 1 ? "" : $" {k + 1}")} refused hello: {hellos[k].Message ?? hellos[k].Result}");
        var hello = hellos[0];
        (to ?? Out).WriteLine($"driver {hello.Driver ?? "?"} (adapters {string.Join(", ", hello.Adapters ?? [])}; capabilities {string.Join(", ", hello.Capabilities ?? [])}), adapter {adapter ?? "default"}");
        return hello;
    }

    private static void WriteJUnit(Args a, IEnumerable<(Model.Model Model, BinderDef? Binder, string? Level, IReadOnlyList<ScenarioResult> Results)> runs)
    {
        if (a["--junit"] is not { } junit) return;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(junit))!);
        static XElement Property(string name, string value) => new("property", new XAttribute("name", name), new XAttribute("value", value));
        var suites = new XElement("testsuites");
        foreach (var (model, binder, level, results) in runs)
        foreach (var suite in Reports.JUnit(binder == null ? model.Name : $"{model.Name}@{binder.Name}", results).Descendants("testsuite"))
        {
            suite.AddFirst(new XElement("properties", Property("kind", model.KindName), level == null ? null : Property("level", level)));
            suites.Add(suite);
        }
        new XDocument(suites).Save(junit);
    }

    private static int ExitOf(IReadOnlyList<ScenarioResult> results) =>
        results.Any(r => r.Outcome == Outcome.Failed) ? ExitFailures : results.Any(r => r.Outcome == Outcome.Error) ? ExitFault : ExitPass;

    private static JsonObject RunJson(Model.Model model, string? driver, string? adapter, int jobs, IReadOnlyList<ScenarioResult> results, int exit, IReadOnlyList<string> endFaults)
    {
        int Count(Outcome x) => results.Count(r => r.Outcome == x);
        var report = new JsonObject
        {
            ["schema"] = "statewalk.run/1",
            ["ok"] = exit == ExitPass,
            ["exitCode"] = exit,
            ["model"] = model.Name,
            ["kind"] = model.KindName,
            ["driver"] = driver,
            ["adapter"] = adapter,
            ["jobs"] = jobs,
            ["summary"] = new JsonObject
            {
                ["scenarios"] = results.Count,
                ["passed"] = Count(Outcome.Passed),
                ["failed"] = Count(Outcome.Failed),
                ["errors"] = Count(Outcome.Error),
                ["notChecked"] = Count(Outcome.NotChecked),
                ["findings"] = results.Sum(r => r.Disagreements.Count),
            },
            ["scenarios"] = new JsonArray(results.Select(r => (JsonNode?)ScenarioJson(r)).ToArray()),
        };
        // Only then: the report of any other run stays as it was.
        if (endFaults.Count > 0) report["endFaults"] = Strings(endFaults);
        return report;
    }

    private static JsonObject ScenarioJson(ScenarioResult r) => new()
    {
        ["name"] = r.Name,
        ["file"] = r.File,
        ["outcome"] = r.JsonOutcome,
        ["seconds"] = Math.Round(r.Duration.TotalSeconds, 3),
        ["notChecked"] = Strings(r.NotChecked ?? []),
        ["findings"] = new JsonArray(r.Disagreements.Select(d => (JsonNode?)new JsonObject { ["kind"] = Disagreement.Kind, ["what"] = d.What, ["shown"] = d.Shown, ["inside"] = d.Inside, ["after"] = d.After }).ToArray()),
        ["failure"] = r.Failure is not { } f ? null : new JsonObject
        {
            ["kind"] = f.Kind,
            ["message"] = f.Message,
            ["at"] = f.AtStep,
            ["mismatches"] = new JsonArray(f.Mismatches.Select(m => (JsonNode?)new JsonObject { ["instance"] = m.Instance, ["expected"] = m.Expected, ["observed"] = m.Observed }).ToArray()),
            ["path"] = Strings(f.Path),
            ["shortestPath"] = Strings(f.ShortestPath),
            ["reproduced"] = f.Reproduced,
            ["shrunk"] = f.Shrunk is not { } small ? null : new JsonObject
            {
                ["path"] = new JsonArray(small.Path.Select(s => (JsonNode?)new JsonObject
                {
                    ["machine"] = s.Action.Machine,
                    ["action"] = s.Action.Name,
                    ["instance"] = s.Instance,
                    ["actor"] = s.Actor,
                    ["args"] = new JsonObject(s.Action.Params.Select(p => KeyValuePair.Create(p.Name, (JsonNode?)s.Args[p.Name]))),
                    ["expect"] = s.Expect switch { Expected.Done => "done", Expected.Refused => "refused", _ => "waiting" },
                    ["code"] = s.Code,
                }).ToArray()),
                ["attempts"] = small.Attempts,
                ["minimal"] = small.Minimal,
            },
            ["action"] = f.Action is not { } x ? null : new JsonObject
            {
                ["machine"] = x.Machine,
                ["action"] = x.Action,
                ["instance"] = x.Instance,
                ["actor"] = x.Actor,
                ["role"] = x.Role,
                ["from"] = x.From,
                ["forbidden"] = x.Forbidden,
            },
            ["artifacts"] = new JsonArray(f.Artifacts.Select(x => (JsonNode?)new JsonObject { ["kind"] = x.Kind, ["path"] = x.Path, ["note"] = x.Note }).ToArray()),
        },
    };
}
