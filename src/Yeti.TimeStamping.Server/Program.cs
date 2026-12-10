using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Localization;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Yeti.TimeStamping.Logging;
using Yeti.TimeStamping.Server;

// ---- Configuration and hosting ----
// The configuration is a single JSON file; all default sources (environment, appsettings, command line) are removed
// so that the service behaves identically no matter how it is started. As a Windows service the content root is the
// install directory instead of the (system32) working directory.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = WindowsServiceHelpers.IsWindowsService() ? AppContext.BaseDirectory : null
});
builder.Configuration.Sources.Clear();
builder.Configuration.SetBasePath(builder.Environment.ContentRootPath)
    .AddJsonFile(ServiceConfiguration.ResolvePath("Server", AppContext.BaseDirectory,
        builder.Environment.ContentRootPath, WindowsServiceHelpers.IsWindowsService()),
        optional: false, reloadOnChange: false);
builder.Services.AddWindowsService(options => options.ServiceName = "Yeti.TimeStamping.Server");
builder.Logging.AddYetiServiceLogging(builder.Configuration, "Yeti.TimeStamping.Server",
    WindowsServiceHelpers.IsWindowsService());
X509Certificate2? tlsCertificate = null;
// ---- Options: validated at startup so a misconfigured service fails fast instead of serving bad timestamps ----
builder.Services.AddOptions<WebServerOptions>().BindConfiguration(WebServerOptions.Section)
    .Validate(WebServerOptions.IsValid, "Configure valid WebServer listener settings, a nonempty PageTitle, a hex BackgroundColor and optional existing absolute local BackgroundImagePath and HeaderLogoPath files with image extensions.")
    .ValidateOnStart();
builder.Services.AddOptions<TsaOptions>().BindConfiguration(TsaOptions.Section)
    .Validate(options => options.RequestsPerMinute > 0 &&
        options.ClockAttestationMaxAgeSeconds is > 0 and <= 3600 &&
        options.MaximumClockOffsetMilliseconds is >= 0 and <= 60000,
        "Invalid rate limit or clock thresholds.")
    .Validate(options => options.ClientRequestIntervalSeconds is >= 1 and <= 3600 &&
        options.BannedIpAddressesOrRanges is not null &&
        options.BannedIpAddressesOrRanges.All(ClientRequestProtection.IpBan.IsValid),
        "Configure a client interval between 1 and 3600 seconds and valid IP addresses or canonical CIDR bans.")
    .ValidateOnStart();
// ---- Services: signer, clock, authority and protection state are singletons (certificate cache, counters, cooldowns) ----
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ITimestampSigner, CertificateStoreTimestampSigner>();
builder.Services.AddSingleton<ITimestampClock, AttestedClock>();
builder.Services.AddSingleton<TimestampAuthority>();
builder.Services.AddSingleton<ServiceCounters>();
builder.Services.AddSingleton<ClientRequestProtection>();
builder.Services.AddProblemDetails();
// ---- Localization: the home page is available in English and German ----
builder.Services.AddLocalization(options => options.ResourcesPath = "Resources");
builder.Services.AddRazorPages().AddViewLocalization();
builder.Services.Configure<RequestLocalizationOptions>(options =>
{
    options.SetDefaultCulture("en").AddSupportedCultures("en", "de").AddSupportedUICultures("en", "de");
    // Only Accept-Language is honored (no cookie or query string), and only "de"/"de-*" selects German; the
    // highest-quality language wins and q=0 entries are ignored. An unparsable header falls back to English.
    options.RequestCultureProviders = [new CustomRequestCultureProvider(context =>
    {
        var language = "en";
        if (StringWithQualityHeaderValue.TryParseStrictList([context.Request.Headers.AcceptLanguage.ToString()], out var preferences))
        {
            var preferred = preferences.Where(value => (value.Quality ?? 1) > 0)
                .OrderByDescending(value => value.Quality ?? 1).FirstOrDefault()?.Value.Value;
            if (string.Equals(preferred, "de", StringComparison.OrdinalIgnoreCase) ||
                preferred?.StartsWith("de-", StringComparison.OrdinalIgnoreCase) == true)
                language = "de";
        }
        else if (context.Request.Headers.AcceptLanguage.Count > 0)
        {
            context.RequestServices.GetRequiredService<ILogger<Program>>()
                .LogWarning(ServerEventIds.InvalidLanguageHeader, "Invalid Accept-Language header; the page will use English.");
        }
        return Task.FromResult<ProviderCultureResult?>(new ProviderCultureResult(language));
    })];
});
// Global signing limit shared by all clients: at most RequestsPerMinute tokens per fixed one-minute window; excess
// requests are not queued but answered with 429.
builder.Services.AddSingleton(services => new FixedWindowRateLimiter(new FixedWindowRateLimiterOptions
{
    PermitLimit = services.GetRequiredService<IOptions<TsaOptions>>().Value.RequestsPerMinute,
    Window = TimeSpan.FromMinutes(1),
    QueueLimit = 0,
    AutoReplenishment = true
}));
builder.WebHost.ConfigureKestrel(options =>
{
    // Hard server-wide cap on request bodies; a timestamp request is tiny.
    options.Limits.MaxRequestBodySize = TsaOptions.MaximumRequestBytes;
    var web = options.ApplicationServices.GetRequiredService<IOptions<WebServerOptions>>().Value;
    if (!web.UseHttp)
    {
        // The certificate is kept for the process lifetime and disposed when the application stops.
        tlsCertificate = TlsCertificateLoader.Load(web.CertificateThumbprint);
        options.ApplicationServices.GetRequiredService<ILogger<Program>>()
            .LogDebug(ServerEventIds.TlsCertificateSelected, "Using TLS certificate {Thumbprint}, valid until {NotAfterUtc}.",
                tlsCertificate.Thumbprint, tlsCertificate.NotAfter.ToUniversalTime());
    }
    web.ConfigureEndpoints(options, tlsCertificate);
});

var app = builder.Build();
app.Lifetime.ApplicationStopped.Register(() => tlsCertificate?.Dispose());
app.Lifetime.ApplicationStarted.Register(() =>
    app.Logger.LogInformation(ServerEventIds.ServerStarted, "TSA server started."));
app.Lifetime.ApplicationStopped.Register(() =>
    app.Logger.LogInformation(ServerEventIds.ServerStopped, "TSA server stopped."));
// ---- Middleware pipeline; the order matters ----
// 1. Exception handler first so it wraps everything below and unhandled errors yield a generic ProblemDetails response.
app.UseExceptionHandler();
// 2. Security headers on every response, including errors, bans and rate-limit answers. Nothing is cacheable; the
//    CSP allows only same-origin resources (no inline script or style), so the page cannot load third-party content
//    or be framed.
app.Use(async (context, next) =>
{
    context.Response.Headers.CacheControl = "no-store";
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers["Content-Security-Policy"] =
        "default-src 'none'; style-src 'self'; script-src 'self'; connect-src 'self'; img-src 'self'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next();
});
// 3. HSTS outside development so browsers stay on HTTPS.
if (!app.Environment.IsDevelopment())
    app.UseHsts();
// 4. Culture selection before routing, so the Razor page and its localized resources see the chosen language.
app.UseRequestLocalization();
app.UseRouting();
// 5. Client protection runs before static files and endpoints so banned clients get nothing at all. Bans apply to
//    every path; the one-request-at-a-time admission and cooldown apply to /tsa only.
app.Use(async (context, next) =>
{
    var protection = context.RequestServices.GetRequiredService<ClientRequestProtection>();
    var address = context.Connection.RemoteIpAddress;
    // Without a source address neither bans nor per-client limits can be applied, so fail closed.
    if (address is null)
    {
        app.Logger.LogError(ServerEventIds.MissingSourceAddress, "Request rejected because the connection has no source IP address.");
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        return;
    }
    if (protection.IsBanned(address))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    if (!context.Request.Path.Equals("/tsa", StringComparison.OrdinalIgnoreCase))
    {
        await next();
        return;
    }
    var admission = protection.TryEnter(address);
    if (!admission.Allowed)
    {
        if (admission.CapacityExhausted)
            app.Logger.LogWarning(ServerEventIds.AdmissionCapacityExhausted, "Client admission capacity is exhausted.");
        // 503 when the server itself cannot track more clients, 429 when this client must wait (see Retry-After).
        context.Response.StatusCode = admission.CapacityExhausted
            ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status429TooManyRequests;
        context.Response.Headers.RetryAfter = admission.RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return;
    }
    try
    {
        await next();
    }
    finally
    {
        // Always start the cooldown, even if the request failed, so errors cannot be used to hammer the service.
        protection.Complete(address);
    }
});
// 6. Static files (wwwroot assets referenced by the CSP-restricted page), then the endpoints.
app.UseStaticFiles();
// ---- Public endpoints: all anonymous and read-only except POST /tsa ----
app.MapGet("/background-image", (IOptions<WebServerOptions> options) =>
{
    var settings = options.Value;
    return settings.BackgroundImagePath is { Length: > 0 } path
        ? Results.File(path, settings.BackgroundImageContentType)
        : Results.NotFound();
}).AllowAnonymous();
app.MapGet("/header-logo", (IOptions<WebServerOptions> options) =>
{
    var settings = options.Value;
    return settings.HeaderLogoPath is { Length: > 0 } path
        ? Results.File(path, settings.HeaderLogoContentType)
        : Results.NotFound();
}).AllowAnonymous();
app.MapGet("/theme.css", (IOptions<WebServerOptions> options) =>
    Results.Text(options.Value.ToThemeCss(), "text/css")).AllowAnonymous();
// Only the public certificate is exported, never key material.
/// <summary>
/// Serves the public TSA certificate for download so clients can verify issued tokens.
/// </summary>
/// <param name="pem">When <see langword="true"/> the certificate is returned PEM-encoded (<c>.pem</c>), otherwise as DER (<c>.cer</c>).</param>
/// <param name="signer">Provides the TSA certificate.</param>
/// <param name="logger">Logger for lookup failures.</param>
/// <param name="cancellationToken">Token that cancels the request.</param>
/// <returns>The certificate file, or 503 if the certificate cannot be loaded.</returns>
async Task<IResult> DownloadTsaCertificate(bool pem, ITimestampSigner signer, ILogger<Program> logger,
    CancellationToken cancellationToken)
{
    try
    {
        var certificate = await signer.GetCertificateAsync(cancellationToken);
        return pem
            ? Results.File(System.Text.Encoding.ASCII.GetBytes(certificate.ExportCertificatePem() + "\n"),
                "application/x-pem-file", "tsa-certificate.pem")
            : Results.File(certificate.RawData, "application/pkix-cert", "tsa-certificate.cer");
    }
    catch (Exception exception) when (exception is InvalidOperationException or CryptographicException
        or UnauthorizedAccessException or System.Security.SecurityException)
    {
        logger.LogError(ServerEventIds.PublicCertificateUnavailable, exception, "Public TSA certificate download is unavailable.");
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }
}
app.MapGet("/tsa-certificate.cer", (ITimestampSigner signer, ILogger<Program> logger, CancellationToken cancellationToken) =>
    DownloadTsaCertificate(false, signer, logger, cancellationToken)).AllowAnonymous();
app.MapGet("/tsa-certificate.pem", (ITimestampSigner signer, ILogger<Program> logger, CancellationToken cancellationToken) =>
    DownloadTsaCertificate(true, signer, logger, cancellationToken)).AllowAnonymous();
app.MapGet("/clock-status", async (IOptions<TsaOptions> options, CancellationToken cancellationToken) =>
{
    // Public status of the clock monitor; 503 when it has published no source list.
    var settings = options.Value;
    var attestation = await AttestedClock.TryReadSourcesAsync(settings.ClockAttestationPath, cancellationToken);
    return attestation is null
        ? Results.StatusCode(StatusCodes.Status503ServiceUnavailable)
        : Results.Json(new
        {
            attestation.CheckedAtUtc,
            attestation.OffsetMilliseconds,
            attestation.MinimumSources,
            MaximumOffsetMilliseconds = settings.MaximumClockOffsetMilliseconds,
            MaximumAgeSeconds = settings.ClockAttestationMaxAgeSeconds,
            attestation.Sources
        });
}).AllowAnonymous();
app.MapGet("/health/live", () => Results.Ok(new { status = "alive" })).AllowAnonymous();
// RFC 3161 over HTTP: the request is application/timestamp-query and the answer is application/timestamp-reply.
// Protocol-level rejections are returned as a 200 response containing a rejection status, not as HTTP errors.
app.MapPost("/tsa", async (HttpContext context, TimestampAuthority authority,
    FixedWindowRateLimiter signingLimiter, ServiceCounters counters, ILogger<Program> logger) =>
{
    // Cheap checks first: content type, then the declared length (the declared length can be absent or wrong).
    if (!string.Equals(context.Request.ContentType?.Split(';')[0].Trim(),
        "application/timestamp-query", StringComparison.OrdinalIgnoreCase))
        return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
    if (context.Request.ContentLength > TsaOptions.MaximumRequestBytes)
        return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
    var sizeFeature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
    if (sizeFeature is { IsReadOnly: false })
        sizeFeature.MaxRequestBodySize = TsaOptions.MaximumRequestBytes;
    try
    {
        // Read the body in chunks and enforce the size limit ourselves as well (chunked requests carry no length).
        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        int read;
        while ((read = await context.Request.Body.ReadAsync(chunk, context.RequestAborted)) > 0)
        {
            if (buffer.Length + read > TsaOptions.MaximumRequestBytes)
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            await buffer.WriteAsync(chunk.AsMemory(0, read), context.RequestAborted);
        }
        // The global permit is taken only after the request is validated, so malformed requests cannot exhaust signing capacity.
        var response = await authority.RespondAsync(buffer.ToArray(), context.RequestAborted, () =>
        {
            using var lease = signingLimiter.AttemptAcquire();
            return lease.IsAcquired;
        });
        counters.RecordIssued();
        return Results.Bytes(response, "application/timestamp-reply");
    }
    catch (SigningCapacityExceededException)
    {
        return Results.StatusCode(StatusCodes.Status429TooManyRequests);
    }
    catch (TimestampRejectedException exception)
    {
        counters.RecordRejected();
        if (exception.FailureBit == 14)
            logger.LogWarning(ServerEventIds.TimestampIssuanceBlocked, "Timestamp issuance blocked: {Reason}", exception.Message);
        return Results.Bytes(TimestampAuthority.Reject(exception.FailureBit, exception.Message),
            "application/timestamp-reply");
    }
    catch (BadHttpRequestException exception) when (exception.StatusCode == 413)
    {
        return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
    }
    catch (Exception exception) when (exception is InvalidOperationException or CryptographicException
        or UnauthorizedAccessException or System.Security.SecurityException)
    {
        counters.RecordRejected();
        // Failure bit 25 = systemFailure: certificate, key or access problems are reported without internal details.
        logger.LogError(ServerEventIds.TimestampSigningFailed, exception, "Timestamp signing failed.");
        return Results.Bytes(TimestampAuthority.Reject(25, "Timestamp signing is unavailable."),
            "application/timestamp-reply");
    }
}).AllowAnonymous();
app.MapRazorPages();
app.Run();

/// <summary>Marker type of the top-level program, so integration tests can host the server via <c>WebApplicationFactory</c>.</summary>
public partial class Program;
