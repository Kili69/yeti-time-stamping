using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Options;

namespace Yeti.TimeStamping.Server;

/// <summary>
/// Builds RFC 3161 timestamp responses (with the signingCertificateV2 attribute of RFC 5816) for validated requests.
/// Only SHA-256, SHA-384 and SHA-512 message imprints are accepted; tokens are always signed with RSA over SHA-256.
/// </summary>
/// <param name="signer">Provides the TSA certificate and performs the RSA signature.</param>
/// <param name="clock">Provides the trusted UTC time to embed.</param>
/// <param name="options">TSA settings; the policy OID is used here.</param>
/// <param name="logger">Logger for issued timestamps.</param>
public sealed class TimestampAuthority(ITimestampSigner signer, ITimestampClock clock,
    IOptions<TsaOptions> options, ILogger<TimestampAuthority> logger)
{
    /// <summary>OID of SHA-256, used for the message imprint check, digest algorithms and signed attributes.</summary>
    private const string Sha256 = "2.16.840.1.101.3.4.2.1";
    /// <summary>OID of <c>id-ct-TSTInfo</c>, the content type of the timestamp token.</summary>
    private const string TstInfoOid = "1.2.840.113549.1.9.16.1.4";
    /// <summary>Constructed context-specific tag [0] used for explicit and implicit CMS fields.</summary>
    private static readonly Asn1Tag Context0 = new(TagClass.ContextSpecific, 0, true);

    /// <summary>
    /// Validates an encoded timestamp request and returns a DER-encoded granted TimeStampResp.
    /// </summary>
    /// <param name="encodedRequest">The DER-encoded TimeStampReq.</param>
    /// <param name="cancellationToken">Token that cancels certificate loading, clock checks and signing.</param>
    /// <param name="tryAcquireSigningCapacity">
    /// Optional callback invoked after the request has been validated and before any signing work; return
    /// <see langword="false"/> if the global signing capacity is exhausted.
    /// </param>
    /// <returns>The DER-encoded TimeStampResp with status granted (0) and the signed token.</returns>
    /// <exception cref="TimestampRejectedException">
    /// The request or the clock is unacceptable. The failure bit follows RFC 3161 PKIFailureInfo: 0 badAlg,
    /// 2 badRequest, 5 badDataFormat, 14 timeNotAvailable, 15 unacceptedPolicy, 16 unacceptedExtension.
    /// </exception>
    /// <exception cref="SigningCapacityExceededException"><paramref name="tryAcquireSigningCapacity"/> returned <see langword="false"/>.</exception>
    /// <exception cref="InvalidOperationException">No policy OID is configured, or the signer certificate is unusable.</exception>
    /// <exception cref="CryptographicException">The produced signature does not verify against the TSA certificate.</exception>
    public async Task<byte[]> RespondAsync(ReadOnlyMemory<byte> encodedRequest, CancellationToken cancellationToken,
        Func<bool>? tryAcquireSigningCapacity = null)
    {
        // Strict decoding: trailing bytes or a version other than 1 are treated as a malformed request (badRequest).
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
        // A request naming a different policy is refused; a request without a policy gets the configured one.
        if (request.RequestedPolicyId is not null && request.RequestedPolicyId.Value != policy)
            throw new TimestampRejectedException(15, "The requested policy is not supported.");
        if (tryAcquireSigningCapacity is not null && !tryAcquireSigningCapacity())
            throw new SigningCapacityExceededException();

        var certificate = await signer.GetCertificateAsync(cancellationToken);
        var now = await clock.GetUtcNowAsync(cancellationToken);
        CertificateRules.Validate(certificate, now);
        // Truncate to whole milliseconds; the GeneralizedTime is written with fractional seconds.
        var generationTime = DateTimeOffset.FromUnixTimeMilliseconds(now.ToUnixTimeMilliseconds());
        var info = EncodeInfo(request, policy, generationTime);
        var attributes = EncodeSignedAttributes(info, certificate);
        var digest = SHA256.HashData(attributes);
        var signature = await signer.SignDigestAsync(digest, cancellationToken);
        // Verify our own signature before releasing the token so a wrong or swapped key never produces a bad token.
        using var publicKey = certificate.GetRSAPublicKey();
        if (publicKey is null || !publicKey.VerifyHash(digest, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new CryptographicException("Signature does not match the configured TSA certificate.");

        // TimeStampResp ::= SEQUENCE { status PKIStatusInfo (granted = 0), timeStampToken }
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

    /// <summary>
    /// Builds a DER-encoded TimeStampResp with status <c>rejection</c> (2), a status string and a failInfo bit.
    /// </summary>
    /// <param name="failureBit">RFC 3161 PKIFailureInfo bit number, for example 2 badRequest or 25 systemFailure.</param>
    /// <param name="message">Human-readable reason, sent as the UTF-8 status string.</param>
    /// <returns>The DER-encoded rejection response without a token.</returns>
    public static byte[] Reject(int failureBit, string message)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        using (writer.PushSequence())
        {
            writer.WriteInteger(2);
            using (writer.PushSequence())
                writer.WriteCharacterString(UniversalTagNumber.UTF8String, message);
            // BIT STRING numbers bits from the most significant bit of the first byte; the unused-bit count
            // keeps the encoding DER-minimal by ending the string at the last set bit.
            var bits = new byte[failureBit / 8 + 1];
            bits[^1] = (byte)(0x80 >> (failureBit % 8));
            writer.WriteBitString(bits, 7 - failureBit % 8);
        }
        return writer.Encode();
    }

    /// <summary>Encodes the TSTInfo structure (RFC 3161, section 2.4.2) that is the signed content of the token.</summary>
    /// <param name="request">The validated request supplying the message imprint and the optional nonce.</param>
    /// <param name="policy">The TSA policy OID to embed.</param>
    /// <param name="now">The generation time, already truncated to milliseconds.</param>
    /// <returns>The DER-encoded TSTInfo.</returns>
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
            // 160-bit random serial; forcing a non-zero first byte keeps it positive and non-zero in DER.
            var serial = RandomNumberGenerator.GetBytes(20);
            serial[0] |= 1;
            writer.WriteIntegerUnsigned(serial);
            writer.WriteGeneralizedTime(now, omitFractionalSeconds: false);
            // The nonce is echoed unchanged so the client can match the response to its request.
            if (request.GetNonce() is { } nonce)
                writer.WriteInteger(nonce.Span);
        }
        return writer.Encode();
    }

    /// <summary>
    /// Encodes the CMS signed attributes: content type, message digest and the RFC 5816 signingCertificateV2
    /// attribute that binds the token to the TSA certificate (identified by its SHA-256 hash).
    /// </summary>
    /// <param name="info">The encoded TSTInfo whose SHA-256 hash becomes the messageDigest attribute.</param>
    /// <param name="certificate">The TSA certificate to reference.</param>
    /// <returns>The DER-encoded SET OF attributes; this exact encoding is what gets signed.</returns>
    private static byte[] EncodeSignedAttributes(byte[] info, X509Certificate2 certificate)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSetOf())
        {
            using (writer.PushSequence())
            {
                // id-contentType
                writer.WriteObjectIdentifier("1.2.840.113549.1.9.3");
                using (writer.PushSetOf())
                    writer.WriteObjectIdentifier(TstInfoOid);
            }
            using (writer.PushSequence())
            {
                // id-messageDigest
                writer.WriteObjectIdentifier("1.2.840.113549.1.9.4");
                using (writer.PushSetOf())
                    writer.WriteOctetString(SHA256.HashData(info));
            }
            using (writer.PushSequence())
            {
                // id-aa-signingCertificateV2: SigningCertificateV2 / certs / ESSCertIDv2 with the default SHA-256 algorithm omitted.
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

    /// <summary>Encodes the timestamp token, a CMS ContentInfo holding a SignedData structure with one SignerInfo.</summary>
    /// <param name="info">The encoded TSTInfo (encapsulated content).</param>
    /// <param name="attributes">The encoded signed attributes that were signed.</param>
    /// <param name="signature">The RSA signature over the SHA-256 hash of <paramref name="attributes"/>.</param>
    /// <param name="certificate">The TSA certificate identifying the signer.</param>
    /// <param name="includeCertificate">Whether to embed the certificate, as asked by the request's certReq flag.</param>
    /// <returns>The DER-encoded TimeStampToken.</returns>
    private static byte[] EncodeToken(byte[] info, byte[] attributes, byte[] signature,
        X509Certificate2 certificate, bool includeCertificate)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            // id-signedData
            writer.WriteObjectIdentifier("1.2.840.113549.1.7.2");
            using (writer.PushSequence(Context0))
            using (writer.PushSequence())
            {
                // SignedData version 3 because the encapsulated content type is not id-data.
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
                    // SignerInfo version 1: the signer is identified by issuer and serial number.
                    writer.WriteInteger(1);
                    using (writer.PushSequence())
                    {
                        writer.WriteEncodedValue(certificate.IssuerName.RawData);
                        // GetSerialNumber returns little-endian bytes; DER needs big-endian.
                        writer.WriteIntegerUnsigned(certificate.GetSerialNumber().Reverse().ToArray());
                    }
                    Algorithm(writer, Sha256);
                    // The signature covers the SET OF encoding (tag 0x31); in SignerInfo the attributes are
                    // carried as implicit [0] (tag 0xA0) with identical contents.
                    var taggedAttributes = (byte[])attributes.Clone();
                    taggedAttributes[0] = 0xA0;
                    writer.WriteEncodedValue(taggedAttributes);
                    // rsaEncryption with explicit NULL parameters
                    Algorithm(writer, "1.2.840.113549.1.1.1", includeNull: true);
                    writer.WriteOctetString(signature);
                }
            }
        }
        return writer.Encode();
    }

    /// <summary>Writes an AlgorithmIdentifier.</summary>
    /// <param name="writer">The writer to append to.</param>
    /// <param name="oid">The algorithm OID.</param>
    /// <param name="includeNull">Whether to write an explicit NULL parameters field.</param>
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
