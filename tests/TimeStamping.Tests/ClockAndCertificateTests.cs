using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TimeStamping.Server;

namespace TimeStamping.Tests;

public sealed class ClockAndCertificateTests
{
    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(60, 500, true)]
    [InlineData(60, -500, true)]
    [InlineData(61, 0, false)]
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

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
