using System.Diagnostics;
using static Yeti.TimeStamping.Tests.ClockAndCertificateTests;

namespace Yeti.TimeStamping.Tests;

public sealed class InstallerTests
{
    [Fact]
    public Task PowerShellInstallerSelectsCertificatesAndPreservesConfiguration() => Run("pwsh");

    [WindowsFact]
    public Task WindowsPowerShellInstallerSupportsWindowsPowerShell51() => Run("powershell");

    private static async Task Run(string executable)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "tools", "Install-YetiTsa.ps1")))
            root = root.Parent ?? throw new InvalidOperationException("Cannot find the installer.");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.Environment.Remove("PSModulePath");
        foreach (var argument in new[]
        {
            "-NoProfile", "-NonInteractive", "-File",
            Path.Combine(root.FullName, "tests", "Yeti.TimeStamping.Tests", "Install-YetiTsa.Tests.ps1")
        })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start installer tests.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { process.Kill(entireProcessTree: true); throw; }
        Assert.True(process.ExitCode == 0, await stdout + await stderr);
    }
}
