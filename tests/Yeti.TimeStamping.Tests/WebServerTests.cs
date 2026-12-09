using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Yeti.TimeStamping.Server;

namespace Yeti.TimeStamping.Tests;

public sealed class WebServerTests
{
    [Fact]
    public void TlsAutomaticallyChoosesLatestValidCertificateButHonorsExplicitThumbprint()
    {
        var now = DateTimeOffset.UtcNow;
        using var shortCertificate = TlsCertificate(now.AddDays(-1), now.AddDays(2));
        using var longCertificate = TlsCertificate(now.AddDays(-1), now.AddDays(10));
        using var futureCertificate = TlsCertificate(now.AddDays(1), now.AddDays(100));
        using var expiredCertificate = TlsCertificate(now.AddDays(-2), now.AddDays(-1));
        using var publicOnly = X509CertificateLoader.LoadCertificate(longCertificate.RawData);
        using var tsa = new TestSigner();
        var certificates = new[] { shortCertificate, futureCertificate, expiredCertificate, publicOnly, tsa.Certificate, longCertificate };
        Assert.Same(longCertificate, TlsCertificateLoader.SelectCertificate(certificates, null, now));
        Assert.Same(longCertificate, TlsCertificateLoader.SelectCertificate(certificates, "", now));
        Assert.Same(shortCertificate, TlsCertificateLoader.SelectCertificate(certificates, shortCertificate.Thumbprint.ToLowerInvariant(), now));
        Assert.Throws<InvalidOperationException>(() => TlsCertificateLoader.SelectCertificate(certificates, new string('0', 40), now));
        Assert.Throws<InvalidOperationException>(() => TlsCertificateLoader.SelectCertificate(certificates, tsa.Certificate.Thumbprint, now));
        Assert.Throws<InvalidOperationException>(() => TlsCertificateLoader.SelectCertificate([futureCertificate, expiredCertificate, publicOnly], null, now));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(65535, true)]
    [InlineData(65536, false)]
    public void WebPortValidationEnforcesTcpPortRange(int port, bool valid) =>
        Assert.Equal(valid, WebServerOptions.IsValid(new WebServerOptions { Port = port }));

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void EmptyPageTitleIsRejected(string title) =>
        Assert.False(WebServerOptions.IsValid(new() { PageTitle = title }));

    [Theory]
    [InlineData("relative.png")]
    [InlineData(@"\\server\share\background.png")]
    [InlineData("https://images.example.test/background.png")]
    public void BackgroundImageMustUseAnAbsoluteLocalPath(string path) =>
        Assert.False(WebServerOptions.IsValid(new() { BackgroundImagePath = path }));

    [Fact]
    public void BackgroundImageMustExistAndMustNotPublishConfigurationFiles()
    {
        var directory = Directory.CreateTempSubdirectory("Yeti.Background.Options.Tests.");
        try
        {
            var configuration = Path.Combine(directory.FullName, "appsettings.json");
            File.WriteAllText(configuration, "{\"private\":true}");
            Assert.False(WebServerOptions.IsValid(new() { BackgroundImagePath = configuration }));
            Assert.False(WebServerOptions.IsValid(new()
            {
                BackgroundImagePath = Path.Combine(directory.FullName, "missing.png")
            }));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("relative.png")]
    [InlineData(@"\\server\share\logo.png")]
    public void HeaderLogoMustUseAnAbsoluteLocalPath(string path) =>
        Assert.False(WebServerOptions.IsValid(new() { HeaderLogoPath = path }));

    [Theory]
    [InlineData("red")]
    [InlineData("#12345")]
    [InlineData("#fff;} body{display:none")]
    [InlineData("")]
    public void BackgroundColorMustBeHex(string color) =>
        Assert.False(WebServerOptions.IsValid(new() { BackgroundColor = color }));

    [Theory]
    [InlineData("#101927", "color-scheme:dark")]
    [InlineData("#eaf4ff", "color-scheme:light")]
    [InlineData("#fff", "color-scheme:light")]
    [InlineData("#E8EEF4", "color-scheme:light")]
    public void ThemeUsesConfiguredColorAndMatchingPalette(string color, string scheme)
    {
        var css = new WebServerOptions { BackgroundColor = color }.ToThemeCss();
        Assert.Contains($"--bg:{color};", css);
        Assert.Contains(scheme, css);
    }

    [Fact]
    public void HttpsIsRequiredUnlessHttpIsExplicitlyConfigured()
    {
        Assert.Throws<InvalidOperationException>(() => new WebServerOptions().ConfigureEndpoints(new(), null));
        Assert.False(WebServerOptions.IsValid(new() { Protocol = "ftp" }));
        Assert.False(WebServerOptions.IsValid(new() { CertificateThumbprint = "invalid" }));
        Assert.False(WebServerOptions.IsValid(new() { ListenAddress = "not-an-address" }));
    }

    [Theory]
    [InlineData("http")]
    [InlineData("https")]
    public async Task WebServerUsesConfiguredPortAndOnlyTheExplicitProtocol(string protocol)
    {
        var port = FreePort();
        var legacyPort = FreePort();
        while (legacyPort == port)
            legacyPort = FreePort();
        var settings = new WebServerOptions { Protocol = protocol, Port = port, ListenAddress = "127.0.0.1" };
        CngKey? persistedKey = null;
        if (OperatingSystem.IsWindows() && protocol == "https")
            persistedKey = CngKey.Create(CngAlgorithm.Rsa, $"Yeti.TimeStamping.Tls.Tests.{Guid.NewGuid():N}",
                new CngKeyCreationParameters
                {
                    Parameters = { new CngProperty("Length", BitConverter.GetBytes(2048), CngPropertyOptions.None) }
                });
        try
        {
            using var certificate = protocol == "https"
                ? TlsCertificate(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), persistedKey) : null;
            var builder = WebApplication.CreateBuilder();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Kestrel:Endpoints:Legacy:Url"] = $"http://127.0.0.1:{legacyPort}"
            });
            builder.WebHost.ConfigureKestrel(options => settings.ConfigureEndpoints(options, certificate));
            await using var app = builder.Build();
            app.MapGet("/health/live", () => "alive");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await app.StartAsync(timeout.Token);
            try
            {
                using var handler = new HttpClientHandler
                {
                    UseProxy = false,
                    ServerCertificateCustomValidationCallback = (_, remote, _, _) =>
                        remote is not null && certificate is not null && remote.RawData.SequenceEqual(certificate.RawData)
                };
                using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
                var address = $"{protocol}://127.0.0.1:{port}";
                Assert.Equal(address, Assert.Single(app.Urls));
                Assert.Equal("alive", await client.GetStringAsync(address + "/health/live", timeout.Token));
                await Assert.ThrowsAsync<HttpRequestException>(() =>
                    client.GetStringAsync($"http://127.0.0.1:{legacyPort}/health/live", timeout.Token));
            }
            finally { await app.StopAsync(timeout.Token); }
        }
        finally
        {
            if (OperatingSystem.IsWindows())
            {
                persistedKey?.Delete();
                persistedKey?.Dispose();
            }
        }
    }

    [Fact]
    public async Task DefaultListenerAcceptsIpv4AndAvailableIpv6()
    {
        var settings = new WebServerOptions { Protocol = "http", Port = FreePort() };
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(options => settings.ConfigureEndpoints(options, null));
        await using var app = builder.Build();
        app.MapGet("/health/live", () => "alive");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await app.StartAsync(timeout.Token);
        try
        {
            using var handler = new HttpClientHandler { UseProxy = false };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
            Assert.Equal("alive", await client.GetStringAsync($"http://127.0.0.1:{settings.Port}/health/live", timeout.Token));
            if (Socket.OSSupportsIPv6)
                Assert.Equal("alive", await client.GetStringAsync($"http://[::1]:{settings.Port}/health/live", timeout.Token));
        }
        finally { await app.StopAsync(timeout.Token); }
    }

    private static X509Certificate2 TlsCertificate(DateTimeOffset before, DateTimeOffset after, CngKey? persistedKey = null)
    {
        using var rsa = OperatingSystem.IsWindows() && persistedKey is not null ? new RSACng(persistedKey) : RSA.Create(2048);
        var request = new CertificateRequest("CN=tls.example.test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("tls.example.test");
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        return request.CreateSelfSigned(before, after);
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
