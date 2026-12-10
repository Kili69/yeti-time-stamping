using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Yeti.TimeStamping.ClockMonitor;

/// <summary>Result of NTS-KE: where to send NTP requests and the initial cookies.</summary>
/// <param name="Server">Host name or address of the NTP server (the NTS-KE peer address unless the server named another host).</param>
/// <param name="Port">UDP port of the NTP server (123 unless negotiated otherwise).</param>
/// <param name="Cookies">Initial cookies, at most 8; each authenticates one NTP request.</param>
public sealed record NtsNegotiation(string Server, int Port, byte[][] Cookies);
/// <summary>An NTS-protected NTP request together with the data needed to validate its response.</summary>
/// <param name="Packet">The complete request packet: NTP header and extension fields.</param>
/// <param name="UniqueIdentifier">Random identifier the response must echo (binds the response to this request).</param>
/// <param name="MaximumCookies">Largest number of replacement cookies the response may contain (the request's cookie plus placeholders).</param>
public sealed record NtsRequest(byte[] Packet, byte[] UniqueIdentifier, int MaximumCookies);
/// <summary>An authenticated NTS response.</summary>
/// <param name="Header">The 48-byte NTP header, authenticated by the NTS authenticator.</param>
/// <param name="Cookies">Fresh cookies decrypted from the response.</param>
public sealed record NtsResponse(byte[] Header, byte[][] Cookies);

/// <summary>
/// Wire format of NTS (RFC 8915): the NTS-KE records exchanged over TLS and the NTP extension fields that
/// authenticate NTP packets.
/// </summary>
/// <remarks>
/// NTS-KE record: 16-bit type (top bit = critical) and 16-bit body length, followed by the body; types used here:
/// 0 End of Message, 1 Next Protocol, 2 Error, 3 Warning, 4 AEAD Algorithm, 5 New Cookie, 6 Server, 7 Port.
/// NTP extension field: 16-bit type, 16-bit total length (including the 4-byte header, padded to a multiple of 4);
/// types used here: 0x0104 Unique Identifier, 0x0204 NTS Cookie, 0x0304 Cookie Placeholder, 0x0404 NTS Authenticator
/// and Encrypted Extension Fields.
/// </remarks>
public static class NtsProtocol
{
    /// <summary>
    /// The NTS-KE request: critical Next Protocol record selecting NTPv4 (protocol 0), critical AEAD Algorithm record
    /// selecting AEAD_AES_SIV_CMAC_256 (15), and the critical End of Message record.
    /// </summary>
    public static byte[] KeyExchangeRequest => [0x80, 1, 0, 2, 0, 0, 0x80, 4, 0, 2, 0, 15, 0x80, 0, 0, 0];

    /// <summary>
    /// Parses and validates the server's NTS-KE response.
    /// </summary>
    /// <param name="response">All records of the response, ending with End of Message.</param>
    /// <param name="defaultServer">NTP server to use when the response contains no Server record.</param>
    /// <returns>The negotiated server, port and cookies.</returns>
    /// <exception cref="ClockMeasurementException">The response is malformed or incomplete, reports an error or warning,
    /// does not select NTPv4 and AES-SIV-CMAC-256, repeats single-instance records, contains an invalid server or port,
    /// or contains an unknown critical record.</exception>
    /// <remarks>
    /// Unknown non-critical records are ignored, unknown critical ones are rejected (RFC 8915 section 4).
    /// More than 8 cookies are truncated to 8.
    /// </remarks>
    public static NtsNegotiation ParseKeyExchangeResponse(ReadOnlySpan<byte> response, string defaultServer)
    {
        var protocolSeen = false;
        var aeadSeen = false;
        var serverSeen = false;
        var portSeen = false;
        var server = defaultServer;
        var port = 123;
        var cookies = new List<byte[]>();
        var offset = 0;
        while (offset < response.Length)
        {
            if (response.Length > 65536 || response.Length - offset < 4)
                throw new ClockMeasurementException("Invalid NTS-KE message length.");
            var type = BinaryPrimitives.ReadUInt16BigEndian(response[offset..]);
            var length = BinaryPrimitives.ReadUInt16BigEndian(response[(offset + 2)..]);
            offset += 4;
            if (length > response.Length - offset)
                throw new ClockMeasurementException("Truncated NTS-KE record.");
            var body = response.Slice(offset, length);
            offset += length;
            // Mask off the critical bit; it is checked per record type below.
            switch (type & 0x7fff)
            {
                case 0:
                    // End of Message: must be critical, empty, last, and all mandatory records must have been seen.
                    if (type != 0x8000 || length != 0 || offset != response.Length ||
                        !protocolSeen || !aeadSeen || cookies.Count == 0)
                        throw new ClockMeasurementException("Incomplete NTS-KE negotiation.");
                    return new NtsNegotiation(server, port, cookies.ToArray());
                case 1:
                    if (type != 0x8001 || protocolSeen || length != 2 || BinaryPrimitives.ReadUInt16BigEndian(body) != 0)
                        throw new ClockMeasurementException("NTS-KE did not select NTPv4.");
                    protocolSeen = true;
                    break;
                case 2 or 3:
                    throw new ClockMeasurementException("NTS-KE server returned an error or unsupported warning.");
                case 4:
                    if (aeadSeen || length != 2 || BinaryPrimitives.ReadUInt16BigEndian(body) != 15)
                        throw new ClockMeasurementException("NTS-KE did not select AES-SIV-CMAC-256.");
                    aeadSeen = true;
                    break;
                case 5:
                    if (length is 0 or > 1024)
                        throw new ClockMeasurementException("Invalid NTS cookie length.");
                    if (cookies.Count < 8)
                        cookies.Add(body.ToArray());
                    break;
                case 6:
                    // Server record: ASCII host name or IP address only.
                    if (serverSeen || body.ContainsAnyInRange((byte)128, byte.MaxValue))
                        throw new ClockMeasurementException("Invalid NTS-KE server negotiation.");
                    server = Encoding.ASCII.GetString(body);
                    if (!ClockSourceOptions.IsValidHost(server))
                        throw new ClockMeasurementException("Invalid negotiated NTP host.");
                    // Make DNS names fully qualified with a trailing dot.
                    if (Uri.CheckHostName(server) == UriHostNameType.Dns && !server.EndsWith('.'))
                        server += ".";
                    serverSeen = true;
                    break;
                case 7:
                    if (portSeen || length != 2 || BinaryPrimitives.ReadUInt16BigEndian(body) == 0)
                        throw new ClockMeasurementException("Invalid NTS-KE port negotiation.");
                    port = BinaryPrimitives.ReadUInt16BigEndian(body);
                    portSeen = true;
                    break;
                default:
                    if ((type & 0x8000) != 0)
                        throw new ClockMeasurementException("Unrecognized critical NTS-KE record.");
                    break;
            }
        }
        throw new ClockMeasurementException("NTS-KE response has no End of Message record.");
    }

    /// <summary>
    /// Builds an NTS-protected NTP request.
    /// </summary>
    /// <param name="header">The 48-byte NTP request header.</param>
    /// <param name="cookie">The cookie to spend on this request.</param>
    /// <param name="key">The client-to-server key.</param>
    /// <param name="remainingCookies">Number of cookies still held after spending <paramref name="cookie"/>.</param>
    /// <returns>The request packet and the data needed to validate the response.</returns>
    /// <remarks>
    /// Layout: header, Unique Identifier (32 random bytes), the cookie, cookie placeholders, then the authenticator.
    /// Placeholders (zero bodies of the cookie's length) ask the server for additional cookies so that the client ends up
    /// with up to 8; they are only added while the packet stays within 1280 bytes including the authenticator (40 bytes
    /// for the empty-plaintext authenticator with a 16-byte nonce).
    /// </remarks>
    public static NtsRequest CreateRequest(byte[] header, byte[] cookie, byte[] key, int remainingCookies)
    {
        var identifier = RandomNumberGenerator.GetBytes(32);
        using var packet = new MemoryStream();
        packet.Write(header);
        WriteField(packet, 0x0104, identifier);
        WriteField(packet, 0x0204, cookie);
        var placeholders = 0;
        while (placeholders < Math.Clamp(7 - remainingCookies, 0, 7) &&
            packet.Length + 4 + Pad(cookie.Length) + 40 <= 1280)
        {
            WriteField(packet, 0x0304, new byte[cookie.Length]);
            placeholders++;
        }
        WriteAuthenticator(packet, key, []);
        return new NtsRequest(packet.ToArray(), identifier, placeholders + 1);
    }

    /// <summary>
    /// Authenticates an NTS response and extracts its header and replacement cookies.
    /// </summary>
    /// <param name="request">The request this response must answer.</param>
    /// <param name="response">The raw NTP response packet.</param>
    /// <param name="key">The server-to-client key.</param>
    /// <returns>The authenticated NTP header and the decrypted cookies.</returns>
    /// <exception cref="ClockMeasurementException">The packet is malformed, does not echo the request's unique identifier,
    /// carries unencrypted cookies, lacks or fails the authenticator, or contains an invalid number or length of cookies.</exception>
    /// <remarks>
    /// The authenticator is verified over everything that precedes it (header and earlier extension fields) plus its nonce.
    /// The unique identifier must come before the authenticator, so that it is covered by it.
    /// </remarks>
    public static NtsResponse ParseResponse(NtsRequest request, byte[] response, byte[] key)
    {
        // Byte 0 bits 3-5 are the NTP version; the mode and other header fields are validated later by NtpProtocol.
        if (response.Length < 48 || response.Length > 65507 || ((response[0] >> 3) & 7) != 4)
            throw new ClockMeasurementException("Invalid NTS-protected NTPv4 response.");
        var offset = 48;
        var identifierSeen = false;
        while (offset < response.Length)
        {
            var start = offset;
            var type = ReadField(response, ref offset, out var body);
            switch (type)
            {
                case 0x0104:
                    if (identifierSeen || !body.SequenceEqual(request.UniqueIdentifier))
                        throw new ClockMeasurementException("NTS response does not match the outstanding unique identifier.");
                    identifierSeen = true;
                    break;
                case 0x0204 or 0x0304:
                    // Cookies may only come back inside the encrypted part.
                    throw new ClockMeasurementException("NTS response contains an unencrypted cookie or placeholder.");
                case 0x0404:
                    if (!identifierSeen || body.Length < 4)
                        throw new ClockMeasurementException("NTS response has no authenticated unique identifier.");
                    var nonceLength = BinaryPrimitives.ReadUInt16BigEndian(body);
                    var ciphertextLength = BinaryPrimitives.ReadUInt16BigEndian(body[2..]);
                    if (nonceLength == 0 || ciphertextLength < 16 ||
                        4 + Pad(nonceLength) + Pad(ciphertextLength) != body.Length)
                        throw new ClockMeasurementException("Invalid NTS authenticator lengths.");
                    // Associated data: the packet bytes before this field, and the nonce.
                    var plaintext = NtsAesSiv.Decrypt(key,
                        body.Slice(4 + Pad(nonceLength), ciphertextLength).ToArray(),
                        response[..start], body.Slice(4, nonceLength).ToArray());
                    var cookies = new List<byte[]>();
                    // The decrypted part is a list of extension fields; only cookies are expected, bounded by what was requested.
                    var encryptedOffset = 0;
                    while (encryptedOffset < plaintext.Length)
                    {
                        var encryptedType = ReadField(plaintext, ref encryptedOffset, out var encryptedBody);
                        if (encryptedType == 0x0204)
                        {
                            if (encryptedBody.Length is 0 or > 1024 || cookies.Count >= request.MaximumCookies)
                                throw new ClockMeasurementException("Invalid number or length of returned NTS cookies.");
                            cookies.Add(encryptedBody.ToArray());
                        }
                        else if (encryptedType is 0x0104 or 0x0304 or 0x0404)
                            throw new ClockMeasurementException("Invalid encrypted NTS extension.");
                    }
                    if (cookies.Count == 0)
                        throw new ClockMeasurementException("NTS response contains no encrypted replacement cookie.");
                    // RFC 8915: extensions after the authenticator are unauthenticated and discarded.
                    return new NtsResponse(response[..48], cookies.ToArray());
            }
        }
        throw new ClockMeasurementException("NTS response is not authenticated.");
    }

    /// <summary>
    /// Appends an NTP extension field to a packet.
    /// </summary>
    /// <param name="output">The packet being built.</param>
    /// <param name="type">The extension field type.</param>
    /// <param name="body">The field body; zero padding to a multiple of 4 bytes is added.</param>
    /// <exception cref="OverflowException">The padded field does not fit the 16-bit length.</exception>
    public static void WriteField(Stream output, ushort type, ReadOnlySpan<byte> body)
    {
        Span<byte> header = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(header, type);
        BinaryPrimitives.WriteUInt16BigEndian(header[2..], checked((ushort)(4 + Pad(body.Length))));
        output.Write(header);
        output.Write(body);
        output.Write(new byte[Pad(body.Length) - body.Length]);
    }

    /// <summary>
    /// Appends the NTS Authenticator and Encrypted Extension Fields field, which authenticates everything written so far.
    /// </summary>
    /// <param name="packet">The packet; it must contain the NTP header and all extension fields except the authenticator.</param>
    /// <param name="key">The client-to-server key.</param>
    /// <param name="plaintext">Extension fields to encrypt into the authenticator (empty for requests).</param>
    /// <remarks>
    /// Body layout: nonce length (2 bytes), ciphertext length (2 bytes), nonce (16 random bytes), ciphertext (AES-SIV tag
    /// plus encrypted data), the last two padded to 4 bytes. The associated data is the packet so far and the nonce.
    /// </remarks>
    public static void WriteAuthenticator(MemoryStream packet, byte[] key, byte[] plaintext)
    {
        var nonce = RandomNumberGenerator.GetBytes(16);
        var ciphertext = NtsAesSiv.Encrypt(key, plaintext, packet.ToArray(), nonce);
        var body = new byte[4 + nonce.Length + Pad(ciphertext.Length)];
        BinaryPrimitives.WriteUInt16BigEndian(body, (ushort)nonce.Length);
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(2), checked((ushort)ciphertext.Length));
        nonce.CopyTo(body, 4);
        ciphertext.CopyTo(body, 4 + nonce.Length);
        WriteField(packet, 0x0404, body);
    }

    /// <summary>
    /// Reads one NTP extension field and advances past it.
    /// </summary>
    /// <param name="packet">The packet or decrypted field list.</param>
    /// <param name="offset">Start of the field; advanced to the start of the next field.</param>
    /// <param name="body">The field body without the 4-byte header (including padding).</param>
    /// <returns>The field type.</returns>
    /// <exception cref="ClockMeasurementException">The field is truncated or its length is invalid.</exception>
    private static ushort ReadField(byte[] packet, ref int offset, out ReadOnlySpan<byte> body)
    {
        if (packet.Length - offset < 4)
            throw new ClockMeasurementException("Truncated NTS extension field.");
        var type = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(offset));
        var length = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(offset + 2));
        if (length < 4 || length % 4 != 0 || length > packet.Length - offset)
            throw new ClockMeasurementException("Invalid NTS extension field length.");
        body = packet.AsSpan(offset + 4, length - 4);
        offset += length;
        return type;
    }

    /// <summary>Rounds a length up to the next multiple of 4 (NTP extension field alignment).</summary>
    /// <param name="length">The unpadded length.</param>
    /// <returns>The padded length.</returns>
    private static int Pad(int length) => (length + 3) & ~3;
}
