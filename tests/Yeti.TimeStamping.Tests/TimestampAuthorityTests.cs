using System.Formats.Asn1;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Yeti.TimeStamping.Server;

namespace Yeti.TimeStamping.Tests;

public sealed class TimestampAuthorityTests : IDisposable
{
    private readonly TestSigner signer = new();
    private readonly TestClock clock = new();
    private TimestampAuthority Authority => new(signer, clock, TestSettings.Options, NullLogger<TimestampAuthority>.Instance);

    [Theory]
    [InlineData("SHA256", true)]
    [InlineData("SHA384", true)]
    [InlineData("SHA512", true)]
    [InlineData("SHA256", false)]
    [InlineData("SHA384", false)]
    [InlineData("SHA512", false)]
    public async Task ResponseIsIndependentlyVerified(string algorithm, bool includeCertificate)
    {
        var hashAlgorithm = new HashAlgorithmName(algorithm);
        var data = "timestamp test"u8.ToArray();
        var nonce = new byte[] { 0xFE, 0xD1, 0x23, 0x45 };
        var request = Rfc3161TimestampRequest.CreateFromData(data, hashAlgorithm,
            new Oid(TestSettings.Policy), nonce, includeCertificate);
        var response = await Authority.RespondAsync(request.Encode(), default);
        var token = request.ProcessResponse(response, out var consumed);
        Assert.Equal(response.Length, consumed);
        Assert.Equal(TestSettings.Policy, token.TokenInfo.PolicyId.Value);
        var expectedTime = DateTimeOffset.FromUnixTimeMilliseconds(clock.Now.ToUnixTimeMilliseconds());
        Assert.InRange((token.TokenInfo.Timestamp - expectedTime).Ticks, -1, 1);
        var info = new AsnReader(token.TokenInfo.Encode(), AsnEncodingRules.DER).ReadSequence();
        info.ReadInteger();
        info.ReadObjectIdentifier();
        info.ReadSequence();
        info.ReadInteger();
        var encodedTime = Encoding.ASCII.GetString(info.ReadEncodedValue().Span[2..]);
        var fractional = clock.Now.Millisecond == 0 ? "" :
            "." + clock.Now.Millisecond.ToString("D3", CultureInfo.InvariantCulture).TrimEnd('0');
        Assert.Equal(clock.Now.UtcDateTime.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + fractional + "Z",
            encodedTime);
        Assert.Equal(request.GetNonce()!.Value.ToArray(), token.TokenInfo.GetNonce()!.Value.ToArray());
        Assert.False(token.TokenInfo.IsOrdering);
        Assert.Equal(includeCertificate ? 1 : 0, token.AsSignedCms().Certificates.Count);
        var candidates = new X509Certificate2Collection(signer.Certificate);
        Assert.True(token.VerifySignatureForData(data, out var verifiedCertificate, candidates));
        Assert.Equal(signer.Certificate.Thumbprint, verifiedCertificate!.Thumbprint);
        Assert.False(token.VerifySignatureForData("tampered"u8.ToArray(), out _, candidates));
        token.AsSignedCms().CheckSignature(candidates, verifySignatureOnly: true);
        Assert.Contains(token.AsSignedCms().SignerInfos[0].SignedAttributes.Cast<CryptographicAttributeObject>(),
            attribute => attribute.Oid.Value == "1.2.840.113549.1.9.16.2.47");
    }

    [Fact]
    public async Task RequestWithoutNonceOrPolicyReceivesConfiguredPolicy()
    {
        var request = Rfc3161TimestampRequest.CreateFromData("test"u8.ToArray(), HashAlgorithmName.SHA256,
            requestSignerCertificates: true);
        var token = request.ProcessResponse(await Authority.RespondAsync(request.Encode(), default), out _);
        Assert.Null(token.TokenInfo.GetNonce());
        Assert.Equal(TestSettings.Policy, token.TokenInfo.PolicyId.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(25)]
    public void RejectionHasCorrectRfcFailureBitAndNoToken(int bit)
    {
        var reader = new AsnReader(TimestampAuthority.Reject(bit, "Rejected"), AsnEncodingRules.DER);
        var response = reader.ReadSequence();
        var status = response.ReadSequence();
        Assert.Equal(2, (int)status.ReadInteger());
        Assert.Equal("Rejected", status.ReadSequence().ReadCharacterString(UniversalTagNumber.UTF8String));
        var bytes = status.ReadBitString(out var unusedBits);
        Assert.Equal(7 - bit % 8, unusedBits);
        Assert.Equal((byte)(0x80 >> (bit % 8)), bytes[bit / 8]);
        Assert.False(status.HasData);
        Assert.False(response.HasData);
        Assert.False(reader.HasData);
    }

    [Theory]
    [InlineData("SHA1")]
    [InlineData("MD5")]
    public async Task WeakHashesAreRejected(string algorithm)
    {
        var request = Rfc3161TimestampRequest.CreateFromData("test"u8.ToArray(), new HashAlgorithmName(algorithm));
        var exception = await Assert.ThrowsAsync<TimestampRejectedException>(() =>
            Authority.RespondAsync(request.Encode(), default));
        Assert.Equal(0, exception.FailureBit);
        Assert.Equal(0, signer.SignatureCount);
    }

    [Fact]
    public async Task UnsupportedPolicyIsRejected()
    {
        var request = Rfc3161TimestampRequest.CreateFromData("test"u8.ToArray(), HashAlgorithmName.SHA256,
            requestedPolicyId: new Oid("1.2.3.4"));
        var exception = await Assert.ThrowsAsync<TimestampRejectedException>(() =>
            Authority.RespondAsync(request.Encode(), default));
        Assert.Equal(15, exception.FailureBit);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AllUnsupportedExtensionsAreRejected(bool critical)
    {
        var extensions = new X509ExtensionCollection { new("1.2.3.4", new byte[] { 5, 0 }, critical) };
        var request = Rfc3161TimestampRequest.CreateFromData("test"u8.ToArray(), HashAlgorithmName.SHA256,
            extensions: extensions);
        var exception = await Assert.ThrowsAsync<TimestampRejectedException>(() =>
            Authority.RespondAsync(request.Encode(), default));
        Assert.Equal(16, exception.FailureBit);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(31)]
    [InlineData(33)]
    public async Task IncorrectImprintLengthIsRejected(int length)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteInteger(1);
            using (writer.PushSequence())
            {
                using (writer.PushSequence())
                    writer.WriteObjectIdentifier("2.16.840.1.101.3.4.2.1");
                writer.WriteOctetString(new byte[length]);
            }
        }
        var exception = await Assert.ThrowsAsync<TimestampRejectedException>(() =>
            Authority.RespondAsync(writer.Encode(), default));
        Assert.Equal(5, exception.FailureBit);
    }

    [Theory]
    [InlineData("")]
    [InlineData("00010203")]
    [InlineData("3000")]
    public async Task MalformedDerIsRejected(string hex)
    {
        var exception = await Assert.ThrowsAsync<TimestampRejectedException>(() =>
            Authority.RespondAsync(Convert.FromHexString(hex), default));
        Assert.Equal(2, exception.FailureBit);
    }

    [Fact]
    public async Task TrailingDataIsRejected()
    {
        var request = Rfc3161TimestampRequest.CreateFromData("test"u8.ToArray(), HashAlgorithmName.SHA256);
        var exception = await Assert.ThrowsAsync<TimestampRejectedException>(() =>
            Authority.RespondAsync(request.Encode().Append((byte)0).ToArray(), default));
        Assert.Equal(2, exception.FailureBit);
    }

    [Fact]
    public async Task ClockFailurePreventsSigning()
    {
        clock.Unavailable = true;
        var request = Rfc3161TimestampRequest.CreateFromData("test"u8.ToArray(), HashAlgorithmName.SHA256);
        var exception = await Assert.ThrowsAsync<TimestampRejectedException>(() =>
            Authority.RespondAsync(request.Encode(), default));
        Assert.Equal(14, exception.FailureBit);
        Assert.Equal(0, signer.SignatureCount);
    }

    [Fact]
    public async Task MismatchedSigningKeyIsNeverAccepted()
    {
        signer.ReturnInvalidSignature = true;
        var request = Rfc3161TimestampRequest.CreateFromData("test"u8.ToArray(), HashAlgorithmName.SHA256);
        await Assert.ThrowsAsync<CryptographicException>(() => Authority.RespondAsync(request.Encode(), default));
    }

    [Fact]
    public async Task SerialNumbersArePositiveAndDifferentForRepeatedRequests()
    {
        var request = Rfc3161TimestampRequest.CreateFromData("test"u8.ToArray(), HashAlgorithmName.SHA256);
        var serials = new HashSet<string>();
        for (var index = 0; index < 32; index++)
        {
            var token = request.ProcessResponse(await Authority.RespondAsync(request.Encode(), default), out _);
            var serial = token.TokenInfo.GetSerialNumber();
            Assert.True(serial.Length <= 21);
            Assert.True(serials.Add(Convert.ToHexString(serial.Span)));
        }
    }

    public void Dispose() => signer.Dispose();
}
