using Statewalk.Tlc;

namespace Statewalk.Tests;

/// <summary>Several TLC runs may start on an empty cache at once: each has to end up with the whole jar.</summary>
public class TlcJarTests
{
    [Fact]
    public async Task Runs_that_fetch_the_jar_at_the_same_time_do_not_take_each_other_s_file()
    {
        const int runs = 16;
        var cache = Directory.CreateTempSubdirectory("statewalk-jar-");
        try
        {
            var content = new byte[4 * 1024 * 1024];
            Random.Shared.NextBytes(content);
            var fetching = 0;
            var all = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            // Nobody gets the bytes before everybody has asked for them, so every run finds the cache empty.
            async Task<byte[]> Fetch()
            {
                if (Interlocked.Increment(ref fetching) == runs) all.SetResult();
                await all.Task;
                return content;
            }
            async Task<bool> Run() => (await File.ReadAllBytesAsync(await TlcRunner.EnsureJarAsync(cache.FullName, null, Fetch))).AsSpan().SequenceEqual(content);

            var whole = await Task.WhenAll(Enumerable.Range(0, runs).Select(_ => Task.Run(Run)));

            Assert.All(whole, Assert.True);
            Assert.Equal($"tla2tools-{TlcRunner.TlaToolsVersion}.jar", Assert.Single(Directory.GetFiles(cache.FullName).Select(Path.GetFileName)));
        }
        finally
        {
            cache.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task A_fetch_that_fails_leaves_nothing_in_the_cache()
    {
        var cache = Directory.CreateTempSubdirectory("statewalk-jar-");
        try
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => TlcRunner.EnsureJarAsync(cache.FullName, null, () => throw new HttpRequestException("no network")));
            Assert.Empty(Directory.GetFiles(cache.FullName));
        }
        finally
        {
            cache.Delete(recursive: true);
        }
    }
}
