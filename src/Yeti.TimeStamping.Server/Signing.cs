using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Options;

namespace Yeti.TimeStamping.Server;

/// <summary>
/// Provides the TSA signing certificate and signs digests with its private key.
/// </summary>
public interface ITimestampSigner
{
    /// <summary>Gets the validated TSA signing certificate.</summary>
    /// <param name="cancellationToken">Token that cancels waiting for the certificate.</param>
    /// <returns>The certificate; it is owned by the signer and must not be disposed by the caller.</returns>
    /// <exception cref="InvalidOperationException">The certificate is not configured, not found, or not acceptable.</exception>
    Task<X509Certificate2> GetCertificateAsync(CancellationToken cancellationToken);

    /// <summary>Signs a precomputed SHA-256 digest.</summary>
    /// <param name="digest">The SHA-256 hash to sign.</param>
    /// <param name="cancellationToken">Token that cancels the operation.</param>
    /// <returns>The RSA PKCS#1 v1.5 signature.</returns>
    Task<byte[]> SignDigestAsync(byte[] digest, CancellationToken cancellationToken);
}

/// <summary>
/// An <see cref="ITimestampSigner"/> that uses an RSA certificate with private key from the Windows certificate
/// store configured in <see cref="TsaOptions"/>. The certificate is looked up on first use and then cached; its
/// validity is re-checked on every access.
/// </summary>
public sealed class CertificateStoreTimestampSigner : ITimestampSigner, IDisposable
{
    private readonly TsaOptions options;
    /// <summary>Serializes the certificate lookup so concurrent requests load it only once.</summary>
    private readonly SemaphoreSlim gate = new(1, 1);
    /// <summary>The cached copy of the TSA certificate, or <see langword="null"/> before the first successful lookup.</summary>
    private X509Certificate2? certificate;

    /// <summary>Initializes the signer.</summary>
    /// <param name="options">TSA settings naming the certificate by thumbprint, store name and store location.</param>
    public CertificateStoreTimestampSigner(IOptions<TsaOptions> options)
    {
        this.options = options.Value;
    }

    /// <summary>
    /// Returns the TSA certificate, loading it from the certificate store on first use. A cached certificate is
    /// re-validated against the current UTC time on every call, so an expired certificate stops issuance.
    /// </summary>
    /// <param name="cancellationToken">Token that cancels waiting for the lookup lock.</param>
    /// <returns>The cached TSA certificate; owned by this signer.</returns>
    /// <exception cref="InvalidOperationException">
    /// The platform is not Windows, the configuration is incomplete or malformed, the thumbprint does not match
    /// exactly one certificate, the certificate violates <see cref="CertificateRules"/>, or it has no accessible RSA private key.
    /// </exception>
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
                // Ambiguous or missing matches are refused so the wrong key can never be selected silently.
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
                // Dispose the store's instances; only the copy above is kept.
                foreach (var candidate in certificates)
                    candidate.Dispose();
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Signs a SHA-256 digest with the TSA certificate's RSA private key (PKCS#1 v1.5 padding).</summary>
    /// <param name="digest">The SHA-256 hash to sign.</param>
    /// <param name="cancellationToken">Token that cancels the operation before signing.</param>
    /// <returns>The RSA signature.</returns>
    /// <exception cref="InvalidOperationException">The certificate is unusable or has no accessible RSA private key.</exception>
    public async Task<byte[]> SignDigestAsync(byte[] digest, CancellationToken cancellationToken)
    {
        var signingCertificate = await GetCertificateAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        using var key = signingCertificate.GetRSAPrivateKey();
        if (key is null)
            throw new InvalidOperationException("The TSA certificate requires an accessible private RSA key.");
        return key.SignHash(digest, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }

    /// <summary>Releases the cached certificate and the lookup lock.</summary>
    public void Dispose()
    {
        certificate?.Dispose();
        gate.Dispose();
    }
}

/// <summary>
/// Acceptance rules for a TSA signing certificate, following the requirements of RFC 3161 for a time-stamping certificate.
/// </summary>
public static class CertificateRules
{
    /// <summary>Object identifier of the <c>id-kp-timeStamping</c> extended key usage (RFC 3161, section 2.3).</summary>
    public const string TimestampingEku = "1.3.6.1.5.5.7.3.8";

    /// <summary>Checks that a certificate may be used to sign timestamps at a given time.</summary>
    /// <param name="certificate">The candidate TSA certificate.</param>
    /// <param name="now">The UTC time at which the certificate must be valid.</param>
    /// <exception cref="InvalidOperationException">
    /// The certificate is outside its validity period (NotAfter is exclusive), is not RSA with at least 2048 bits,
    /// does not carry exactly one critical EKU extension containing only the timeStamping purpose, lacks the
    /// digitalSignature key usage, or is a CA certificate.
    /// </exception>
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
