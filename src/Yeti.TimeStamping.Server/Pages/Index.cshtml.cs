using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace Yeti.TimeStamping.Server.Pages;

public sealed class IndexModel(IOptions<TsaOptions> options, IOptions<WebServerOptions> webOptions,
    ITimestampSigner signer, ILogger<IndexModel> logger) : PageModel
{
    public string PageTitle => webOptions.Value.PageTitle;
    public bool HasBackgroundImage => !string.IsNullOrEmpty(webOptions.Value.BackgroundImagePath);
    public bool HasHeaderLogo => !string.IsNullOrEmpty(webOptions.Value.HeaderLogoPath);
    public string PolicyOid => options.Value.PolicyOid;
    public X509Certificate2? Certificate { get; private set; }
    public string CertificateSha256 { get; private set; } = "";
    public int RsaKeySize { get; private set; }
    public string ProductVersion { get; } = typeof(IndexModel).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? throw new InvalidOperationException("The server build has no product version.");

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Response.Headers.ContentLanguage = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        Response.Headers.Vary = "Accept-Language";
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
