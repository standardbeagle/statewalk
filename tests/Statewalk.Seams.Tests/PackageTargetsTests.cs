using System.Diagnostics;
using System.Security;

namespace Statewalk.Seams.Tests;

/// <summary>
/// The targets a consumer's build imports, run by MSBuild over a stand-in for the SDK's ResolvePackageAssets: which
/// builds copy the package's assembly to their output.
/// </summary>
public sealed class PackageTargetsTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("statewalk-seams-targets-");

    public void Dispose() => _dir.Delete(recursive: true);

    [Theory]
    [InlineData("", false)]
    [InlineData("<StatewalkSeams>true</StatewalkSeams>", true)]
    // The absence test's own project (statewalk#8): without the assembly, SeamsAbsence cannot be loaded.
    [InlineData("<IsTestProject>true</IsTestProject>", true)]
    [InlineData("<IsTestingPlatformApplication>true</IsTestingPlatformApplication>", true)]
    [InlineData("<IsTestProject>false</IsTestProject>", false)]
    public async Task Only_a_seams_build_and_a_test_project_get_the_assembly(string property, bool copied)
    {
        var project = Path.Combine(_dir.FullName, "consumer.proj");
        await File.WriteAllTextAsync(project, $"""
            <Project>
              <PropertyGroup>{property}</PropertyGroup>
              <Target Name="ResolvePackageAssets">
                <ItemGroup>
                  <RuntimeCopyLocalItems Include="Statewalk.Seams.dll" NuGetPackageId="Statewalk.Seams" />
                  <RuntimeCopyLocalItems Include="Other.dll" NuGetPackageId="Other" />
                </ItemGroup>
              </Target>
              <Import Project="{SecurityElement.Escape(Path.Combine(AppContext.BaseDirectory, "Statewalk.Seams.targets"))}" />
              <Target Name="Show" DependsOnTargets="ResolvePackageAssets">
                <Message Importance="high" Text="copied: @(RuntimeCopyLocalItems, ' ')" />
              </Target>
            </Project>
            """);
        using var msbuild = Process.Start(new ProcessStartInfo("dotnet", ["msbuild", project, "-nologo", "-t:Show", "-nodeReuse:false"])
        {
            RedirectStandardOutput = true,
        })!;
        var output = await msbuild.StandardOutput.ReadToEndAsync();
        await msbuild.WaitForExitAsync();

        Assert.True(msbuild.ExitCode == 0, output);
        Assert.Contains(copied ? "copied: Statewalk.Seams.dll Other.dll" : "copied: Other.dll", output);
    }
}
