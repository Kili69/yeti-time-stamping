using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TimeStamping.Server;

namespace TimeStamping.Tests;

public sealed class ServerFactory(int permits = 60) : WebApplicationFactory<Program>
{
    public TestSigner Signer { get; } = new();
    public TestClock Clock { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Timestamping:PolicyOid"] = TestSettings.Policy,
                ["Timestamping:RequestsPerMinute"] = permits.ToString(),
                ["Entra:TenantId"] = "",
                ["Entra:ClientId"] = ""
            }));
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<ITimestampSigner>();
            services.RemoveAll<ITimestampClock>();
            services.AddSingleton<ITimestampSigner>(Signer);
            services.AddSingleton<ITimestampClock>(Clock);
            services.AddAuthentication(options =>
            {
                options.DefaultScheme = "Test";
                options.DefaultChallengeScheme = "Test";
                options.DefaultAuthenticateScheme = "Test";
            }).AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("Test", _ => { });
        });
    }

    public HttpClient Client(string? role = null)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        if (role is not null)
            client.DefaultRequestHeaders.Add("X-Test-Role", role);
        return client;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
            Signer.Dispose();
    }
}

public sealed class TestAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("X-Test-Role", out var role))
            return Task.FromResult(AuthenticateResult.NoResult());
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, "Test Administrator"), new Claim(ClaimTypes.Role, role.ToString())], Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(
            new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
    }
}

public sealed class HttpTests
{
    private static ByteArrayContent Query(byte[]? bytes = null)
    {
        var content = new ByteArrayContent(bytes ?? Rfc3161TimestampRequest.CreateFromData(
            "HTTP test"u8.ToArray(), HashAlgorithmName.SHA256, requestSignerCertificates: true).Encode());
        content.Headers.ContentType = new("application/timestamp-query");
        return content;
    }

    [Fact]
    public async Task AnonymousTimestampIsBinaryAndValid()
    {
        using var factory = new ServerFactory();
        using var client = factory.Client();
        var request = Rfc3161TimestampRequest.CreateFromData("HTTP test"u8.ToArray(),
            HashAlgorithmName.SHA256, requestSignerCertificates: true);
        using var response = await client.PostAsync("/tsa", Query(request.Encode()));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/timestamp-reply", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        var token = request.ProcessResponse(await response.Content.ReadAsByteArrayAsync(), out _);
        Assert.True(token.VerifySignatureForData("HTTP test"u8.ToArray(), out _));
        Assert.Equal(1, factory.Signer.SignatureCount);
    }

    [Fact]
    public async Task HomeAndLivenessAreAnonymousButAdminRequiresLogin()
    {
        using var factory = new ServerFactory();
        using var client = factory.Client();
        var home = await client.GetStringAsync("/");
        Assert.Contains("POST /tsa", home);
        Assert.Contains("--data-binary \"@request.tsq\"", home);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/Admin")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/login")).StatusCode);
    }

    [Theory]
    [InlineData("Owner", HttpStatusCode.OK)]
    [InlineData("Contributor", HttpStatusCode.OK)]
    [InlineData("Reader", HttpStatusCode.Forbidden)]
    [InlineData("owner", HttpStatusCode.Forbidden)]
    public async Task OnlyAssignedAdminRolesHaveAccess(string role, HttpStatusCode expected)
    {
        using var factory = new ServerFactory();
        using var client = factory.Client(role);
        Assert.Equal(expected, (await client.GetAsync("/Admin")).StatusCode);
        Assert.Equal(0, factory.Signer.SignatureCount);
    }

    [Fact]
    public async Task AdminPostRequiresAntiforgeryToken()
    {
        using var factory = new ServerFactory();
        using var client = factory.Client("Owner");
        using var response = await client.PostAsync("/Admin?handler=Check",
            new FormUrlEncodedContent([]));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, factory.Signer.SignatureCount);
    }

    [Theory]
    [InlineData("Owner")]
    [InlineData("Contributor")]
    public async Task AdminCanRunRealSigningCheckWithAntiforgery(string role)
    {
        using var factory = new ServerFactory();
        using var client = factory.Client(role);
        var html = await client.GetStringAsync("/Admin");
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(token.Success);
        using var response = await client.PostAsync("/Admin?handler=Check",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = WebUtility.HtmlDecode(token.Groups[1].Value)
            }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("erfolgreich", await response.Content.ReadAsStringAsync());
        Assert.Equal(1, factory.Signer.SignatureCount);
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
        using var client = factory.Client();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/tsa", Query())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/tsa", Query())).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.PostAsync("/tsa", Query())).StatusCode);
        Assert.Equal(2, factory.Signer.SignatureCount);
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
