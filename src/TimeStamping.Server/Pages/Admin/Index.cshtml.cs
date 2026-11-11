using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using Azure;
using Azure.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace TimeStamping.Server.Pages.Admin;

public sealed class IndexModel(ITimestampSigner signer, ITimestampClock clock,
    TimestampAuthority authority, IOptions<TsaOptions> options, ServiceCounters counters,
    ILogger<IndexModel> logger) : PageModel
{
    public TsaOptions Settings => options.Value;
    public ServiceCounters Counters => counters;
    public string Status { get; private set; } = "Noch nicht geprueft.";
    public string CertificateDescription { get; private set; } = "Nicht verfuegbar";

    public Task OnGetAsync(CancellationToken cancellationToken) => InspectAsync(false, cancellationToken);

    public Task OnPostCheckAsync(CancellationToken cancellationToken) => InspectAsync(true, cancellationToken);

    public async Task<IActionResult> OnPostLogoutAsync()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return LocalRedirect("/");
    }

    private async Task InspectAsync(bool sign, CancellationToken cancellationToken)
    {
        try
        {
            var certificate = await signer.GetCertificateAsync(cancellationToken);
            CertificateDescription = $"{certificate.Subject}; SHA-256: {Convert.ToHexString(SHA256.HashData(certificate.RawData))}; gueltig bis {certificate.NotAfter.ToUniversalTime():u}";
            var now = await clock.GetUtcNowAsync(cancellationToken);
            CertificateRules.Validate(certificate, now);
            if (string.IsNullOrWhiteSpace(Settings.PolicyOid))
                throw new InvalidOperationException("No policy OID is configured.");
            if (sign)
            {
                var request = Rfc3161TimestampRequest.CreateFromData(
                    RandomNumberGenerator.GetBytes(32), HashAlgorithmName.SHA256,
                    requestSignerCertificates: true);
                await authority.RespondAsync(request.Encode(), cancellationToken);
            }
            Status = sign ? "Zeitsynchronisation und Key-Vault-Signatur erfolgreich geprueft." :
                "Zertifikat und Zeitsynchronisation verfuegbar. Signatur noch nicht getestet.";
        }
        catch (Exception exception) when (exception is RequestFailedException or AuthenticationFailedException
            or InvalidOperationException or CryptographicException or TimestampRejectedException)
        {
            logger.LogError(exception, "Administrative readiness check failed.");
            Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            Status = "Nicht betriebsbereit. Details stehen im geschuetzten Serverprotokoll.";
        }
    }
}
