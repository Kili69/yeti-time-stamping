using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Options;
using Yeti.TimeStamping.Server;

namespace Yeti.TimeStamping.Tests;

public sealed class TestSigner : ITimestampSigner, IDisposable
{
    private readonly RSA rsa;
    public X509Certificate2 Certificate { get; }
    public bool ReturnInvalidSignature { get; set; }
    public bool CertificateUnavailable { get; set; }
    public int SignatureCount { get; private set; }

    public TestSigner(RSA? key = null)
    {
        rsa = key ?? RSA.Create(2048);
        var request = new CertificateRequest("CN=Test TSA", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new(CertificateRules.TimestampingEku) }, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        Certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    public Task<X509Certificate2> GetCertificateAsync(CancellationToken cancellationToken) => CertificateUnavailable
        ? throw new InvalidOperationException("sensitive certificate configuration")
        : Task.FromResult(Certificate);

    public Task<byte[]> SignDigestAsync(byte[] digest, CancellationToken cancellationToken)
    {
        SignatureCount++;
        return Task.FromResult(ReturnInvalidSignature ? new byte[256] :
            rsa.SignHash(digest, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    public void Dispose()
    {
        Certificate.Dispose();
        rsa.Dispose();
    }
}

public sealed class TestClock : ITimestampClock
{
    public DateTimeOffset Now { get; } = DateTimeOffset.UtcNow;
    public bool Unavailable { get; set; }
    public Task<DateTimeOffset> GetUtcNowAsync(CancellationToken cancellationToken) => Unavailable
        ? throw new TimestampRejectedException(14, "Clock is unavailable.")
        : Task.FromResult(Now);
}

public static class TestSettings
{
    public const string Policy = "1.3.6.1.4.1.55555.1";
    public static IOptions<TsaOptions> Options => Microsoft.Extensions.Options.Options.Create(
        new TsaOptions { PolicyOid = Policy });
}
