using System.Security.Cryptography;
using System.Threading.RateLimiting;
using Azure;
using Azure.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using TimeStamping.Server;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOptions<TsaOptions>().BindConfiguration(TsaOptions.Section)
    .Validate(options => options.RequestsPerMinute > 0 &&
        options.ClockAttestationMaxAgeSeconds is > 0 and <= 3600 &&
        options.MaximumClockOffsetMilliseconds is >= 0 and <= 60000,
        "Invalid rate limit or clock thresholds.").ValidateOnStart();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ITimestampSigner, KeyVaultTimestampSigner>();
builder.Services.AddSingleton<ITimestampClock, AttestedClock>();
builder.Services.AddSingleton<TimestampAuthority>();
builder.Services.AddSingleton<ServiceCounters>();
builder.Services.AddProblemDetails();
builder.Services.AddAntiforgery(options =>
{
    options.Cookie.Name = "__Host-TimeStamping.Antiforgery";
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.HttpOnly = true;
});
builder.Services.AddRazorPages(options => options.Conventions.AuthorizeFolder("/Admin", "Administrator"));

var authentication = builder.Services.AddAuthentication(options =>
{
    options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = CookieAuthenticationDefaults.AuthenticationScheme;
});
authentication.AddCookie(options =>
{
    options.LoginPath = "/login";
    options.AccessDeniedPath = "/denied";
    options.Cookie.Name = "__Host-TimeStamping.Admin";
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.ExpireTimeSpan = TimeSpan.FromMinutes(30);
    options.SlidingExpiration = false;
});
var tenantId = builder.Configuration["Entra:TenantId"];
var clientId = builder.Configuration["Entra:ClientId"];
var clientSecret = builder.Configuration["Entra:ClientSecret"];
var entraConfigured = Guid.TryParse(tenantId, out _) &&
    Guid.TryParse(clientId, out _) && !string.IsNullOrWhiteSpace(clientSecret);
if (entraConfigured)
{
    authentication.AddOpenIdConnect(options =>
    {
        options.Authority = $"https://login.microsoftonline.com/{tenantId}/v2.0";
        options.ClientId = clientId;
        options.ClientSecret = clientSecret;
        options.ResponseType = OpenIdConnectResponseType.Code;
        options.UsePkce = true;
        options.SaveTokens = false;
        options.MapInboundClaims = false;
        options.TokenValidationParameters.NameClaimType = "name";
        options.TokenValidationParameters.RoleClaimType = "roles";
        options.TokenValidationParameters.ValidateIssuer = true;
    });
}
builder.Services.AddAuthorization(options => options.AddPolicy("Administrator",
    policy => policy.RequireAuthenticatedUser().RequireRole("Owner", "Contributor")));
builder.Services.AddRateLimiter(options =>
{
    var rateLimit = builder.Configuration.GetValue<int?>("Timestamping:RequestsPerMinute") ?? 60;
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddFixedWindowLimiter("timestamps", limiter =>
    {
        limiter.PermitLimit = rateLimit;
        limiter.Window = TimeSpan.FromMinutes(1);
        limiter.QueueLimit = 0;
        limiter.AutoReplenishment = true;
    });
});
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = TsaOptions.MaximumRequestBytes);

var app = builder.Build();
app.UseExceptionHandler();
app.Use(async (context, next) =>
{
    context.Response.Headers.CacheControl = "no-store";
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers["Content-Security-Policy"] =
        "default-src 'none'; style-src 'self'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next();
});
if (!app.Environment.IsDevelopment())
    app.UseHsts();
app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/health/live", () => Results.Ok(new { status = "alive" })).AllowAnonymous();
app.MapGet("/login", () => entraConfigured
    ? Results.Challenge(new AuthenticationProperties { RedirectUri = "/Admin" },
        [OpenIdConnectDefaults.AuthenticationScheme])
    : Results.Problem(statusCode: 503, title: "Microsoft Entra administration is not configured."));
app.MapGet("/denied", () => Results.Problem(statusCode: 403, title: "Owner or Contributor role required."));
app.MapPost("/tsa", async (HttpContext context, TimestampAuthority authority,
    ServiceCounters counters, ILogger<Program> logger) =>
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
        var response = await authority.RespondAsync(buffer.ToArray(), context.RequestAborted);
        counters.RecordIssued();
        return Results.Bytes(response, "application/timestamp-reply");
    }
    catch (TimestampRejectedException exception)
    {
        counters.RecordRejected();
        if (exception.FailureBit == 14)
            logger.LogWarning("Timestamp issuance blocked: {Reason}", exception.Message);
        return Results.Bytes(TimestampAuthority.Reject(exception.FailureBit, exception.Message),
            "application/timestamp-reply");
    }
    catch (BadHttpRequestException exception) when (exception.StatusCode == 413)
    {
        return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
    }
    catch (Exception exception) when (exception is RequestFailedException or AuthenticationFailedException
        or InvalidOperationException or CryptographicException)
    {
        counters.RecordRejected();
        logger.LogError(exception, "Timestamp signing failed.");
        return Results.Bytes(TimestampAuthority.Reject(25, "Timestamp signing is unavailable."),
            "application/timestamp-reply");
    }
}).AllowAnonymous().RequireRateLimiting("timestamps");
app.MapRazorPages();
app.Run();

public partial class Program;
