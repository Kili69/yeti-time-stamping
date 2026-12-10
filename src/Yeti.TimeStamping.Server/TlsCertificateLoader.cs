using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Yeti.TimeStamping.Server;

/// <summary>
/// Selects and validates the TLS server certificate for the HTTPS listener from the LocalMachine\My store.
/// </summary>
public static class TlsCertificateLoader
{
    /// <summary>
    /// Loads the TLS certificate from LocalMachine\My and verifies that its private key is accessible.
    /// </summary>
    /// <param name="thumbprint">
    /// SHA-1 thumbprint (40 hex characters) of the certificate to use, or <see langword="null"/>/empty to pick the
    /// best valid certificate automatically.
    /// </param>
    /// <returns>A copy of the selected certificate; the caller owns it and must dispose it.</returns>
    /// <exception cref="InvalidOperationException">
    /// The platform is not Windows, no suitable certificate exists, or the private key is inaccessible (for example
    /// the service identity lacks read permission).
    /// </exception>
    public static X509Certificate2 Load(string? thumbprint)
    {
        if (!OperatingSystem.IsWindows())
            throw new InvalidOperationException("Store-based TLS requires Windows.");
        using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        var certificates = store.Certificates;
        try
        {
            var selected = SelectCertificate(certificates.Cast<X509Certificate2>(), thumbprint, DateTimeOffset.UtcNow);
            try
            {
                using var rsa = selected.GetRSAPrivateKey();
                using var ecdsa = selected.GetECDsaPrivateKey();
                if (rsa is null && ecdsa is null)
                    throw new InvalidOperationException("The selected TLS certificate has no accessible private key.");
            }
            catch (CryptographicException exception)
            {
                throw new InvalidOperationException($"TLS private key {selected.Thumbprint} is inaccessible. Grant private-key read access to the server identity.", exception);
            }
            return new X509Certificate2(selected);
        }
        finally
        {
            // Dispose the store's instances; the returned copy is independent.
            foreach (var certificate in certificates)
                certificate.Dispose();
        }
    }

    /// <summary>
    /// Chooses the TLS certificate from a set of candidates (the store contents, injectable for tests).
    /// </summary>
    /// <param name="certificates">The candidate certificates.</param>
    /// <param name="thumbprint">
    /// Required thumbprint (40 hex characters, case-insensitive), or <see langword="null"/>/empty for automatic selection.
    /// </param>
    /// <param name="now">The UTC time used for validity checks.</param>
    /// <returns>
    /// The certificate with the given thumbprint (which must match exactly once and pass <see cref="Validate"/>);
    /// without a thumbprint, the valid certificate with the latest expiry, ties broken by thumbprint order.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The thumbprint is malformed, does not match exactly one certificate, or the chosen or any automatic candidate is invalid.
    /// </exception>
    public static X509Certificate2 SelectCertificate(IEnumerable<X509Certificate2> certificates, string? thumbprint, DateTimeOffset now)
    {
        if (!string.IsNullOrEmpty(thumbprint))
        {
            if (thumbprint.Length != 40 || !thumbprint.All(char.IsAsciiHexDigit))
                throw new InvalidOperationException("Configure a valid TLS certificate thumbprint.");
            var matches = certificates.Where(certificate =>
                string.Equals(certificate.Thumbprint, thumbprint, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 1)
                throw new InvalidOperationException("The TLS certificate must exist exactly once in LocalMachine\\My.");
            Validate(matches[0], now);
            return matches[0];
        }
        return certificates.Where(certificate => ValidationError(certificate, now) is null)
            .OrderByDescending(certificate => certificate.NotAfter.ToUniversalTime())
            .ThenBy(certificate => certificate.Thumbprint, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault() ?? throw new InvalidOperationException("No valid TLS server authentication certificate with a private key exists in LocalMachine\\My.");
    }

    /// <summary>Checks that a certificate is acceptable as TLS server certificate at a given time.</summary>
    /// <param name="certificate">The certificate to check.</param>
    /// <param name="now">The UTC time at which it must be valid.</param>
    /// <exception cref="InvalidOperationException">The certificate violates a rule described by <see cref="ValidationError"/>.</exception>
    public static void Validate(X509Certificate2 certificate, DateTimeOffset now)
    {
        var error = ValidationError(certificate, now);
        if (error is not null)
            throw new InvalidOperationException(error);
    }

    /// <summary>
    /// Applies the TLS certificate rules: an end-entity (non-CA) certificate with private key within its validity
    /// period (NotAfter exclusive); exactly one EKU extension that includes serverAuth; RSA of at least 2048 bits or
    /// ECDSA of at least 256 bits; and, if a key usage extension is present, the digitalSignature flag.
    /// </summary>
    /// <param name="certificate">The certificate to check.</param>
    /// <param name="now">The UTC time at which it must be valid.</param>
    /// <returns>An error message for the first violated rule, or <see langword="null"/> if the certificate is acceptable.</returns>
    private static string? ValidationError(X509Certificate2 certificate, DateTimeOffset now)
    {
        if (!certificate.HasPrivateKey || now < certificate.NotBefore.ToUniversalTime() ||
            now >= certificate.NotAfter.ToUniversalTime() ||
            certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(extension => extension.CertificateAuthority))
            return "The TLS certificate must be a valid end-entity certificate with a private key.";
        var usages = certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().ToArray();
        // 1.3.6.1.5.5.7.3.1 = id-kp-serverAuth
        if (usages.Length != 1 || !usages[0].EnhancedKeyUsages.Cast<Oid>().Any(oid => oid.Value == "1.3.6.1.5.5.7.3.1"))
            return "The TLS certificate must allow server authentication.";
        using var rsa = certificate.GetRSAPublicKey();
        using var ecdsa = certificate.GetECDsaPublicKey();
        if (!(rsa?.KeySize >= 2048 || ecdsa?.KeySize >= 256))
            return "The TLS certificate requires RSA with at least 2048 bits or ECDSA with at least 256 bits.";
        var keyUsages = certificate.Extensions.OfType<X509KeyUsageExtension>().ToArray();
        if (keyUsages.Length > 1 || keyUsages.Length == 1 &&
            !keyUsages[0].KeyUsages.HasFlag(X509KeyUsageFlags.DigitalSignature))
            return "The TLS certificate must allow digital signatures.";
        return null;
    }
}
