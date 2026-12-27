using Statewalk.Binders;
using Statewalk.Model;

namespace Statewalk.Tests;

/// <summary>What a run over casts and rows may claim, with a driver that goes wrong for one of them only.</summary>
[Collection("console")]
public class PassTests
{
    private const string Driver = """"
        """Records with a state each. The mode says how it misbehaves. Lines on stdin, answers on stdout."""
        import json
        import sys

        mode = sys.argv[1] if len(sys.argv) > 1 else ""
        records = {}
        start = {}


        def answer(r):
            op = r["op"]
            if op == "reset":
                cast, row = r.get("cast") or {}, r.get("row") or {}
                records.clear()
                start.clear()
                start.update(row=row, state="None" if mode == "create" else "Open", minutes=row.get("e1.minutes", 0), left=row.get("p1.left", 2))
                if mode == "bad-player" and cast.get("bob") == "bad":
                    start["state"] = "Closed"
                if mode == "needs-cast" and not cast:
                    return {"result": "fault", "message": "the reset named no cast"}
                return {"result": "ok"}
            if op == "bye" or "instance" not in r:
                return {"result": "ok", "driver": "probe-" + mode}
            on = r["instance"]
            s = records.setdefault(on, {**start, "hours": start["row"].get(on + ".hours", 0 if mode == "fill" else 40)})
            if op == "observe":
                if mode == "create" and "self.id" not in r.get("given", {}):
                    return {"result": "ok", "state": "None"}
                return {"result": "ok", "state": s["state"], "fields": {"hours": s["hours"], "minutes": s["minutes"], "left": s["left"]}}
            if op == "perform":
                a = r["action"]
                if mode == "never-ask":
                    return {"result": "fault", "message": "the browser was asked"}
                if a == "create":
                    s["state"] = "Open"
                    return {"result": "done", "gives": {"self.id": "42"}}
                if s["state"] != "Open":
                    return {"result": "refused", "code": "not-open"}
                if a == "approve" and r["role"] != "lead":
                    return {"result": "refused", "code": "not-a-lead"}
                if mode == "fill" and (a == "fill") != (s["hours"] == 0):
                    return {"result": "refused", "code": "hours"}
                if a == "fill":
                    s["hours"] = 40
                    return {"result": "done"}
                # Bug on purpose, but for the mode "fill": hours == 0 is not refused.
                s["state"] = {"submit": "Submitted", "close": "Closed", "approve": "Approved", "stop": "Stopped", "spend": "Spent"}[a]
                if a == "stop":
                    s["minutes"] += int(r["args"]["elapsed"])
                return {"result": "done"}
            return {"result": "ok", "driver": "probe-" + mode}


        for line in sys.stdin:
            r = json.loads(line)
            print(json.dumps({"id": r["id"], **answer(r)}), flush=True)
            if r["op"] == "bye":
                break
        """";

    private const string Tickets = """
        model "tickets"
        actor "ann" role="user"
        machine "Ticket" {
            state "None" unborn=#true initial=#true
            state "Open"
            state "Closed" terminal=#true
            instance "t1"
            action "create" creates=#true {
                roles "user"
                move from="None" to="Open"
            }
            action "close" {
                roles "user"
                move from="Open" to="Closed"
            }
        }
        """;

    private const string TicketBinder = """
        binder "api" driver="python3 driver.py create" {
            performs "Ticket.*"
            observes "Ticket"
            bind "Ticket.create" { gives "self.id"; }
            bind "Ticket.close" { needs "self.id"; }
            bind "Ticket" { needs "self.id"; }
        }
        """;

    private const string Docs = """
        model "docs"
        actor "bob" role="user"
        machine "Doc" {
            state "Open" initial=#true
            state "Closed" terminal=#true
            instance "d1"
            action "close" {
                roles "user"
                move from="Open" to="Closed"
            }
        }
        """;

    private const string Sheets = """
        model "sheets"
        actor "ann" role="user"
        machine "Sheet" {
            state "Open" initial=#true
            state "Submitted" terminal=#true
            field "hours" type="int" min=0 max=60
            instance "s1" { set "hours" 40; }
            action "submit" {
                roles "user"
                requires "hours > 0"
                move from="Open" to="Submitted"
            }
        }
        """;

    private const string Purse = """
        model "purse"
        actor "ann" role="user"
        machine "Purse" {
            state "Open" initial=#true
            state "Spent" terminal=#true
            field "left" type="int" min=0 max=2
            instance "p1" { set "left" 2; }
            action "spend" {
                roles "user"
                requires "left > 0" bound=#true
                move from="Open" to="Spent"
            }
        }
        """;

    private const string Timer = """
        model "entries"
        actor "ann" role="user"
        machine "Entry" {
            state "Running" initial=#true
            state "Stopped" terminal=#true
            field "minutes" type="int" initial=0 bound=60
            instance "e1"
            action "stop" {
                roles "user"
                param "elapsed" type="int" default="25"
                move from="Running" to="Stopped"
                add "minutes" "param.elapsed"
            }
            invariant "not-negative" "minutes >= 0"
        }
        """;

    private static string Binder(string machine, string mode = "", string more = "") => $"binder \"api\" driver=\"python3 driver.py {mode}\" {{ performs \"{machine}.*\"; observes \"{machine}\"; }}\n{more}\n";

    /// <summary>Runs in a folder with the model, the driver, the binders and the rows; the commands follow each other there.</summary>
    private static async Task<List<(int Exit, string Out)>> In(string model, string binders, string? rows, params string[][] commands)
    {
        var here = Directory.GetCurrentDirectory();
        var dir = Directory.CreateTempSubdirectory("statewalk-passes-");
        var results = new List<(int, string)>();
        Directory.SetCurrentDirectory(dir.FullName);
        try
        {
            File.WriteAllText("model.kdl", model);
            File.WriteAllText("driver.py", Driver);
            File.WriteAllText("binders.kdl", binders);
            File.WriteAllText("other.kdl", binders.Replace("\"bad\"", "\"another\""));
            if (rows != null) File.WriteAllText("rows.json", rows);
            foreach (var c in commands) results.Add(await Cli(c));
        }
        finally
        {
            Directory.SetCurrentDirectory(here);
            dir.Delete(recursive: true);
        }
        return results;
    }

    /// <summary>With what is told on standard error too, where input errors go.</summary>
    private static async Task<(int, string)> Cli(string[] args)
    {
        var (stdout, stderr, written) = (Console.Out, Console.Error, new StringWriter());
        var all = TextWriter.Synchronized(written);
        Console.SetOut(all);
        Console.SetError(all);
        try
        {
            var exit = await Program.Main(args);
            return (exit, written.ToString());
        }
        finally
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
        }
    }

    private static readonly string[] Run = ["run", "model.kdl", "--binders", "binders.kdl", "--binder", "api", "--coverage", "c.json"];
    private static readonly string[] Place = ["place", "model.kdl", "c.json", "--binders", "binders.kdl"];

    private static bool Skipped => !OperatingSystem.IsLinux() || !TlcOwnershipTests.OnPath("python3");

    [Fact]
    public async Task An_id_a_step_gives_reaches_those_after_it()
    {
        if (Skipped) return;
        var r = Assert.Single(await In(Tickets, TicketBinder, null, Run));
        Assert.True(r.Exit == 0, r.Out);
    }

    [Fact]
    public async Task What_one_player_shows_is_not_checked_for_all()
    {
        if (Skipped) return;
        var r = await In(Docs, Binder("Doc", "bad-player", "cast \"bob\" \"good\" \"bad\""), null, Run, Place, ["place", "model.kdl", "c.json", "--binders", "other.kdl"]);
        Assert.Equal(1, r[0].Exit);
        Assert.Contains("not seen in the pass where bob is bad", r[0].Out);
        Assert.Contains("not seen in the pass where bob is bad", r[1].Out);
        // With other players the run says nothing any more.
        Assert.Contains("as it was declared before other.kdl changed: left out", r[2].Out);
    }

    [Fact]
    public async Task What_only_a_row_asks_is_told()
    {
        if (Skipped) return;
        var r = await In(Sheets, Binder("Sheet", more: "data \"rows.json\""), """[{"s1.hours": 40}, {"s1.hours": 0}]""", Run, Place);
        Assert.Equal(1, r[0].Exit);
        Assert.Contains("the product disagreed on what only a row of data asks: refusal", r[0].Out);
        Assert.Contains("the product disagreed on what only a row of data asks: refusal", r[1].Out);
    }

    /// <summary>With row 2 the cheaper binder gets to every submit, so there the other shows one of them only, as its wiring.</summary>
    [Fact]
    public async Task A_pass_answers_for_what_is_placed_in_it()
    {
        if (Skipped) return;
        var two = Sheets.Replace("instance \"s1\" { set \"hours\" 40; }", "instance \"s1\"\n    instance \"s2\"\n    action \"fill\" {\n        roles \"user\"\n        requires \"hours == 0\"\n        move from=\"Open\" to=\"Open\"\n        set \"hours\" 40\n    }");
        var binders = $"binder \"domain\" driver=\"python3 driver.py fill\" {{ performs \"Sheet.submit\"; observes \"Sheet\"; }}\n{Binder("Sheet", "fill", "data \"rows.json\"")}";
        var r = Assert.Single(await In(two, binders, """[{}, {"s1.hours": 40, "s2.hours": 40}]""", Run));
        Assert.True(r.Exit == 0, r.Out);
        Assert.DoesNotContain("not seen in the pass", r.Out);
    }

    [Fact]
    public async Task A_row_nothing_runs_with_is_told()
    {
        if (Skipped) return;
        var r = Assert.Single(await In(Purse, Binder("Purse", more: "data \"rows.json\""), """[{"p1.left": 2}, {"p1.left": 0}]""", Run));
        Assert.Contains("pass: row 2: no scenario runs with it, so nothing was checked", r.Out);
    }

    [Theory]
    [InlineData("""[{"S1.hours": 0}]""", "'S1.hours': the model has no such field or param")]
    [InlineData("""[{"s1.hours": 0, "s1.hours": 1}]""", "is not JSON")]
    public async Task A_slip_in_a_row_is_a_problem(string rows, string problem)
    {
        var r = Assert.Single(await In(Sheets, Binder("Sheet", more: "data \"rows.json\""), rows, Run));
        Assert.True(r.Exit == 2, r.Out);
        Assert.Contains(problem, r.Out);
    }

    [Fact]
    public async Task A_row_is_held_to_what_a_model_is()
    {
        var row = Assert.Single(await In(Timer, Binder("Entry", more: "data \"rows.json\""), """[{"e1.minutes": 5}]""", Run));
        Assert.True(row.Exit == 2, row.Out);
        Assert.Contains("row 1:", row.Out);
        Assert.Contains("so every value of it is tried", row.Out);
    }

    [Fact]
    public async Task Serve_takes_no_cast_not_even_of_one()
    {
        var r = Assert.Single(await In(Docs, Binder("Doc", "needs-cast", "cast \"bob\" \"owner\""), null, ["serve", "model.kdl", "--binders", "binders.kdl", "--binder", "api", "--only", "x"]));
        Assert.True(r.Exit == 2, r.Out);
        Assert.Contains("has casts or rows", r.Out);
    }

    [Theory]
    [InlineData("place \"refusal\" at=\"api\"", "which is part of a configuration")]
    [InlineData("place \"refusal\" at=\"server\"", "a configuration")]
    [InlineData("configuration \"late\" { use \"api\"; use \"page\" \"Doc.close\"; }", "'Doc.close' never gets to binder 'page'")]
    public void What_would_be_passed_over_is_a_problem(string line, string problem)
    {
        var text = $"{Binder("Doc")}{Binder("Doc").Replace("\"api\"", "\"page\"")}configuration \"server\" {{ use \"api\"; }}\n{line}\n";
        Assert.Contains(problem, string.Join("\n", Assert.Throws<ModelException>(() => BinderFile.Parse(text, "binders.kdl", ModelLoader.Parse(Docs, "m.kdl"))).Problems));
    }
}
