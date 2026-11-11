using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Azure.Identity;
using Azure.Security.KeyVault.Certificates;
using Azure.Security.KeyVault.Keys.Cryptography;
using Microsoft.Extensions.Options;

namespace TimeStamping.Server;

public interface ITimestampSigner
{
    Task<X509Certificate2> GetCertificateAsync(CancellationToken cancellationToken);
    Task<byte[]> SignDigestAsync(byte[] digest, CancellationToken cancellationToken);
}

public sealed class KeyVaultTimestampSigner : ITimestampSigner, IDisposable
{
    private readonly TsaOptions options;
    private readonly DefaultAzureCredential credential = new();
    private readonly SemaphoreSlim gate = new(1, 1);
    private X509Certificate2? certificate;
    private CryptographyClient? cryptography;

    public KeyVaultTimestampSigner(IOptions<TsaOptions> options)
    {
        this.options = options.Value;
    }

    public async Task<X509Certificate2> GetCertificateAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (certificate is not null)
                return certificate;

            if (!Uri.TryCreate(options.VaultUri, UriKind.Absolute, out var vault) ||
                vault.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(vault.UserInfo) ||
                string.IsNullOrWhiteSpace(options.CertificateName) ||
                string.IsNullOrWhiteSpace(options.CertificateVersion))
                throw new InvalidOperationException("Configure an HTTPS vault URI, certificate name and pinned certificate version.");

            var client = new CertificateClient(vault, credential);
            var response = await client.GetCertificateAsync(options.CertificateName, cancellationToken);
            var bundle = response.Value;
            if (bundle.Properties.Version != options.CertificateVersion || bundle.Policy?.Exportable != false)
                throw new InvalidOperationException("Pin the current certificate version and set its Key Vault policy to non-exportable.");
            if (bundle.KeyId is null || bundle.KeyId.Host != vault.Host)
                throw new InvalidOperationException("The certificate must reference a key in the configured vault.");

            using var candidate = X509CertificateLoader.LoadCertificate(bundle.Cer);
            CertificateRules.Validate(candidate, DateTimeOffset.UtcNow);
            cryptography = new CryptographyClient(bundle.KeyId, credential);
            certificate = X509CertificateLoader.LoadCertificate(bundle.Cer);
            return certificate;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<byte[]> SignDigestAsync(byte[] digest, CancellationToken cancellationToken)
    {
        await GetCertificateAsync(cancellationToken);
        var result = await cryptography!.SignAsync(SignatureAlgorithm.RS256, digest, cancellationToken);
        return result.Signature;
    }

    public void Dispose()
    {
        certificate?.Dispose();
        gate.Dispose();
    }
}

public static class CertificateRules
{
    public const string TimestampingEku = "1.3.6.1.5.5.7.3.8";

    public static void Validate(X509Certificate2 certificate, DateTimeOffset now)
    {
        if (now < certificate.NotBefore.ToUniversalTime() || now >= certificate.NotAfter.ToUniversalTime())
            throw new InvalidOperationException("The TSA certificate is not currently valid.");
        using var rsa = certificate.GetRSAPublicKey();
        if (rsa is null || rsa.KeySize < 2048)
            throw new InvalidOperationException("The TSA certificate must use RSA with at least 2048 bits.");
        var usages = certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().ToArray();
        if (usages.Length != 1 || !usages[0].Critical ||
            usages[0].EnhancedKeyUsages.Count != 1 ||
            usages[0].EnhancedKeyUsages[0].Value != TimestampingEku)
            throw new InvalidOperationException("The certificate must have exactly the critical timeStamping EKU.");
        var keyUsage = certificate.Extensions.OfType<X509KeyUsageExtension>().SingleOrDefault();
        if (keyUsage is null || !keyUsage.KeyUsages.HasFlag(X509KeyUsageFlags.DigitalSignature))
            throw new InvalidOperationException("The TSA certificate must allow digital signatures.");
        if (certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(extension => extension.CertificateAuthority))
            throw new InvalidOperationException("A CA certificate cannot be used as a TSA signing certificate.");
    }
}
