using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace Yeti.TimeStamping.Server.Pages;

/// <summary>
/// Page model of the localized public home page. It exposes the settings, TSA certificate details and reference
/// clock sources that the Razor view displays.
/// </summary>
/// <param name="options">TSA settings (policy OID, clock thresholds, attestation path).</param>
/// <param name="webOptions">Web settings (page title, branding assets).</param>
/// <param name="signer">Provides the public TSA certificate.</param>
/// <param name="logger">Logger for certificate lookup failures.</param>
public sealed class IndexModel(IOptions<TsaOptions> options, IOptions<WebServerOptions> webOptions,
    ITimestampSigner signer, ILogger<IndexModel> logger) : PageModel
{
    /// <summary>Gets the configured page title.</summary>
    public string PageTitle => webOptions.Value.PageTitle;
    /// <summary>Gets a value indicating whether a background image is configured (served at /background-image).</summary>
    public bool HasBackgroundImage => !string.IsNullOrEmpty(webOptions.Value.BackgroundImagePath);
    /// <summary>Gets a value indicating whether a header logo is configured (served at /header-logo).</summary>
    public bool HasHeaderLogo => !string.IsNullOrEmpty(webOptions.Value.HeaderLogoPath);
    /// <summary>Gets the TSA policy OID that is embedded in issued tokens.</summary>
    public string PolicyOid => options.Value.PolicyOid;
    /// <summary>Gets the TSA certificate, or <see langword="null"/> if it could not be loaded.</summary>
    public X509Certificate2? Certificate { get; private set; }
    /// <summary>Gets the clock attestation with its reference sources, or <see langword="null"/> if none is published.</summary>
    public AttestedClock.ClockAttestation? ReferenceClock { get; private set; }
    /// <summary>Gets the maximum tolerated clock offset, in milliseconds.</summary>
    public double MaximumClockOffsetMilliseconds => options.Value.MaximumClockOffsetMilliseconds;
    /// <summary>Gets the maximum age of the clock attestation, in seconds.</summary>
    public int AttestationMaxAgeSeconds => options.Value.ClockAttestationMaxAgeSeconds;
    /// <summary>Gets the SHA-256 fingerprint of the TSA certificate as uppercase hex; empty until loaded.</summary>
    public string CertificateSha256 { get; private set; } = "";
    /// <summary>Gets the RSA key size of the TSA certificate in bits; 0 until loaded.</summary>
    public int RsaKeySize { get; private set; }
    /// <summary>Gets the informational product version of the server assembly.</summary>
    /// <exception cref="InvalidOperationException">The assembly carries no informational version.</exception>
    public string ProductVersion { get; } = typeof(IndexModel).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? throw new InvalidOperationException("The server build has no product version.");

    /// <summary>
    /// Prepares the home page: sets language response headers and loads the reference clock and the TSA certificate.
    /// A missing certificate does not fail the page; <see cref="Certificate"/> then stays <see langword="null"/>.
    /// </summary>
    /// <param name="cancellationToken">Token that cancels the request.</param>
    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        // The page language follows Accept-Language (see request localization), so caches must vary on it.
        Response.Headers.ContentLanguage = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        Response.Headers.Vary = "Accept-Language";
        ReferenceClock = await AttestedClock.TryReadSourcesAsync(options.Value.ClockAttestationPath, cancellationToken);
        try
        {
            var certificate = await signer.GetCertificateAsync(cancellationToken);
            CertificateSha256 = Convert.ToHexString(SHA256.HashData(certificate.RawData));
            using var key = certificate.GetRSAPublicKey();
            if (key is null)
                throw new InvalidOperationException("The TSA certificate has no public RSA key.");
            RsaKeySize = key.KeySize;
            Certificate = certificate;
        }
        catch (Exception exception) when (exception is InvalidOperationException or CryptographicException
            or UnauthorizedAccessException or System.Security.SecurityException)
        {
            logger.LogError(ServerEventIds.PublicCertificateUnavailable, exception, "Public TSA certificate information is unavailable.");
        }
    }
}
