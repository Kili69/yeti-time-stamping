using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Yeti.TimeStamping.Server;

namespace Yeti.TimeStamping.Tests;

public sealed class ClockAndCertificateTests
{
    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(60, 500, true)]
    [InlineData(60, -500, true)]
    [InlineData(90, 500, true)]
    [InlineData(90, -500, true)]
    [InlineData(91, 0, false)]
    [InlineData(-1, 0, false)]
    [InlineData(0, 501, false)]
    [InlineData(0, -501, false)]
    public async Task ClockEnforcesExactAgeAndOffsetLimits(int ageSeconds, double offset, bool accepted)
    {
        var now = DateTimeOffset.UtcNow;
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, JsonSerializer.Serialize(
                new AttestedClock.ClockAttestation(now.AddSeconds(-ageSeconds), offset)));
            var clock = new AttestedClock(Options.Create(new TsaOptions { ClockAttestationPath = file }),
                new FixedTimeProvider(now), NullLogger<AttestedClock>.Instance);
            if (accepted)
                Assert.Equal(now, await clock.GetUtcNowAsync(default));
            else
                Assert.Equal(14, (await Assert.ThrowsAsync<TimestampRejectedException>(() =>
                    clock.GetUtcNowAsync(default))).FailureBit);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("{\"CheckedAtUtc\":\"2026-01-01T00:00:00Z\"}")]
    [InlineData("not json")]
    public async Task IncompleteAttestationNeverClaimsHealthyClock(string content)
    {
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, content);
            var clock = new AttestedClock(Options.Create(new TsaOptions { ClockAttestationPath = file }),
                TimeProvider.System, NullLogger<AttestedClock>.Instance);
            Assert.Equal(14, (await Assert.ThrowsAsync<TimestampRejectedException>(() =>
                clock.GetUtcNowAsync(default))).FailureBit);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task MissingAttestationFailsClosed()
    {
        var clock = new AttestedClock(Options.Create(new TsaOptions()),
            TimeProvider.System, NullLogger<AttestedClock>.Instance);
        Assert.Equal(14, (await Assert.ThrowsAsync<TimestampRejectedException>(() =>
            clock.GetUtcNowAsync(default))).FailureBit);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void CertificateMustHaveOnlyCriticalTimestampEku(bool critical, bool additionalEku)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=Invalid TSA", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var usages = new OidCollection
        {
            new(critical && !additionalEku ? "1.3.6.1.5.5.7.3.1" : CertificateRules.TimestampingEku)
        };
        if (additionalEku)
            usages.Add(new Oid("1.3.6.1.5.5.7.3.1"));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(usages, critical));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        Assert.Throws<InvalidOperationException>(() => CertificateRules.Validate(certificate, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void ExpiredCertificateIsRejected()
    {
        using var signer = new TestSigner();
        Assert.Throws<InvalidOperationException>(() =>
            CertificateRules.Validate(signer.Certificate, DateTimeOffset.UtcNow.AddDays(2)));
    }

    [Fact]
    public void TlsCannotUseTheTimestampingCertificate()
    {
        using var signer = new TestSigner();
        Assert.Throws<InvalidOperationException>(() =>
            TlsCertificateLoader.Validate(signer.Certificate, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void TlsRequiresItsOwnValidServerAuthenticationCertificateAndPrivateKey()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=tls.example.test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        TlsCertificateLoader.Validate(certificate, DateTimeOffset.UtcNow);
        Assert.Throws<InvalidOperationException>(() => CertificateRules.Validate(certificate, DateTimeOffset.UtcNow));
        Assert.Throws<InvalidOperationException>(() => TlsCertificateLoader.Validate(certificate, DateTimeOffset.UtcNow.AddDays(2)));
        using var publicCertificate = X509CertificateLoader.LoadCertificate(certificate.RawData);
        Assert.Throws<InvalidOperationException>(() => TlsCertificateLoader.Validate(publicCertificate, DateTimeOffset.UtcNow));
    }

    [WindowsFact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task CertificateStoreSignerIssuesVerifiableTimestamp()
    {
        using var key = CngKey.Create(CngAlgorithm.Rsa, $"Yeti.TimeStamping.Tests.{Guid.NewGuid():N}",
            new CngKeyCreationParameters
            {
                Parameters = { new CngProperty("Length", BitConverter.GetBytes(2048), CngPropertyOptions.None) }
            });
        try
        {
            using var source = new TestSigner(new RSACng(key));
            using var store = new X509Store("Yeti.TimeStamping.Tests", StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadWrite);
            store.Add(source.Certificate);
            try
            {
                var options = Options.Create(new TsaOptions
                {
                    CertificateThumbprint = source.Certificate.Thumbprint.ToLowerInvariant(),
                    CertificateStoreName = "Yeti.TimeStamping.Tests",
                    CertificateStoreLocation = StoreLocation.CurrentUser,
                    PolicyOid = TestSettings.Policy
                });
                using var signer = new CertificateStoreTimestampSigner(options);
                var authority = new TimestampAuthority(signer, new TestClock(), options,
                    NullLogger<TimestampAuthority>.Instance);
                var data = "On-prem signing"u8.ToArray();
                var request = System.Security.Cryptography.Pkcs.Rfc3161TimestampRequest.CreateFromData(
                    data, HashAlgorithmName.SHA256, requestSignerCertificates: true);
                var response = await authority.RespondAsync(request.Encode(), default);
                var token = request.ProcessResponse(response, out _);
                Assert.True(token.VerifySignatureForData(data, out var certificate));
                Assert.Equal(source.Certificate.Thumbprint, certificate!.Thumbprint);
            }
            finally
            {
                store.Remove(source.Certificate);
            }
        }
        finally
        {
            key.Delete();
        }
    }

    [WindowsFact]
    public async Task CertificateStoreSignerRejectsCertificateWithoutPrivateKey()
    {
        using var source = new TestSigner();
        using var publicCertificate = X509CertificateLoader.LoadCertificate(source.Certificate.RawData);
        using var store = new X509Store("Yeti.TimeStamping.Tests", StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        store.Add(publicCertificate);
        try
        {
            using var signer = new CertificateStoreTimestampSigner(Options.Create(new TsaOptions
            {
                CertificateThumbprint = publicCertificate.Thumbprint,
                CertificateStoreName = "Yeti.TimeStamping.Tests",
                CertificateStoreLocation = StoreLocation.CurrentUser
            }));
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                signer.GetCertificateAsync(default));
            Assert.Contains("private RSA key", exception.Message);
        }
        finally
        {
            store.Remove(publicCertificate);
        }
    }

    [WindowsFact]
    public async Task CertificateStoreSignerDoesNotFallBackToAnotherCertificate()
    {
        using var source = new TestSigner();
        using var store = new X509Store("Yeti.TimeStamping.Tests", StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        store.Add(source.Certificate);
        try
        {
            using var signer = new CertificateStoreTimestampSigner(Options.Create(new TsaOptions
            {
                CertificateThumbprint = new string('0', 40),
                CertificateStoreName = "Yeti.TimeStamping.Tests",
                CertificateStoreLocation = StoreLocation.CurrentUser
            }));
            await Assert.ThrowsAsync<InvalidOperationException>(() => signer.GetCertificateAsync(default));
        }
        finally
        {
            store.Remove(source.Certificate);
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    public sealed class WindowsFactAttribute : FactAttribute
    {
        public WindowsFactAttribute()
        {
            if (!OperatingSystem.IsWindows())
                Skip = "Requires the Windows certificate store.";
        }
    }
}
