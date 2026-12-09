using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Options;

namespace Yeti.TimeStamping.Server;

public sealed class TimestampAuthority(ITimestampSigner signer, ITimestampClock clock,
    IOptions<TsaOptions> options, ILogger<TimestampAuthority> logger)
{
    private const string Sha256 = "2.16.840.1.101.3.4.2.1";
    private const string TstInfoOid = "1.2.840.113549.1.9.16.1.4";
    private static readonly Asn1Tag Context0 = new(TagClass.ContextSpecific, 0, true);

    public async Task<byte[]> RespondAsync(ReadOnlyMemory<byte> encodedRequest, CancellationToken cancellationToken,
        Func<bool>? tryAcquireSigningCapacity = null)
    {
        if (!Rfc3161TimestampRequest.TryDecode(encodedRequest, out var request, out var consumed) ||
            request is null || consumed != encodedRequest.Length || request.Version != 1)
            throw new TimestampRejectedException(2, "Malformed timestamp request.");
        var (algorithm, expectedLength) = request.HashAlgorithmId.Value switch
        {
            Sha256 => ("SHA-256", 32),
            "2.16.840.1.101.3.4.2.2" => ("SHA-384", 48),
            "2.16.840.1.101.3.4.2.3" => ("SHA-512", 64),
            _ => throw new TimestampRejectedException(0, "Only SHA-256, SHA-384 and SHA-512 are accepted.")
        };
        if (request.GetMessageHash().Length != expectedLength)
            throw new TimestampRejectedException(5, "The message imprint length does not match the algorithm.");
        if (request.HasExtensions)
            throw new TimestampRejectedException(16, "Request extensions are not supported.");
        var policy = options.Value.PolicyOid;
        if (string.IsNullOrWhiteSpace(policy))
            throw new InvalidOperationException("Configure a policy OID owned by the operator before issuing timestamps.");
        if (request.RequestedPolicyId is not null && request.RequestedPolicyId.Value != policy)
            throw new TimestampRejectedException(15, "The requested policy is not supported.");
        if (tryAcquireSigningCapacity is not null && !tryAcquireSigningCapacity())
            throw new SigningCapacityExceededException();

        var certificate = await signer.GetCertificateAsync(cancellationToken);
        var now = await clock.GetUtcNowAsync(cancellationToken);
        CertificateRules.Validate(certificate, now);
        var generationTime = DateTimeOffset.FromUnixTimeMilliseconds(now.ToUnixTimeMilliseconds());
        var info = EncodeInfo(request, policy, generationTime);
        var attributes = EncodeSignedAttributes(info, certificate);
        var digest = SHA256.HashData(attributes);
        var signature = await signer.SignDigestAsync(digest, cancellationToken);
        using var publicKey = certificate.GetRSAPublicKey();
        if (publicKey is null || !publicKey.VerifyHash(digest, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new CryptographicException("Signature does not match the configured TSA certificate.");

        var response = new AsnWriter(AsnEncodingRules.DER);
        using (response.PushSequence())
        {
            using (response.PushSequence())
                response.WriteInteger(0);
            response.WriteEncodedValue(EncodeToken(info, attributes, signature, certificate, request.RequestSignerCertificate));
        }
        var encodedResponse = response.Encode();
        logger.LogInformation(ServerEventIds.TimestampIssued,
            "Timestamp response issued. Hash algorithm: {HashAlgorithm}; message imprint: {MessageImprint}; TSA time (UTC): {TimestampUtc:O}.",
            algorithm, Convert.ToHexString(request.GetMessageHash().Span), generationTime.UtcDateTime);
        return encodedResponse;
    }

    public static byte[] Reject(int failureBit, string message)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        using (writer.PushSequence())
        {
            writer.WriteInteger(2);
            using (writer.PushSequence())
                writer.WriteCharacterString(UniversalTagNumber.UTF8String, message);
            var bits = new byte[failureBit / 8 + 1];
            bits[^1] = (byte)(0x80 >> (failureBit % 8));
            writer.WriteBitString(bits, 7 - failureBit % 8);
        }
        return writer.Encode();
    }

    private static byte[] EncodeInfo(Rfc3161TimestampRequest request, string policy, DateTimeOffset now)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteInteger(1);
            writer.WriteObjectIdentifier(policy);
            using (writer.PushSequence())
            {
                Algorithm(writer, request.HashAlgorithmId.Value!);
                writer.WriteOctetString(request.GetMessageHash().Span);
            }
            var serial = RandomNumberGenerator.GetBytes(20);
            serial[0] |= 1;
            writer.WriteIntegerUnsigned(serial);
            writer.WriteGeneralizedTime(now, omitFractionalSeconds: false);
            if (request.GetNonce() is { } nonce)
                writer.WriteInteger(nonce.Span);
        }
        return writer.Encode();
    }

    private static byte[] EncodeSignedAttributes(byte[] info, X509Certificate2 certificate)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSetOf())
        {
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier("1.2.840.113549.1.9.3");
                using (writer.PushSetOf())
                    writer.WriteObjectIdentifier(TstInfoOid);
            }
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier("1.2.840.113549.1.9.4");
                using (writer.PushSetOf())
                    writer.WriteOctetString(SHA256.HashData(info));
            }
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier("1.2.840.113549.1.9.16.2.47");
                using (writer.PushSetOf())
                using (writer.PushSequence())
                using (writer.PushSequence())
                using (writer.PushSequence())
                    writer.WriteOctetString(SHA256.HashData(certificate.RawData));
            }
        }
        return writer.Encode();
    }

    private static byte[] EncodeToken(byte[] info, byte[] attributes, byte[] signature,
        X509Certificate2 certificate, bool includeCertificate)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier("1.2.840.113549.1.7.2");
            using (writer.PushSequence(Context0))
            using (writer.PushSequence())
            {
                writer.WriteInteger(3);
                using (writer.PushSetOf())
                    Algorithm(writer, Sha256);
                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier(TstInfoOid);
                    using (writer.PushSequence(Context0))
                        writer.WriteOctetString(info);
                }
                if (includeCertificate)
                {
                    using (writer.PushSetOf(Context0))
                        writer.WriteEncodedValue(certificate.RawData);
                }
                using (writer.PushSetOf())
                using (writer.PushSequence())
                {
                    writer.WriteInteger(1);
                    using (writer.PushSequence())
                    {
                        writer.WriteEncodedValue(certificate.IssuerName.RawData);
                        writer.WriteIntegerUnsigned(certificate.GetSerialNumber().Reverse().ToArray());
                    }
                    Algorithm(writer, Sha256);
                    var taggedAttributes = (byte[])attributes.Clone();
                    taggedAttributes[0] = 0xA0;
                    writer.WriteEncodedValue(taggedAttributes);
                    Algorithm(writer, "1.2.840.113549.1.1.1", includeNull: true);
                    writer.WriteOctetString(signature);
                }
            }
        }
        return writer.Encode();
    }

    private static void Algorithm(AsnWriter writer, string oid, bool includeNull = false)
    {
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(oid);
            if (includeNull)
                writer.WriteNull();
        }
    }
}
