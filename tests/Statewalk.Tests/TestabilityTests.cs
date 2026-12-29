using System.Text.Json.Nodes;
using Statewalk.Testability;

namespace Statewalk.Tests;

/// <summary>A large driver is reported as a finding about the application, with the reasons its source shows, and fails nothing.</summary>
[Collection("console")]
public class TestabilityTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("statewalk-testability-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Write(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text.ReplaceLineEndings("\n"));
        return path;
    }

    private DriverReport Read(string text, int threshold = 0) => DriverReport.Read([Write("Drivers.cs", text)], threshold);

    private static string[] Found(DriverSource d, Burden burden) => [.. d.Places.Where(p => p.Burden == burden).Select(p => $"{p.Member} {string.Join(",", p.Lines)}")];

    /// <summary>The state is explicit: one call for an action, one read for a look, and the id the product gave.</summary>
    private const string Simple = """
        sealed class SimpleDriver(Orders orders) : IDriverHandler
        {
            private readonly Dictionary<string, string> _ids = new();
            private string _last = "";
            private readonly List<Orders> _opened = [];

            public Task<Reply> PerformAsync(Request r, CancellationToken ct)
            {
                _ids[r.Instance!] = orders.Create("new", true);
                _last = orders.Last("x") ?? "";
                _opened.Add(orders);
                return orders.Do(r.Action, _ids[r.Instance!]);
            }

            public Task<Reply> AdvanceAsync(Request r, CancellationToken ct) => orders.Clock.Advance(r.ClockBy);

            public Task<Reply> ObserveAsync(Request r, CancellationToken ct) => _opened[^1].Read(_ids[r.Instance!], _last);
        }
        """;

    [Fact]
    public void Each_driver_of_a_file_is_counted_by_itself_and_what_is_no_driver_is_not()
    {
        var report = Read(""""
            /// <summary>Not a driver: class Ghost { PerformAsync() ObserveAsync() }</summary>
            interface IScenarioDriver { Task PerformAsync(); Task ObserveAsync(); }

            sealed class Host
            {
                Task RunAsync(IScenarioDriver d) => d.PerformAsync();
                Task LookAsync(IScenarioDriver d) => d.ObserveAsync();
            }

            abstract class BaseDriver(string text) : IScenarioDriver
            {
                // An unmatched brace in a comment } and in strings must not end the type.
                private readonly string _s = $"}} {(text is "}" ? "}" : '}')} \" }" + @"C:\" + """ " } """;
                private Dictionary<string, (string Id, int N)> _pairs = new() { ["a"] = ("}", 1) };
                public Task PerformAsync() => Task.CompletedTask;
                public Task ObserveAsync() => Task.CompletedTask;
            }

            sealed class DerivedDriver() : BaseDriver("x")
            {
            }
            """");
        Assert.Equal([("BaseDriver", 10, 8), ("DerivedDriver", 19, 3)], report.Drivers.Select(d => (d.Name, d.Line, d.Lines)));
    }

    [Fact]
    public void A_partial_driver_is_one_driver_over_its_files()
    {
        Write("a/D.cs", "partial class D\n{\n    Task PerformAsync() => x;\n}\n");
        Write("a/D.Looks.cs", "partial class D\n{\n    Task ObserveAsync() => x;\n\n}\n");
        Write("a/obj/Copy.cs", Simple);
        var d = Assert.Single(DriverReport.Read([_dir, Path.Combine(_dir, "a", "D.cs")]).Drivers);
        Assert.Equal(9, d.Lines);
    }

    [Fact]
    public void A_driver_of_one_call_and_one_read_has_no_places() => Assert.Empty(Assert.Single(Read(Simple).Drivers).Places);

    [Fact]
    public void State_that_the_driver_remembers_or_puts_together_is_a_reason()
    {
        var d = Assert.Single(Read("""
            sealed class D : IDriverHandler
            {
                private sealed class Courier { public string State = "Idle"; public string Id; }
                private bool _failed;
                private string _phone, _item;
                private readonly HashSet<string> _started = [];
                private int _cached;
                private readonly Dictionary<string, Courier> _couriers = new();

                public Task<Reply> ResetAsync(Request r) { _failed = false; return Ok(); }

                public Task<Reply> PerformAsync(Request r)
                {
                    if (r.Action == "fails") _failed = true;
                    (_item, _phone) = (Give(), "Listed");
                    _started.Add(r.Instance);
                    var courier = _couriers[r.Instance];
                    courier.State = "Gone";
                    _cached = null;
                    var state = "local";
                    return Done();
                }

                public Task<Reply> ObserveAsync(Request r) => Ok(_couriers[r.Instance].State + _phone + _item + Look(r));

                private string Look(Request r)
                {
                    _cached ??= Read();
                    if (_failed && !_started.Contains(r.Instance)) return "Failed";
                    return _cached > 0 || _cached < 9 ? "Open" : "Closed";
                }
            }
            """).Drivers);
        Assert.Equal(["_failed 14", "_phone 15", "State 18", "_started 16", "Look 29,30"], Found(d, Burden.State));
        Assert.All(d.Places, p => Assert.Equal(Burden.State, p.Burden));
    }

    [Fact]
    public void Timing_it_controls_and_setup_it_fakes_are_reasons()
    {
        var d = Assert.Single(Read("""
            sealed class D : IScenarioDriver, IDisposable, IBacklogSource
            {
                private readonly FakeTimeProvider _time = new();
                private readonly FakeMailer _mailer = new();

                public async Task<Reply> PerformAsync(Request r)
                {
                    // Task.Delay(1) in a comment is no wait.
                    while (!_done) await Task.Delay(1);
                    _time.Advance(TimeSpan.FromDays(1));
                    return Done("Thread.Sleep(");
                }

                public Task<Reply> AdvanceAsync(Request r) { _time.Advance(r.By); return Done(); }

                public Task<Reply> ObserveAsync(Request r) => Ok(Read());

                private void Forget() => _file.Run("DELETE FROM inbox WHERE id = $v");
            }
            """).Drivers);
        Assert.Equal(["_time 3", "PerformAsync 9,10"], Found(d, Burden.Timing));
        Assert.Equal("Task.Delay, Advance", d.Places.Single(p => p is { Burden: Burden.Timing, Member: "PerformAsync" }).What);
        Assert.Equal(["D 1", "_mailer 4", "Forget 18"], Found(d, Burden.Setup));
        Assert.Contains("IBacklogSource", d.Places.Single(p => p.Member == "D").What);
    }

    [Fact]
    public void In_another_language_the_file_is_the_driver()
    {
        var driver = Write("page_driver.py", "import time\n# time.sleep(9)\nif op == \"perform\":\n    time.sleep(1)\nif op == \"observe\":\n    pass\n");
        Write("helper.py", "time.sleep(1)\n");
        var d = Assert.Single(DriverReport.Read([_dir]).Drivers);
        Assert.Equal((driver, 6), (d.File, d.Lines));
        Assert.Equal(["page_driver 4"], Found(d, Burden.Timing));
    }

    [Fact]
    public void Source_that_does_not_compile_is_read_without_an_error()
    {
        const string whole = "class D(string s) : X<int> { int[] a = [1]; string s = $\"{x}\"; Task PerformAsync() { '\\''; } Task ObserveAsync() => @\"a\"\"b\"; }";
        for (var k = 0; k <= whole.Length; k++) Read(whole[..k]);
        Read("}}}))) class D { $\"{ \" { /* ");
    }

    [Fact]
    public async Task The_command_names_the_large_ones_with_their_reasons_and_exits_0()
    {
        Write("Simple.cs", Simple);
        var waits = Write("Waits.cs", "class WaitsDriver\n{\n    Task PerformAsync() => Task.Delay(1);\n    Task ObserveAsync() => x;\n" + new string('\n', 30) + "}\n");
        var (exit, text) = await CliTests.Cli("testability", _dir, "--threshold", "30");
        Assert.Equal(0, exit);
        Assert.Contains("2 drivers, median 26.5 lines, 1 over 30", text);
        Assert.Contains($"WaitsDriver: 35 lines ({waits}:1)", text);
        Assert.Contains("timing it had to control:", text);
        Assert.Contains("Finding about the application", text);
        Assert.DoesNotContain("SimpleDriver", text);

        (exit, text) = await CliTests.Cli("testability", _dir, "--threshold", "30", "--json");
        Assert.Equal(0, exit);
        var j = JsonNode.Parse(text)!;
        Assert.Equal("statewalk.testability/1", j["schema"]!.GetValue<string>());
        Assert.Equal(1, j["summary"]!["large"]!.GetValue<int>());
        Assert.Equal(["WaitsDriver", "SimpleDriver"], j["drivers"]!.AsArray().Select(d => d!["name"]!.GetValue<string>()));
        Assert.Equal([true, false], j["drivers"]!.AsArray().Select(d => d!["large"]!.GetValue<bool>()));
        var place = Assert.Single(j["drivers"]![0]!["places"]!.AsArray())!;
        Assert.Equal(("timing", "PerformAsync", 3), (place["reason"]!.GetValue<string>(), place["member"]!.GetValue<string>(), place["lines"]![0]!.GetValue<int>()));

        // Exactly the threshold is not over it, and the default is 200.
        Assert.Contains("0 over 35", (await CliTests.Cli("testability", _dir, "--threshold", "35")).Out);
        Assert.Contains("0 over 200", (await CliTests.Cli("testability", _dir)).Out);
    }

    [Fact]
    public async Task Wrong_input_is_a_usage_error()
    {
        Write("Nothing.cs", "class Nothing { }");
        foreach (var bad in new string[][] { [], [_dir], [Path.Combine(_dir, "none.cs")], [_dir, "--threshold", "many"], [_dir, "--threshold", "-1"] })
            Assert.Equal(2, (await CliTests.Cli(["testability", .. bad])).Exit);
    }

    [Fact]
    public async Task A_run_reports_a_large_driver_and_passes_all_the_same()
    {
        var driver = $"dotnet {Path.Combine(Models.RepoRoot, "samples", "order", "Order.Driver", "bin", AppContext.BaseDirectory.Contains("Release") ? "Release" : "Debug", "net10.0", "Order.Driver.dll")}";
        var source = Write("Big.cs", "class BigDriver\n{\n    Task PerformAsync() => Task.Delay(1);\n    Task ObserveAsync() => x;\n" + new string('\n', 300) + "}\n");
        string[] run = ["run", Models.Sample("samples/order/order.kdl"), Models.Sample("samples/order/order.feature"), "--driver", driver];
        var (exit, text) = await CliTests.Cli([.. run, "--driver-source", source]);
        Assert.Equal(0, exit);
        Assert.Contains("BigDriver: 305 lines", text);

        (exit, text) = await CliTests.Cli([.. run, "--driver-source", source, "--json"]);
        Assert.Equal(0, exit);
        var j = JsonNode.Parse(text)!;
        Assert.True(j["ok"]!.GetValue<bool>());
        Assert.Equal(0, j["summary"]!["findings"]!.GetValue<int>());
        Assert.Equal("BigDriver", j["testability"]!["drivers"]![0]!["name"]!.GetValue<string>());

        Assert.False(JsonNode.Parse((await CliTests.Cli([.. run, "--json"])).Out)!.AsObject().ContainsKey("testability"));
        Assert.Equal(2, (await CliTests.Cli([.. run, "--driver-source", Path.Combine(_dir, "none")])).Exit);
    }
}
