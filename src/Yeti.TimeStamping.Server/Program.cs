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
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ITimestampSigner, CertificateStoreTimestampSigner>();
builder.Services.AddSingleton<ITimestampClock, AttestedClock>();
builder.Services.AddSingleton<TimestampAuthority>();
builder.Services.AddSingleton<ServiceCounters>();
builder.Services.AddSingleton<ClientRequestProtection>();
builder.Services.AddProblemDetails();
builder.Services.AddLocalization(options => options.ResourcesPath = "Resources");
builder.Services.AddRazorPages().AddViewLocalization();
builder.Services.Configure<RequestLocalizationOptions>(options =>
{
    options.SetDefaultCulture("en").AddSupportedCultures("en", "de").AddSupportedUICultures("en", "de");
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
builder.Services.AddSingleton(services => new FixedWindowRateLimiter(new FixedWindowRateLimiterOptions
{
    PermitLimit = services.GetRequiredService<IOptions<TsaOptions>>().Value.RequestsPerMinute,
    Window = TimeSpan.FromMinutes(1),
    QueueLimit = 0,
    AutoReplenishment = true
}));
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = TsaOptions.MaximumRequestBytes;
    var web = options.ApplicationServices.GetRequiredService<IOptions<WebServerOptions>>().Value;
    if (!web.UseHttp)
    {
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
app.UseExceptionHandler();
app.Use(async (context, next) =>
{
    context.Response.Headers.CacheControl = "no-store";
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers["Content-Security-Policy"] =
        "default-src 'none'; style-src 'self'; script-src 'self'; img-src 'self'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next();
});
if (!app.Environment.IsDevelopment())
    app.UseHsts();
app.UseRequestLocalization();
app.UseRouting();
app.Use(async (context, next) =>
{
    var protection = context.RequestServices.GetRequiredService<ClientRequestProtection>();
    var address = context.Connection.RemoteIpAddress;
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
        protection.Complete(address);
    }
});
app.UseStaticFiles();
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
app.MapGet("/health/live", () => Results.Ok(new { status = "alive" })).AllowAnonymous();
app.MapPost("/tsa", async (HttpContext context, TimestampAuthority authority,
    FixedWindowRateLimiter signingLimiter, ServiceCounters counters, ILogger<Program> logger) =>
{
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
        logger.LogError(ServerEventIds.TimestampSigningFailed, exception, "Timestamp signing failed.");
        return Results.Bytes(TimestampAuthority.Reject(25, "Timestamp signing is unavailable."),
            "application/timestamp-reply");
    }
}).AllowAnonymous();
app.MapRazorPages();
app.Run();

public partial class Program;
