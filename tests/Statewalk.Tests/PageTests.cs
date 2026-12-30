using System.Text.Json.Nodes;
using Statewalk.Binders;
using Statewalk.Driver;
using Statewalk.Model;
using Statewalk.Runner;

namespace Statewalk.Tests;

/// <summary>What the model says a page is, and what a run of one asks of it.</summary>
public class PageTests
{
    private const string Page = "page \"desk\" { starts \"Order.Submitted\"; actions \"Order.approve\" \"Order.reject\"; }";

    private static string Order(string pages = Page) => File.ReadAllText(Models.Sample("samples/order/order.kdl")) + "\n" + pages;

    private static BinderFile Binders(Model.Model model, Func<string, string>? edit = null)
    {
        var text = File.ReadAllText(Models.Sample("samples/order/binders.kdl"));
        return BinderFile.Parse(edit?.Invoke(text) ?? text, "binders.kdl", model);
    }

    private static string Problem(Action act) => Assert.Single(Assert.Throws<ModelException>(act).Problems);

    [Theory]
    [InlineData("page \"x\" { starts \"Order.Lost\"; actions \"Order.*\"; }", "starts from 'Order.Lost', which names no state")]
    [InlineData("page \"x\" { starts \"Order.Draft\"; actions \"Order.pay\"; }", "'Order.pay', which names no action")]
    [InlineData("page \"x\" { starts \"Order.Draft\"; }", "names no actions")]
    [InlineData("page \"x\" { actions \"Order.*\"; }", "names no starts")]
    [InlineData("page \"x\" { starts \"Order.Draft\"; actions \"Order.*\"; ends \"Order.Draft\"; }", "it holds starts with states")]
    [InlineData("page { starts \"Order.Draft\"; actions \"Order.*\"; }", "a page needs a name")]
    [InlineData(Page + "\n" + Page, "page 'desk'")]
    public void A_page_that_does_not_fit_the_model_is_named(string page, string problem) => Assert.Contains(problem, Problem(() => Models.Load(Order(page))));

    [Fact]
    public void Pages_are_kept_by_a_pass_and_a_variant_has_none()
    {
        // The variant takes away what the page is for, and is still a variant.
        var text = Order() + "\nvariant \"no-approval\" expect=\"approved-orders-are-bounded\" { remove \"Order.approve\"; }";
        var model = Models.Load(text);
        Assert.Equal(["my-order", "desk"], model.Pages.Select(p => p.Name));
        Assert.Equal(model.Pages, new Pass(new Dictionary<string, string>(), 1, []).Of(model).Pages);
        Assert.Empty(ModelLoader.Parse(text, "test.kdl", "no-approval").Pages);
        Assert.DoesNotContain(ModelLoader.ExpandText(text, "test.kdl", "no-approval"), n => n.Name == "page");
    }

    [Fact]
    public void A_page_starts_where_each_record_first_gets_to_it_and_does_every_move_once()
    {
        var model = Models.Load(Order());
        var run = new PageRun(model, Binders(model), "desk");
        Assert.Equal(["o1=Submitted, o2=None", "o1=None, o2=Submitted"], run.Starts.Select(s => s.Name));
        Assert.All(run.Starts, s => Assert.Equal(["draft", "submit"], s.Way.Select(w => w.Action)));
        var names = run.Starts.SelectMany(s => s.Scenarios).Select(s => s.Name).Where(n => !n.StartsWith("refusals")).ToList();
        Assert.Equal(["approve o1: Submitted -> Approved", "approve o2: Submitted -> Approved", "reject o1: Submitted -> Rejected", "reject o2: Submitted -> Rejected"], names.Order(StringComparer.Ordinal));
        // Nothing but the page's own actions is walked from there.
        Assert.All(run.Starts.SelectMany(s => s.Scenarios).SelectMany(s => s.Steps).OfType<Statewalk.Scenarios.DoStep>(), d => Assert.Contains(d.Action, new[] { "approve", "reject" }));
    }

    [Fact]
    public void What_a_page_cannot_be_run_with_is_told_before_anything_starts()
    {
        var model = Models.Load(Order());
        Assert.Contains("the model has no page 'nowhere' (it has my-order, desk)", Problem(() => new PageRun(model, Binders(model), "nowhere")));
        Assert.Contains("needs 'id', and binder 'api', which gets there, gives none", Problem(() => new PageRun(model, Binders(model, t => t.Replace("bind \"Order.draft\" { needs \"actor.session\"; gives \"self.id\"; }", "bind \"Order.draft\" { needs \"actor.session\"; }")), "desk")));
        Assert.Contains("gets no record there", Problem(() => new PageRun(model, Binders(model, t => t.Replace("performs \"Order.*\"", "performs \"Order.draft\"").Replace("bind \"Order.*\" { needs \"actor.session\" \"self.id\"; }", "")), "desk")));
        var plain = Models.Load(Models.OrderWithoutLevels);
        Assert.Contains("the model does not run at 'api'", Problem(() => new PageRun(plain, Binders(plain), "my-order")));
    }

    [Fact]
    public void A_checkpoint_says_what_changed_and_is_read_only_as_it_was_written()
    {
        var source = new CheckpointSource("m", "b", "build", "1");
        var made = new Checkpoint(source, new Dictionary<string, SavedState> { ["o1=Draft"] = new(JsonNode.Parse("""{"a":"ü→"}""")!, new Dictionary<string, JsonNode> { ["o1.id"] = 7 }) });
        var read = Checkpoint.Read(made.Write())!;
        Assert.Equal(source, read.Source);
        Assert.Equal(made.Write(), read.Write());
        Assert.Empty(read.Source.ChangedIn(source));
        Assert.Equal(["the model", "the application's build", "the format of the data (it was '1' and is '2')"], read.Source.ChangedIn(new("n", "b", "other", "2")));
        Assert.Null(Checkpoint.Read(made.Write().Replace("o1=Draft", "o1=Approved")));
        Assert.Null(Checkpoint.Read("no JSON"));
    }
}

/// <summary>The order sample's page, through the command line and its real driver processes.</summary>
[Collection("console")]
public class PageCliTests : IDisposable
{
    private static readonly string Order = Models.Sample("samples/order/order.kdl");
    private readonly string _dir = Directory.CreateTempSubdirectory("statewalk-page-").FullName;
    private readonly string _binders;
    private readonly string _build;
    private readonly Xunit.Abstractions.ITestOutputHelper _output;
    private readonly string _checkpoint;

    public PageCliTests(Xunit.Abstractions.ITestOutputHelper output)
    {
        _output = output;
        _binders = Write("binders.kdl", File.ReadAllText(Models.Sample("samples/order/binders.kdl")).Replace("samples/order/Order.Driver/bin/Debug/net10.0/Order.Driver.dll", Models.OrderDriver));
        // Stands for what the application is built to, so that a test can change it.
        _build = Write("build.txt", "one");
        _checkpoint = Path.Combine(_dir, "my-order.checkpoint");
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("ORDER_BUG", null);
        Environment.SetEnvironmentVariable("ORDER_PAGE_MS", null);
        Directory.Delete(_dir, recursive: true);
    }

    private string Write(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    private async Task<(int Exit, JsonNode Json)> Run(params string[] more)
    {
        var (exit, text) = await CliTests.Cli(["run", Order, "--binders", _binders, "--page", "my-order", "--json", .. more]);
        return (exit, JsonNode.Parse(text)!);
    }

    private Task<(int Exit, JsonNode Json)> Save() => Run("--checkpoint", _checkpoint, "--save-checkpoint", "--build", _build);

    private Task<(int Exit, JsonNode Json)> Restore(string? model = null) => model == null ? Run("--checkpoint", _checkpoint, "--build", _build) : RunOther(model);

    private async Task<(int Exit, JsonNode Json)> RunOther(string model)
    {
        var (exit, text) = await CliTests.Cli("run", model, "--binders", _binders, "--page", "my-order", "--checkpoint", _checkpoint, "--build", _build, "--json");
        return (exit, JsonNode.Parse(text)!);
    }

    [Fact]
    public async Task A_checkpoint_of_another_page_is_refused()
    {
        var model = Write("order.kdl", File.ReadAllText(Order) + "\npage \"desk\" { starts \"Order.Submitted\"; actions \"Order.approve\"; }\n");
        string[] same = ["run", model, "--binders", _binders, "--checkpoint", _checkpoint, "--build", _build, "--json"];
        Assert.Equal(0, (await CliTests.Cli([.. same, "--page", "my-order", "--save-checkpoint"])).Exit);
        var (exit, text) = await CliTests.Cli([.. same, "--page", "desk"]);
        Assert.Equal(2, exit);
        Assert.Contains("has no state 'o1=Submitted, o2=None'", JsonNode.Parse(text)!["message"]!.GetValue<string>());
    }

    private static string Verdicts(JsonNode run) =>
        string.Join('\n', run["scenarios"]!.AsArray().Select(s => $"{s!["name"]}: {s["outcome"]} {s["failure"]?["kind"]} {s["notChecked"]!.ToJsonString()}")) + run["page"]!["rows"]!.ToJsonString() + run["page"]!["counts"]!.ToJsonString();

    [Fact]
    public async Task Both_ways_to_the_page_give_the_same_results()
    {
        var (exit, api) = await Run();
        Assert.Equal((0, "pass", "api"), (exit, api["page"]!["outcome"]!.GetValue<string>(), api["page"]!["from"]!.GetValue<string>()));
        Assert.Equal(8, api["page"]!["counts"]!["transitions"]!["checked"]!.GetValue<int>());
        Assert.Contains(api["page"]!["rows"]!.AsArray(), r => r!["obligation"]!.GetValue<string>() == "Order.cancel o1@Submitted by customer (state)" && r["status"]!.GetValue<string>() == "checked");
        var (saving, saved) = await Save();
        Assert.Equal((0, true), (saving, saved["page"]!["checkpointWritten"]!.GetValue<bool>()));
        var (restoring, restored) = await Restore();
        Assert.Equal((0, "checkpoint"), (restoring, restored["page"]!["from"]!.GetValue<string>()));
        Assert.Equal(Verdicts(api), Verdicts(saved));
        Assert.Equal(Verdicts(api), Verdicts(restored));
    }

    [Fact]
    public async Task A_page_that_shows_what_it_did_not_save_fails_whichever_way_it_was_reached()
    {
        await Save();
        Environment.SetEnvironmentVariable("ORDER_BUG", "unsaved-submit");
        foreach (var (exit, run) in new[] { await Run(), await Restore() })
        {
            Assert.Equal((1, "fail"), (exit, run["page"]!["outcome"]!.GetValue<string>()));
            var submit = run["scenarios"]!.AsArray().First(s => s!["name"]!.GetValue<string>().StartsWith("submit o1"))!["failure"]!;
            Assert.Equal("page-saved-wrong", submit["kind"]!.GetValue<string>());
            Assert.Equal("""[{"instance":"o1","expected":"Submitted","observed":"Draft"}]""", submit["mismatches"]!.ToJsonString());
            Assert.Contains(run["page"]!["rows"]!.AsArray(), r => r!["obligation"]!.GetValue<string>() == "submit o1: Draft -> Submitted" && r["note"]?.GetValue<string>() == "the product disagreed here");
        }
    }

    [Fact]
    public async Task A_stale_checkpoint_is_refused_and_says_what_changed()
    {
        await Save();
        async Task Refused(string because, Task<(int Exit, JsonNode Json)> run)
        {
            var (exit, j) = await run;
            Assert.Equal((2, "usage"), (exit, j["kind"]!.GetValue<string>()));
            Assert.Contains(because, j["message"]!.GetValue<string>());
        }
        await Refused("stale: the model changed", Restore(Write("order.kdl", File.ReadAllText(Order) + "\nactor \"zoe\" role=\"customer\"\n")));
        Assert.Equal(0, (await Restore(Write("order.kdl", File.ReadAllText(Order) + "\n// a comment changes nothing\n"))).Exit);
        File.WriteAllText(_build, "two");
        await Refused("stale: the application's build changed", Restore());
        File.WriteAllText(_build, "one");
        var made = Checkpoint.Read(File.ReadAllText(_checkpoint))!;
        File.WriteAllText(_checkpoint, (made with { Source = made.Source with { DataFormat = "orders-0" } }).Write());
        await Refused("it was 'orders-0' and is 'orders-1'", Restore());
        File.WriteAllText(_checkpoint, made.Write().Replace("draft", "approved"));
        await Refused("is no checkpoint as a run wrote it", Restore());
        File.Delete(_checkpoint);
        await Refused("no checkpoint", Restore());
        Assert.Equal(0, (await Save()).Exit);
        Assert.Equal(0, (await Restore()).Exit);
    }

    [Fact]
    public async Task What_a_checkpoint_restores_is_compared_with_the_model_before_the_page_is_walked()
    {
        await Save();
        var made = Checkpoint.Read(File.ReadAllText(_checkpoint))!;
        File.WriteAllText(_checkpoint, (made with { States = made.States.ToDictionary(s => s.Key, s => s.Value with { Data = JsonNode.Parse(s.Value.Data.ToJsonString().Replace("rejected", "approved"))! }) }).Write());
        var (exit, run) = await Restore();
        Assert.Equal(1, exit);
        var wrong = run["scenarios"]!.AsArray().Where(s => s!["name"]!.GetValue<string>().Contains("=Rejected, ") && s["name"]!.GetValue<string>().Contains("[from o1=Rejected")).ToList();
        Assert.NotEmpty(wrong);
        Assert.All(wrong, s => Assert.Equal("page-not-reached", s!["failure"]!["kind"]!.GetValue<string>()));
    }

    [Theory]
    [InlineData("--jobs", "2")]
    [InlineData("--coverage", "c.json")]
    [InlineData("--binder", "ui")]
    [InlineData("--save-checkpoint")]
    [InlineData("--checkpoint", "c")]
    [InlineData("--build", ".")]
    public async Task Options_that_make_no_sense_for_a_page_are_usage_errors(params string[] options) => Assert.Equal(2, (await Run(options)).Exit);

    /// <summary>Each use of the page takes 20 ms here, less than a browser's: the steps the API or a checkpoint takes over are what is saved.</summary>
    [Fact]
    public async Task Getting_there_through_the_api_or_a_checkpoint_is_faster_than_through_the_ui()
    {
        Environment.SetEnvironmentVariable("ORDER_PAGE_MS", "20");
        var model = ModelLoader.Load(Order);
        var page = new PageRun(model, BinderFile.Load(_binders, model), "my-order");
        await using var drivers = new ConfiguredDriver(page.Both, model, b => ProcessDriver.Start(b.Driver, TimeSpan.FromSeconds(60)));
        Assert.True((await drivers.SendAsync(new Request { Op = "hello", Protocol = Protocol.Version })).Is("ok"));
        Task<PageResult> Walk(Checkpoint? from = null, CheckpointSource? save = null, BinderDef? walks = null) => page.RunAsync(drivers, new RunOptions(), TextWriter.Null, from, save, walks);
        var ui = await Walk(walks: page.Ui);
        var api = await Walk(save: new("m", "b", "x", "f"));
        var restored = await Walk(from: api.Saved);
        _output.WriteLine($"page my-order at 20 ms a use: on the page {ui.OnPage.TotalSeconds:0.00}, {api.OnPage.TotalSeconds:0.00}, {restored.OnPage.TotalSeconds:0.00} s; getting there {ui.Arriving.TotalSeconds:0.000}, {api.Arriving.TotalSeconds:0.000}, {restored.Arriving.TotalSeconds:0.000} s");
        Assert.All(new[] { ui, api, restored }, r => Assert.Equal(LevelReport.Passed, r.Report.Outcome));
        // What all three do on the page is the same work, and a machine that is slow during one of them would decide the outcome.
        Assert.True(api.Arriving < ui.Arriving, $"{api.Arriving} is not under {ui.Arriving}");
        Assert.True(restored.Arriving < ui.Arriving, $"{restored.Arriving} is not under {ui.Arriving}");
    }
}
