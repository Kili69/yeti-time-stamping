using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using Microsoft.Extensions.Logging.Abstractions;
using Yeti.TimeStamping.Server;

namespace Yeti.TimeStamping.Tests;

public sealed class OpenSslInteroperabilityTests
{
    [Theory]
    [InlineData("SHA256", true)]
    [InlineData("SHA384", true)]
    [InlineData("SHA512", true)]
    [InlineData("SHA256", false)]
    [InlineData("SHA384", false)]
    [InlineData("SHA512", false)]
    public async Task OpenSslVerifiesTimestampAndRejectsTamperedData(string algorithm, bool includeCertificate)
    {
        using var signer = new TestSigner();
        var authority = new TimestampAuthority(signer, new TestClock(), TestSettings.Options,
            NullLogger<TimestampAuthority>.Instance);
        var data = "OpenSSL interoperability test"u8.ToArray();
        var request = Rfc3161TimestampRequest.CreateFromData(data, new HashAlgorithmName(algorithm),
            nonce: RandomNumberGenerator.GetBytes(16), requestSignerCertificates: includeCertificate);
        var directory = Path.Combine(Path.GetTempPath(), "timestamping-interop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(directory, "request.tsq"), request.Encode());
            await File.WriteAllBytesAsync(Path.Combine(directory, "response.tsr"),
                await authority.RespondAsync(request.Encode(), default));
            await File.WriteAllTextAsync(Path.Combine(directory, "tsa.pem"), signer.Certificate.ExportCertificatePem());
            await File.WriteAllBytesAsync(Path.Combine(directory, "tampered.bin"), "tampered"u8.ToArray());
            var valid = await RunOpenSslAsync(directory, "ts", "-verify", "-queryfile", "request.tsq",
                "-in", "response.tsr", "-CAfile", "tsa.pem", "-untrusted", "tsa.pem");
            Assert.True(valid.ExitCode == 0, valid.Output);
            Assert.Contains("Verification: OK", valid.Output);
            var invalid = await RunOpenSslAsync(directory, "ts", "-verify", "-data", "tampered.bin",
                "-in", "response.tsr", "-CAfile", "tsa.pem", "-untrusted", "tsa.pem");
            Assert.NotEqual(0, invalid.ExitCode);
            Assert.Contains("message imprint mismatch", invalid.Output);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task<(int ExitCode, string Output)> RunOpenSslAsync(string directory, params string[] arguments)
    {
        var gitOpenSsl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Git", "usr", "bin", "openssl.exe");
        var startInfo = new ProcessStartInfo
        {
            FileName = OperatingSystem.IsWindows() && File.Exists(gitOpenSsl) ? gitOpenSsl : "openssl",
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("OpenSSL 3 is required for interoperability tests.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var error = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
        return (process.ExitCode, await output + await error);
    }
}
