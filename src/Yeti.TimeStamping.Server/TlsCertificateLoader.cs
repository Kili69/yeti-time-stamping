using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Yeti.TimeStamping.Server;

public static class TlsCertificateLoader
{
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
            foreach (var certificate in certificates)
                certificate.Dispose();
        }
    }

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

    public static void Validate(X509Certificate2 certificate, DateTimeOffset now)
    {
        var error = ValidationError(certificate, now);
        if (error is not null)
            throw new InvalidOperationException(error);
    }

    private static string? ValidationError(X509Certificate2 certificate, DateTimeOffset now)
    {
        if (!certificate.HasPrivateKey || now < certificate.NotBefore.ToUniversalTime() ||
            now >= certificate.NotAfter.ToUniversalTime() ||
            certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(extension => extension.CertificateAuthority))
            return "The TLS certificate must be a valid end-entity certificate with a private key.";
        var usages = certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().ToArray();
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
