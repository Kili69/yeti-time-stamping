using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Options;

namespace Yeti.TimeStamping.Server;

public interface ITimestampSigner
{
    Task<X509Certificate2> GetCertificateAsync(CancellationToken cancellationToken);
    Task<byte[]> SignDigestAsync(byte[] digest, CancellationToken cancellationToken);
}

public sealed class CertificateStoreTimestampSigner : ITimestampSigner, IDisposable
{
    private readonly TsaOptions options;
    private readonly SemaphoreSlim gate = new(1, 1);
    private X509Certificate2? certificate;
    public CertificateStoreTimestampSigner(IOptions<TsaOptions> options)
    {
        this.options = options.Value;
    }

    public async Task<X509Certificate2> GetCertificateAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (!OperatingSystem.IsWindows())
                throw new InvalidOperationException("TSA signing requires the Windows certificate store.");
            if (certificate is not null)
            {
                CertificateRules.Validate(certificate, DateTimeOffset.UtcNow);
                return certificate;
            }
            if (options.CertificateThumbprint.Length != 40 ||
                !options.CertificateThumbprint.All(char.IsAsciiHexDigit) ||
                string.IsNullOrWhiteSpace(options.CertificateStoreName) ||
                !Enum.IsDefined(options.CertificateStoreLocation))
                throw new InvalidOperationException("Configure a certificate thumbprint, store name and valid store location.");

            using var store = new X509Store(options.CertificateStoreName, options.CertificateStoreLocation);
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            var certificates = store.Certificates;
            try
            {
                var matches = certificates.Cast<X509Certificate2>().Where(candidate =>
                    string.Equals(candidate.Thumbprint, options.CertificateThumbprint,
                        StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matches.Length != 1)
                    throw new InvalidOperationException("The configured TSA certificate must exist exactly once in the certificate store.");
                var candidate = matches[0];
                CertificateRules.Validate(candidate, DateTimeOffset.UtcNow);
                using var key = candidate.GetRSAPrivateKey();
                if (key is null)
                    throw new InvalidOperationException("The TSA certificate requires an accessible private RSA key.");
                certificate = new X509Certificate2(candidate);
                return certificate;
            }
            finally
            {
                foreach (var candidate in certificates)
                    candidate.Dispose();
            }
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<byte[]> SignDigestAsync(byte[] digest, CancellationToken cancellationToken)
    {
        var signingCertificate = await GetCertificateAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        using var key = signingCertificate.GetRSAPrivateKey();
        if (key is null)
            throw new InvalidOperationException("The TSA certificate requires an accessible private RSA key.");
        return key.SignHash(digest, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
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
