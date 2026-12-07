using System.Diagnostics;
using System.Reflection;
using Yeti.TimeStamping.ClockMonitor;

namespace Yeti.TimeStamping.Tests;

public sealed class VersioningTests
{
    [Fact]
    public void BuiltComponentsExposeProductAndCompatibleAssemblyVersions()
    {
        var assemblies = new[] { typeof(Program).Assembly, typeof(ClockMonitorWorker).Assembly };
        foreach (var assembly in assemblies)
        {
            var product = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
            Assert.Matches(@"^[1-9][0-9]*\.[0-9]{10}(?:-[0-9A-Za-z-]+)?$", product);
            var numeric = assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()!.Version;
            Assert.Equal(numeric, assembly.GetName().Version!.ToString());
            Assert.Equal(product.Split('.')[0], numeric.Split('.')[0]);
        }
        Assert.Equal(assemblies[0].GetName().Version!.Major, assemblies[1].GetName().Version!.Major);
    }

    [Fact]
    public async Task ComponentCountersAdvanceIndependentlyAndResetAtUtcDayChange()
    {
        var directory = Directory.CreateTempSubdirectory("Yeti.TimeStamping.Version.Tests.");
        try
        {
            Assert.Equal("1.2026120601-dev", (await Generate(directory.FullName, "server", "20261206")).Product);
            Assert.Equal("1.2026120602-dev", (await Generate(directory.FullName, "server", "20261206")).Product);
            Assert.Equal("1.2026120601-dev", (await Generate(directory.FullName, "clock-monitor", "20261206")).Product);
            Assert.Equal("1.2026120701-dev", (await Generate(directory.FullName, "server", "20261207")).Product);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("main", "2.2026120607")]
    [InlineData("dev", "2.2026120607-dev")]
    [InlineData("feature/certificate-ui", "2.2026120607-feature-certificate-ui")]
    public async Task SharedMajorAndBranchSuffixPreserveExactProductVersion(string branch, string expected)
    {
        var directory = Directory.CreateTempSubdirectory("Yeti.TimeStamping.Version.Tests.");
        try
        {
            foreach (var component in new[] { "server", "clock-monitor" })
            {
                var result = await Generate(directory.FullName, component, "20261206", branch, "07", "2");
                Assert.Equal(expected, result.Product);
                Assert.Equal("2.2026.1206.7", result.Numeric);
                Assert.False(File.Exists(Path.Combine(directory.FullName, component + ".txt")));
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("20261206|99")]
    [InlineData("invalid-state")]
    public async Task ExhaustedOrMalformedCountersFailWithoutChangingPersistedState(string content)
    {
        var directory = Directory.CreateTempSubdirectory("Yeti.TimeStamping.Version.Tests.");
        var state = Path.Combine(directory.FullName, "server.txt");
        try
        {
            await File.WriteAllTextAsync(state, content);
            var result = await Generate(directory.FullName, "server", "20261206", expectSuccess: false);
            Assert.NotEqual(0, result.ExitCode);
            Assert.Equal(content, await File.ReadAllTextAsync(state));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ConcurrentComponentBuildsCannotAllocateTheSameCounter()
    {
        var directory = Directory.CreateTempSubdirectory("Yeti.TimeStamping.Version.Tests.");
        try
        {
            var results = await Task.WhenAll(
                Generate(directory.FullName, "server", "20261206"),
                Generate(directory.FullName, "server", "20261206"));
            Assert.Equal(new[] { "1.2026120601-dev", "1.2026120602-dev" },
                results.Select(result => result.Product).Order().ToArray());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("00")]
    [InlineData("100")]
    [InlineData("7")]
    public async Task SuppliedCountersMustBeInTheTwoDigitRange(string counter)
    {
        var directory = Directory.CreateTempSubdirectory("Yeti.TimeStamping.Version.Tests.");
        try
        {
            var result = await Generate(directory.FullName, "server", "20261206",
                counter: counter, expectSuccess: false);
            Assert.NotEqual(0, result.ExitCode);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task<VersionResult> Generate(string stateDirectory, string component, string date,
        string branch = "dev", string? counter = null, string major = "1", bool expectSuccess = true)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Directory.Build.targets")))
            root = root.Parent ?? throw new InvalidOperationException("Cannot locate the versioning targets.");
        var output = Path.Combine(stateDirectory, Guid.NewGuid().ToString("N") + ".txt");
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = root.FullName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.Environment.Remove("ServerBuildCounter");
        start.Environment.Remove("MonitorBuildCounter");
        start.Environment.Remove("BuildCounter");
        foreach (var argument in new[]
        {
            "msbuild", Path.Combine(root.FullName, "tools", "Version.proj"), "-nologo", "-t:WriteVersion",
            $"-p:VersionComponent={component}", $"-p:BuildDate={date}", $"-p:BuildBranch={branch}",
            $"-p:VersionMajor={major}", $"-p:BuildVersionStateDirectory={stateDirectory}",
            $"-p:VersionResultPath={output}"
        })
            start.ArgumentList.Add(argument);
        if (counter is not null)
            start.ArgumentList.Add($"-p:BuildCounter={counter}");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start the versioning build.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
        var log = await stdout + await stderr;
        if (!expectSuccess)
            return new VersionResult(process.ExitCode, "", "");
        Assert.True(process.ExitCode == 0, log);
        var lines = await File.ReadAllLinesAsync(output);
        Assert.Equal(2, lines.Length);
        return new VersionResult(process.ExitCode, lines[0], lines[1]);
    }

    private sealed record VersionResult(int ExitCode, string Product, string Numeric);
}
