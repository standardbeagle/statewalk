using System.Diagnostics;
using System.Globalization;
using System.Text;
using Statewalk.Bench;
using Statewalk.Driver;

// What statewalk takes, against the least the same work can take on the same machine at the same moment (docs/performance.md).
//   dotnet run --project bench/Statewalk.Bench -c Release [-- [--runs N] [--only check|gen|run|batch] [--tool PATH] [--large N]]
// The other commands are the programs it starts: the bare ones that are the limits, and the driver.
switch (args.FirstOrDefault())
{
    case "bare-start":
        // What a check or a gen of a small model cannot do without: start, read the model, write the files.
        _ = File.ReadAllText(args[1]);
        foreach (var f in Directory.GetFiles(args[2])) File.WriteAllBytes(Path.Combine(args[3], Path.GetFileName(f)), new byte[new FileInfo(f).Length]);
        Console.WriteLine("done");
        return 0;
    case "bare-check":
        Console.WriteLine(new Grid(int.Parse(args[1], CultureInfo.InvariantCulture)).Check());
        return 0;
    case "bare-gen":
        new Grid(int.Parse(args[1], CultureInfo.InvariantCulture)).Gen(args[2], args[3]);
        Console.WriteLine("done");
        return 0;
    case "bare-run":
        return Bare.Run(args[1], args[2..]);
    case "driver":
        var wait = args.SkipWhile(a => a != "--wait-us").Skip(1).FirstOrDefault() is { } us ? TimeSpan.FromMicroseconds(int.Parse(us, CultureInfo.InvariantCulture)) : TimeSpan.Zero;
        var input = args.SkipWhile(a => a != "--record").Skip(1).FirstOrDefault() is { } record ? new Recording(record) : null;
        return await DriverHost.RunAsync(new GridDriver(args.Contains("--observe-all"), wait), input);
    default:
        return new Measurement(args).Run();
}

internal static class Bare
{
    /// <summary>Sends a driver the requests of a run, one at a time, and reads each answer: nothing but the pipe and the driver.</summary>
    public static int Run(string requests, string[] driver)
    {
        var lines = File.ReadAllLines(requests).Select(l => Encoding.UTF8.GetBytes(l + "\n")).ToArray();
        using var p = Process.Start(new ProcessStartInfo(driver[0], driver[1..]) { RedirectStandardInput = true, RedirectStandardOutput = true })!;
        var (to, from) = (p.StandardInput.BaseStream, p.StandardOutput.BaseStream);
        var buffer = new byte[1 << 16];
        foreach (var line in lines)
        {
            to.Write(line);
            to.Flush();
            int n;
            do n = from.Read(buffer);
            while (n > 0 && buffer[n - 1] != '\n');
            if (n == 0) return 1;
        }
        p.WaitForExit();
        return p.ExitCode;
    }
}

/// <summary>The driver's input, which also goes to a file.</summary>
internal sealed class Recording(string path) : TextReader
{
    private readonly StreamReader _in = new(Console.OpenStandardInput(), new UTF8Encoding(false));
    private readonly StreamWriter _to = new(path);

    public override async ValueTask<string?> ReadLineAsync(CancellationToken ct)
    {
        var line = await _in.ReadLineAsync(ct);
        if (line == null) await _to.DisposeAsync();
        else
        {
            await _to.WriteLineAsync(line);
            if (line.Contains("\"op\":\"bye\"")) await _to.FlushAsync(ct);
        }
        return line;
    }
}
