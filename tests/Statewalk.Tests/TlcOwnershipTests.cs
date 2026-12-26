using Statewalk.Model;
using Statewalk.Tlc;

namespace Statewalk.Tests;

/// <summary>
/// TLC runs as the caller (statewalk#6): a container that ran as root left <c>&lt;out&gt;/states/</c> behind after a
/// violation, owned by root, so the caller could not remove its own output, and a test runner's teardown failed on it.
/// </summary>
public class TlcOwnershipTests
{
    [Fact]
    public void The_container_runs_as_the_caller_and_keeps_TLC_s_state_off_the_mount()
    {
        var argv = TlcRunner.DockerArgs("/out", "/jar/tla2tools.jar", TlcRunner.DefaultImage, "Order", user: "1000:1000", runId: "r1");
        Assert.Equal("1000:1000", argv[argv.IndexOf("--user") + 1]);
        Assert.Equal("/tmp/tlc", argv[argv.IndexOf("-metadir") + 1]);
        Assert.Contains("tman.run=r1", argv);
    }

    [Fact]
    public void The_container_s_memory_is_limited_and_Java_s_heap_is_half_of_it()
    {
        var argv = TlcRunner.DockerArgs("/out", "/jar/tla2tools.jar", TlcRunner.DefaultImage, "Order", user: null, runId: "r1");
        Assert.Equal(("1024m", "1024m"), (argv[argv.IndexOf("--memory") + 1], argv[argv.IndexOf("--memory-swap") + 1]));
        Assert.Equal("-Xmx512m", argv[argv.IndexOf("java") + 1]);

        argv = TlcRunner.DockerArgs("/out", "/jar/tla2tools.jar", TlcRunner.DefaultImage, "Order", user: null, runId: "r1", memoryMb: 3072);
        Assert.Equal(("3072m", "3072m"), (argv[argv.IndexOf("--memory") + 1], argv[argv.IndexOf("--memory-swap") + 1]));
        Assert.Equal("-Xmx1536m", argv[argv.IndexOf("java") + 1]);
    }

    [Theory]
    [InlineData("1536m", 1536)]
    [InlineData("2g", 2048)]
    [InlineData("2G", 2048)]
    [InlineData("256m", 256)]
    [InlineData("255m", null)]
    [InlineData("2", null)]
    [InlineData("-2g", null)]
    [InlineData("1.5g", null)]
    [InlineData("4000000g", null)]
    [InlineData("g", null)]
    [InlineData("", null)]
    public void A_size_is_a_number_of_megabytes_or_gigabytes(string text, int? mb) => Assert.Equal(mb, TlcRunner.MemoryMb(text));

    [Theory]
    [InlineData("TLC2 Version 2.19\nError: Java ran out of memory.  Running Java with a larger memory allocation pool\n", 1)]
    [InlineData("TLC2 Version 2.19\nProgress(9): 1,000 states generated\n", 137)]
    [InlineData("TLC2 Version 2.19\nException in thread \"main\" java.lang.OutOfMemoryError: Java heap space\n", 1)]
    public void A_run_that_was_short_of_memory_says_how_to_give_it_more(string output, int exit)
    {
        var result = TlcRunner.Parse(output, exit);
        Assert.False(result.Completed);
        Assert.Contains("--memory", TlcRunner.Report(result));
    }

    // Through docker: a model whose invariant breaks, the case that left root-owned state behind.
    [Fact]
    public async Task After_a_violation_every_file_TLC_left_is_the_caller_s()
    {
        if (!OperatingSystem.IsLinux() || !OnPath("docker")) return;
        var model = ModelLoader.Parse("""
            model "broken"
            actor "a" role="owner"
            machine "Lamp" {
                state "Off" initial=#true
                state "On"
                instance "l1"
                action "turn_on" {
                    move from="Off" to="On"
                    roles "owner"
                }
            }
            invariant "never-on" "count(Lamp, On) == 0"
            """, "broken.kdl");
        var output = Directory.CreateTempSubdirectory("statewalk-tlc-owner-");
        try
        {
            var result = await TlcRunner.RunAsync(model, output.FullName);

            Assert.NotEmpty(result.Findings);
            var uid = Statewalk.Tlc.TlcRunner.CallerUser()!.Split(':')[0];
            foreach (var entry in Directory.EnumerateFileSystemEntries(output.FullName, "*", SearchOption.AllDirectories))
                Assert.True(new FileInfo(entry).UnixFileMode.HasFlag(UnixFileMode.UserWrite) && Owner(entry) == uid, $"{entry} is owned by uid {Owner(entry)}, not the caller's {uid}");
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }

    private static string Owner(string path)
    {
        using var stat = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("stat", ["-c", "%u", path]) { RedirectStandardOutput = true })!;
        var owner = stat.StandardOutput.ReadToEnd().Trim();
        stat.WaitForExit();
        return owner;
    }

    internal static bool OnPath(string program) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Any(d => File.Exists(Path.Combine(d, program)));
}
