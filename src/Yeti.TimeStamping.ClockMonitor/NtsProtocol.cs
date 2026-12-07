using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Yeti.TimeStamping.ClockMonitor;

public sealed record NtsNegotiation(string Server, int Port, byte[][] Cookies);
public sealed record NtsRequest(byte[] Packet, byte[] UniqueIdentifier, int MaximumCookies);
public sealed record NtsResponse(byte[] Header, byte[][] Cookies);

public static class NtsProtocol
{
    public static byte[] KeyExchangeRequest => [0x80, 1, 0, 2, 0, 0, 0x80, 4, 0, 2, 0, 15, 0x80, 0, 0, 0];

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
            switch (type & 0x7fff)
            {
                case 0:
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
                    if (serverSeen || body.ContainsAnyInRange((byte)128, byte.MaxValue))
                        throw new ClockMeasurementException("Invalid NTS-KE server negotiation.");
                    server = Encoding.ASCII.GetString(body);
                    if (!ClockSourceOptions.IsValidHost(server))
                        throw new ClockMeasurementException("Invalid negotiated NTP host.");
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

    public static NtsResponse ParseResponse(NtsRequest request, byte[] response, byte[] key)
    {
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
                    throw new ClockMeasurementException("NTS response contains an unencrypted cookie or placeholder.");
                case 0x0404:
                    if (!identifierSeen || body.Length < 4)
                        throw new ClockMeasurementException("NTS response has no authenticated unique identifier.");
                    var nonceLength = BinaryPrimitives.ReadUInt16BigEndian(body);
                    var ciphertextLength = BinaryPrimitives.ReadUInt16BigEndian(body[2..]);
                    if (nonceLength == 0 || ciphertextLength < 16 ||
                        4 + Pad(nonceLength) + Pad(ciphertextLength) != body.Length)
                        throw new ClockMeasurementException("Invalid NTS authenticator lengths.");
                    var plaintext = NtsAesSiv.Decrypt(key,
                        body.Slice(4 + Pad(nonceLength), ciphertextLength).ToArray(),
                        response[..start], body.Slice(4, nonceLength).ToArray());
                    var cookies = new List<byte[]>();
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

    public static void WriteField(Stream output, ushort type, ReadOnlySpan<byte> body)
    {
        Span<byte> header = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(header, type);
        BinaryPrimitives.WriteUInt16BigEndian(header[2..], checked((ushort)(4 + Pad(body.Length))));
        output.Write(header);
        output.Write(body);
        output.Write(new byte[Pad(body.Length) - body.Length]);
    }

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

    private static int Pad(int length) => (length + 3) & ~3;
}
