using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Yeti.TimeStamping.Server;

namespace Yeti.TimeStamping.Tests;

public sealed class ServerFactory(int permits = 60) : WebApplicationFactory<Program>
{
    private readonly ConcurrentBag<string> logDirectories = [];
    public TestSigner Signer { get; } = new();
    public TestClock Clock { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var logDirectory = Path.Combine(Path.GetTempPath(), $"Yeti.Http.Tests.{Guid.NewGuid():N}");
        logDirectories.Add(logDirectory);
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Timestamping:PolicyOid"] = TestSettings.Policy,
                ["Timestamping:RequestsPerMinute"] = permits.ToString(),
                ["Logging:File:Path"] = Path.Combine(logDirectory, "server.log")
            }));
        builder.ConfigureServices(services =>
        {
            services.AddSingleton<IStartupFilter, TestClientAddressFilter>();
            services.RemoveAll<ITimestampSigner>();
            services.RemoveAll<ITimestampClock>();
            services.AddSingleton<ITimestampSigner>(Signer);
            services.AddSingleton<ITimestampClock>(Clock);
        });
    }

    public HttpClient Client(string? address = null)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        if (address is not null)
            client.DefaultRequestHeaders.Add("X-Test-Client-IP", address);
        return client;
    }

    public string ReadLog()
    {
        var path = Services.GetRequiredService<IConfiguration>()["Logging:File:Path"]
            ?? throw new InvalidOperationException("The test log path is missing.");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public sealed class TestClientAddressFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = context.Request.Headers.TryGetValue("X-Test-Client-IP", out var address)
                    ? IPAddress.Parse(address.ToString()) : IPAddress.Loopback;
                return nextMiddleware();
            });
            next(app);
        };
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            Signer.Dispose();
            foreach (var directory in logDirectories)
                if (Directory.Exists(directory))
                    Directory.Delete(directory, recursive: true);
        }
    }
}

public sealed class HttpTests
{
    [Fact]
    public async Task HostSettingsDoNotOverrideFileConfiguration()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.UseSetting("Timestamping:RequestsPerMinute", "-1");
            builder.UseSetting("AllowedHosts", "not-localhost.invalid");
            builder.ConfigureServices(services => services.AddSingleton<IStartupFilter, ServerFactory.TestClientAddressFilter>());
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });
        using var response = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(factory.Services.GetRequiredService<IOptions<TsaOptions>>().Value.RequestsPerMinute > 0);
    }

    private static ByteArrayContent Query(byte[]? bytes = null)
    {
        var content = new ByteArrayContent(bytes ?? Rfc3161TimestampRequest.CreateFromData(
            "HTTP test"u8.ToArray(), HashAlgorithmName.SHA256, requestSignerCertificates: true).Encode());
        content.Headers.ContentType = new("application/timestamp-query");
        return content;
    }

    [Theory]
    [InlineData("SHA256", "SHA-256", true)]
    [InlineData("SHA384", "SHA-384", true)]
    [InlineData("SHA512", "SHA-512", true)]
    [InlineData("SHA256", "SHA-256", false)]
    public async Task AnonymousTimestampIsBinaryAndValid(string algorithm, string algorithmLabel, bool includeCertificate)
    {
        using var factory = new ServerFactory();
        using var client = factory.Client();
        var request = Rfc3161TimestampRequest.CreateFromData("HTTP test"u8.ToArray(),
            new HashAlgorithmName(algorithm), requestSignerCertificates: includeCertificate);
        using var response = await client.PostAsync("/tsa", Query(request.Encode()));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/timestamp-reply", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        var token = request.ProcessResponse(await response.Content.ReadAsByteArrayAsync(), out _);
        Assert.True(token.VerifySignatureForData("HTTP test"u8.ToArray(), out _,
            new System.Security.Cryptography.X509Certificates.X509Certificate2Collection(factory.Signer.Certificate)));
        Assert.Equal(1, factory.Signer.SignatureCount);
        var issued = Assert.Single(factory.ReadLog().Split(Environment.NewLine),
            line => line.Contains("[2100]", StringComparison.Ordinal));
        Assert.Contains("Yeti.TimeStamping.Server.TimestampAuthority[2100] Timestamp response issued.", issued);
        Assert.Contains($"Hash algorithm: {algorithmLabel};", issued);
        Assert.Contains($"message imprint: {Convert.ToHexString(request.GetMessageHash().Span)};", issued);
        var issuanceTime = DateTimeOffset.FromUnixTimeMilliseconds(factory.Clock.Now.ToUnixTimeMilliseconds());
        Assert.InRange((token.TokenInfo.Timestamp - issuanceTime).Ticks, -1, 1);
        Assert.Contains($"TSA time (UTC): {issuanceTime.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)}.", issued);
    }

    [Fact]
    public void ServerLifecycleHasDedicatedEventIds()
    {
        var logs = new RecordingLoggerProvider();
        using var factory = new ServerFactory();
        using (var configured = factory.WithWebHostBuilder(builder =>
            builder.ConfigureLogging(logging => logging.AddProvider(logs))))
        {
            using var client = configured.CreateClient();
            Assert.Single(logs.Logger.Entries, entry => entry.Level == LogLevel.Information && entry.EventId.Id == 2000);
            Assert.DoesNotContain(logs.Logger.Entries, entry => entry.EventId.Id == 2001);
        }
        Assert.Single(logs.Logger.Entries, entry => entry.Level == LogLevel.Information && entry.EventId.Id == 2001);
    }

    [Fact]
    public async Task HomeAndLivenessAreAnonymousAndAdministrationIsRemoved()
    {
        using var factory = new ServerFactory();
        using var client = factory.Client();
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("de-DE");
        var home = await client.GetStringAsync("/");
        Assert.Contains("POST /tsa", home);
        Assert.Contains("--data-binary \"@request.tsq\"", home);
        Assert.Contains("CN=Test TSA", home);
        Assert.Contains(factory.Signer.Certificate.Thumbprint, home);
        Assert.Contains("NotAfter (UTC)", home);
        Assert.Contains(TestSettings.Policy, home);
        Assert.Contains("signtool timestamp /tr http://localhost:5167/tsa /td SHA256", home);
        Assert.Contains("Version " + typeof(Program).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion, home);
        Assert.Contains("<footer", home);
        Assert.DoesNotContain("class=\"site-background\"", home);
        Assert.DoesNotContain("class=\"header-logo\"", home);
        Assert.Contains("class=\"header-clock\"", home);
        Assert.Contains("id=\"clock-utc\"", home);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/header-logo")).StatusCode);
        using var theme = await client.GetAsync("/theme.css");
        Assert.Equal("text/css", theme.Content.Headers.ContentType!.MediaType);
        Assert.Contains("--bg:#eaf4ff;", await theme.Content.ReadAsStringAsync());
        Assert.Contains("href=\"#certificate\"", home);
        Assert.Contains("id=\"policy\"", home);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/images/clock-stamp.svg")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/clock.js")).StatusCode);
        using var scriptPage = await client.GetAsync("/");
        Assert.Contains("script-src 'self'", scriptPage.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/background-image")).StatusCode);
        Assert.Contains("src=\"/images/yeti-logo.png\"", home);
        Assert.DoesNotContain("privater Schluessel", home);
        using var logo = await client.GetAsync("/images/yeti-logo.png");
        Assert.Equal(HttpStatusCode.OK, logo.StatusCode);
        Assert.Equal("image/png", logo.Content.Headers.ContentType!.MediaType);
        using var page = await client.GetAsync("/");
        Assert.Contains("img-src 'self'", page.Headers.GetValues("Content-Security-Policy").Single());
        Assert.DoesNotContain("Entra", home);
        Assert.DoesNotContain("href=\"/Admin\"", home);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/Admin")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/login")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/denied")).StatusCode);
    }

    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    public async Task HomeUsesConfiguredPlainTextTitle(string language)
    {
        const string title = "Example TSA <script>alert(\"title\")</script> & signing";
        using var factory = new ServerFactory();
        using var configured = factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["WebServer:PageTitle"] = title
                })));
        using var client = configured.CreateClient();
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd(language);
        var home = await client.GetStringAsync("/");
        var encoded = HtmlEncoder.Default.Encode(title);
        Assert.Contains($"<title>{encoded}</title>", home);
        Assert.Contains($"<h1>{encoded}</h1>", home);
        Assert.DoesNotContain("<script>", home);
    }

    [Fact]
    public async Task BackgroundPublishesOnlyTheConfiguredImageWithoutWeakeningCsp()
    {
        var directory = Directory.CreateTempSubdirectory("Yeti.Background.Tests.");
        try
        {
            using var factory = new ServerFactory();
            using var defaultClient = factory.Client();
            var image = await defaultClient.GetByteArrayAsync("/images/yeti-logo.png");
            var path = Path.Combine(directory.FullName, "custom background.png");
            await File.WriteAllBytesAsync(path, image);
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "appsettings.json"), "{\"private\":true}");
            using var configured = factory.WithWebHostBuilder(builder =>
                builder.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["WebServer:BackgroundImagePath"] = path,
                        ["WebServer:HeaderLogoPath"] = path,
                        ["WebServer:BackgroundColor"] = "#ffffff"
                    })));
            using var client = configured.CreateClient();
            using var page = await client.GetAsync("/");
            var home = await page.Content.ReadAsStringAsync();
            Assert.Contains("class=\"site-background\" src=\"/background-image\" alt=\"\" aria-hidden=\"true\"", home);
            Assert.Contains("class=\"header-logo\" src=\"/header-logo\"", home);
            Assert.Contains("color-scheme:light", await client.GetStringAsync("/theme.css"));
            Assert.Equal(image, await client.GetByteArrayAsync("/header-logo"));
            Assert.DoesNotContain(directory.FullName, home);
            var policy = page.Headers.GetValues("Content-Security-Policy").Single();
            Assert.Contains("img-src 'self'", policy);
            Assert.Contains("style-src 'self'", policy);
            Assert.DoesNotContain("'unsafe-inline'", policy);
            using var background = await client.GetAsync("/background-image?path=appsettings.json");
            Assert.Equal(HttpStatusCode.OK, background.StatusCode);
            Assert.Equal("image/png", background.Content.Headers.ContentType!.MediaType);
            Assert.Equal(image, await background.Content.ReadAsByteArrayAsync());
            Assert.Equal("nosniff", background.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/appsettings.json")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/background-image/appsettings.json")).StatusCode);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task PublicTsaCertificateCanBeDownloadedWithoutKeyMaterial()
    {
        using var factory = new ServerFactory();
        using var client = factory.Client();
        var expected = factory.Signer.Certificate.RawData;
        using var der = await client.GetAsync("/tsa-certificate.cer");
        Assert.Equal(HttpStatusCode.OK, der.StatusCode);
        Assert.Equal("application/pkix-cert", der.Content.Headers.ContentType!.MediaType);
        Assert.Equal("tsa-certificate.cer", der.Content.Headers.ContentDisposition!.FileName);
        Assert.Equal(expected, await der.Content.ReadAsByteArrayAsync());
        var pem = await client.GetStringAsync("/tsa-certificate.pem");
        Assert.Equal(expected, System.Security.Cryptography.PemEncoding.Find(pem) is var fields
            ? Convert.FromBase64String(pem[fields.Base64Data])
            : []);
        Assert.DoesNotContain("PRIVATE KEY", pem);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/tsa-certificate.key")).StatusCode);
        Assert.Contains("href=\"/tsa-certificate.cer\"", await client.GetStringAsync("/"));
    }

    [Fact]
    public async Task CertificateDownloadReportsUnavailableCertificate()
    {
        using var factory = new ServerFactory();
        factory.Signer.CertificateUnavailable = true;
        using var client = factory.Client();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/tsa-certificate.cer")).StatusCode);
        Assert.DoesNotContain("tsa-certificate.cer", await client.GetStringAsync("/"));
    }

    [Fact]
    public async Task ClockStatusPublishesOffsetsAndIsUnavailableWithoutAttestation()
    {
        var directory = Directory.CreateTempSubdirectory("Yeti.ClockStatus.Tests.");
        try
        {
            var path = Path.Combine(directory.FullName, "clock-attestation.json");
            using var factory = new ServerFactory();
            using var missing = factory.WithWebHostBuilder(builder =>
                builder.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Timestamping:ClockAttestationPath"] = path
                    })));
            using var client = missing.CreateClient();
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/clock-status")).StatusCode);
            await File.WriteAllTextAsync(path, """
                {"CheckedAtUtc":"2026-01-01T00:00:00Z","OffsetMilliseconds":4.5,"MinimumSources":1,
                 "Sources":[{"Protocol":"ntp","Server":"time.example.test","Port":123,"OffsetMilliseconds":4.5,
                             "RoundTripMilliseconds":20,"UncertaintyMilliseconds":8,"InQuorum":true}]}
                """);
            using var response = await client.GetAsync("/clock-status");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("connect-src 'self'", response.Headers.GetValues("Content-Security-Policy").Single());
            using var json = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal(4.5, json.RootElement.GetProperty("offsetMilliseconds").GetDouble());
            Assert.True(json.RootElement.GetProperty("maximumOffsetMilliseconds").GetDouble() > 0);
            Assert.True(json.RootElement.GetProperty("sources")[0].GetProperty("inQuorum").GetBoolean());
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task HomeListsReferenceTimeSourcesFromTheClockAttestation()
    {
        var directory = Directory.CreateTempSubdirectory("Yeti.Sources.Tests.");
        try
        {
            var path = Path.Combine(directory.FullName, "clock-attestation.json");
            await File.WriteAllTextAsync(path, """
                {"CheckedAtUtc":"2026-01-01T00:00:00Z","OffsetMilliseconds":1,"MinimumSources":2,
                 "Sources":[{"Protocol":"ntp","Server":"time.example.test","Port":123},
                            {"Protocol":"nts","Server":"nts.example.test","Port":4460}]}
                """);
            using var factory = new ServerFactory();
            using var configured = factory.WithWebHostBuilder(builder =>
                builder.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Timestamping:ClockAttestationPath"] = path
                    })));
            using var client = configured.CreateClient();
            var home = await client.GetStringAsync("/");
            Assert.Contains("time.example.test:123", home);
            Assert.Contains("nts.example.test:4460", home);
            Assert.Contains("source-kind nts", home);
            Assert.Contains("at least 2 of them agree", home);
            Assert.DoesNotContain("currently not available because the clock monitor", home);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task HomeReportsMissingReferenceTimeSources()
    {
        using var factory = new ServerFactory();
        using var client = factory.Client();
        Assert.Contains("currently not available because the clock monitor", await client.GetStringAsync("/"));
    }

    [Theory]
    [InlineData("de", "Eine TSA-Policy ist nicht konfiguriert.", "TSA-Zertifikatsinformationen sind derzeit nicht verfuegbar.")]
    [InlineData("en", "No TSA policy is configured.", "TSA certificate information is currently unavailable.")]
    public async Task HomeReportsMissingPolicyAndCertificateWithoutLeakingConfiguration(
        string language, string policyMessage, string certificateMessage)
    {
        using var factory = new ServerFactory();
        factory.Signer.CertificateUnavailable = true;
        using var configured = factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Timestamping:PolicyOid"] = "" })));
        using var client = configured.CreateClient();
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd(language);
        var home = await client.GetStringAsync("/");
        Assert.Contains(policyMessage, home);
        Assert.Contains(certificateMessage, home);
        Assert.DoesNotContain("sensitive certificate configuration", home);
        Assert.DoesNotContain(TestSettings.Policy, home);
    }

    [Theory]
    [InlineData("de", "de")]
    [InlineData("de-DE,de;q=0.9,en;q=0.8", "de")]
    [InlineData("de-AT", "de")]
    [InlineData("DE-ch", "de")]
    [InlineData("en-US,en;q=0.9,de;q=0.8", "en")]
    [InlineData("fr-FR,de;q=0.8", "en")]
    [InlineData("en;q=0.8,de-DE;q=1", "de")]
    [InlineData("de;q=0,en;q=1", "en")]
    [InlineData("de;q=0", "en")]
    [InlineData("de;q=invalid", "en")]
    [InlineData("de-DE,en;q=invalid", "en")]
    [InlineData("", "en")]
    public async Task HomeUsesPreferredBrowserLanguageAndDefaultsToEnglish(string acceptLanguage, string language)
    {
        using var factory = new ServerFactory();
        using var client = factory.Client();
        if (acceptLanguage.Length > 0)
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", acceptLanguage);
        var overrideLanguage = language == "de" ? "en" : "de";
        client.DefaultRequestHeaders.Add("Cookie", $".AspNetCore.Culture=c={overrideLanguage}|uic={overrideLanguage}");
        using var response = await client.GetAsync($"/?culture={overrideLanguage}&ui-culture={overrideLanguage}");
        var home = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains($"<html lang=\"{language}\">", home);
        Assert.Equal(language, response.Content.Headers.ContentLanguage.Single());
        Assert.Contains("Accept-Language", response.Headers.Vary);
        Assert.Contains("<title>Digital Time Stamping</title>", home);
        Assert.Contains("<h1>Digital Time Stamping</h1>", home);
        Assert.Contains(TestSettings.Policy, home);
        Assert.Contains(factory.Signer.Certificate.Thumbprint, home);
        Assert.Contains("src=\"/images/yeti-logo.png\"", home);
        if (language == "de")
        {
            Assert.Contains("Zeitstempel anfordern. Ohne Benutzerkonto.", home);
            Assert.Contains("TSA-Policy und Datenschutz", home);
            Assert.Contains("Seriennummer", home);
            Assert.Contains("https://DEIN-HOST/tsa", home);
            Assert.Contains("Message-Imprint, Hashalgorithmus und die signierte TSA-UTC-Zeit in Windows-Event 2100", home);
            Assert.DoesNotContain("weder gespeichert noch protokolliert", home);
            Assert.DoesNotContain("Request timestamps. No user account required.", home);
        }
        else
        {
            Assert.Contains("Request timestamps. No user account required.", home);
            Assert.Contains("TSA policy and data protection", home);
            Assert.Contains("Serial number", home);
            Assert.Contains("https://YOUR-HOST/tsa", home);
            Assert.Contains("message imprint, hash algorithm and signed TSA UTC time in Windows event 2100", home);
            Assert.DoesNotContain("neither stored nor logged", home);
            Assert.DoesNotContain("Zeitstempel anfordern.", home);
        }
    }

    [Theory]
    [InlineData("/Admin?handler=Check")]
    [InlineData("/Admin?handler=Logout")]
    public async Task RemovedAdminActionsCannotSign(string path)
    {
        using var factory = new ServerFactory();
        using var client = factory.Client();
        using var response = await client.PostAsync(path, new FormUrlEncodedContent([]));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, factory.Signer.SignatureCount);
    }

    [Fact]
    public async Task WrongContentTypeIsRejectedWithoutSigning()
    {
        using var factory = new ServerFactory();
        using var client = factory.Client();
        using var response = await client.PostAsync("/tsa", new StringContent("not a timestamp"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Equal(0, factory.Signer.SignatureCount);
    }

    [Fact]
    public async Task OversizedRequestIsRejectedWithoutSigning()
    {
        using var factory = new ServerFactory();
        using var client = factory.Client();
        using var response = await client.PostAsync("/tsa", Query(new byte[TsaOptions.MaximumRequestBytes + 1]));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal(0, factory.Signer.SignatureCount);
    }

    [Fact]
    public async Task ChunkedOversizedRequestIsAlsoRejected()
    {
        using var factory = new ServerFactory();
        using var client = factory.Client();
        using var content = new UnknownLengthContent(new byte[TsaOptions.MaximumRequestBytes + 1]);
        content.Headers.ContentType = new("application/timestamp-query");
        using var response = await client.PostAsync("/tsa", content);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal(0, factory.Signer.SignatureCount);
    }

    [Fact]
    public async Task RateLimiterCapsAnonymousSigning()
    {
        using var factory = new ServerFactory(2);
        using var first = factory.Client("192.0.2.1");
        using var second = factory.Client("192.0.2.2");
        using var third = factory.Client("192.0.2.3");
        Assert.Equal(HttpStatusCode.OK, (await first.PostAsync("/tsa", Query())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await second.PostAsync("/tsa", Query())).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await third.PostAsync("/tsa", Query())).StatusCode);
        Assert.Equal(2, factory.Signer.SignatureCount);
    }

    [Fact]
    public async Task MalformedRequestsDoNotConsumeGlobalSigningCapacity()
    {
        using var factory = new ServerFactory(1);
        using var first = factory.Client("192.0.2.1");
        using var second = factory.Client("192.0.2.2");
        using var third = factory.Client("192.0.2.3");
        using var invalid = await first.PostAsync("/tsa", new StringContent("invalid content type"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, invalid.StatusCode);
        using var malformed = await second.PostAsync("/tsa", Query([1, 2, 3]));
        Assert.Equal(HttpStatusCode.OK, malformed.StatusCode);
        Assert.DoesNotContain("[2100]", factory.ReadLog());
        Assert.Equal(HttpStatusCode.OK, (await third.PostAsync("/tsa", Query())).StatusCode);
        Assert.Equal(1, factory.Signer.SignatureCount);
    }

    [Fact]
    public async Task SigningFailureReturnsProtocolRejectionAndNeverLeaksConfiguration()
    {
        using var factory = new ServerFactory();
        factory.Signer.ReturnInvalidSignature = true;
        using var client = factory.Client();
        using var response = await client.PostAsync("/tsa", Query());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(TimestampAuthority.Reject(25, "Timestamp signing is unavailable."),
            await response.Content.ReadAsByteArrayAsync());
        var log = factory.ReadLog();
        Assert.Contains("[2205] Timestamp signing failed.", log);
        Assert.DoesNotContain("[2100]", log);
    }

    [Fact]
    public async Task FailedRequestsTriggerClientCooldownAndForwardedHeadersCannotBypassIt()
    {
        using var factory = new ServerFactory();
        using var client = factory.Client("192.0.2.1");
        using var invalid = await client.PostAsync("/tsa", new StringContent("invalid content type"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, invalid.StatusCode);
        client.DefaultRequestHeaders.Add("X-Forwarded-For", "192.0.2.99");
        using var blocked = await client.PostAsync("/tsa", Query());
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.NotNull(blocked.Headers.RetryAfter);
        Assert.Equal(0, factory.Signer.SignatureCount);
        using var other = factory.Client("192.0.2.2");
        using var allowed = await other.PostAsync("/tsa", Query());
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Equal(1, factory.Signer.SignatureCount);
    }

    [Fact]
    public async Task IpBansCoverAllRoutesAndDoNotConsumeGlobalSigningCapacity()
    {
        using var factory = new ServerFactory(1);
        using var configured = factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Timestamping:BannedIpAddressesOrRanges:0"] = "192.0.2.0/24"
                })));
        using var banned = configured.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });
        banned.DefaultRequestHeaders.Add("X-Test-Client-IP", "192.0.2.1");
        foreach (var path in new[] { "/", "/health/live", "/site.css", "/images/yeti-logo.png" })
            Assert.Equal(HttpStatusCode.Forbidden, (await banned.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await banned.PostAsync("/tsa", Query())).StatusCode);
        using var allowed = configured.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });
        allowed.DefaultRequestHeaders.Add("X-Test-Client-IP", "198.51.100.1");
        Assert.Equal(HttpStatusCode.OK, (await allowed.PostAsync("/tsa", Query())).StatusCode);
    }

    private sealed class UnknownLengthContent(byte[] bytes) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(bytes).AsTask();
        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
