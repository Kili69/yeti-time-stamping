using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Options;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using Yeti.TimeStamping.ClockMonitor;

namespace Yeti.TimeStamping.Tests;

public sealed class NtsTests
{
    [Fact]
    public void AesSivMatchesRfc5297ShortPlaintextVector()
    {
        var key = Convert.FromHexString("fffefdfcfbfaf9f8f7f6f5f4f3f2f1f0f0f1f2f3f4f5f6f7f8f9fafbfcfdfeff");
        var data = Convert.FromHexString("101112131415161718191a1b1c1d1e1f2021222324252627");
        var plaintext = Convert.FromHexString("112233445566778899aabbccddee");
        var expected = Convert.FromHexString("85632d07c6e8f37f950acd320a2ecc9340c02b9690c4dc04daef7f6afe5c");
        Assert.Equal(expected, NtsAesSiv.Encrypt(key, plaintext, data));
        Assert.Equal(plaintext, NtsAesSiv.Decrypt(key, expected, data));
    }

    [Fact]
    public void AesSivMatchesRfc5297NonceBasedMultiblockVector()
    {
        var key = Convert.FromHexString("7f7e7d7c7b7a79787776757473727170404142434445464748494a4b4c4d4e4f");
        var data = new[]
        {
            Convert.FromHexString("00112233445566778899aabbccddeeffdeaddadadeaddadaffeeddccbbaa99887766554433221100"),
            Convert.FromHexString("102030405060708090a0"),
            Convert.FromHexString("09f911029d74e35bd84156c5635688c0")
        };
        var plaintext = Convert.FromHexString("7468697320697320736f6d6520706c61696e7465787420746f20656e6372797074207573696e67205349562d414553");
        var expected = Convert.FromHexString("7bdb6e3b432667eb06f4d14bff2fbd0fcb900f2fddbe404326601965c889bf17dba77ceb094fa663b7a3f748ba8af829ea64ad544a272e9c485b62a3fd5c0d");
        Assert.Equal(expected, NtsAesSiv.Encrypt(key, plaintext, data));
        Assert.Equal(plaintext, NtsAesSiv.Decrypt(key, expected, data));
    }

    [Theory]
    [InlineData("header")]
    [InlineData("identifier")]
    [InlineData("nonce")]
    [InlineData("tag")]
    [InlineData("ciphertext")]
    [InlineData("wrong-key")]
    [InlineData("unprotected")]
    [InlineData("duplicate-id")]
    [InlineData("length")]
    public void UnauthenticatedOrReplayedNtsPacketsAreRejected(string fault)
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var header = NtpProtocol.CreateRequest(DateTimeOffset.UtcNow);
        var request = NtsProtocol.CreateRequest(header, new byte[32], key, 7);
        var response = ProtectedResponse(request, key, fault == "duplicate-id");
        switch (fault)
        {
            case "header": response[1] ^= 1; break;
            case "identifier": response[52] ^= 1; break;
            case "nonce": response[92] ^= 1; break;
            case "tag": response[108] ^= 1; break;
            case "ciphertext": response[^1] ^= 1; break;
            case "wrong-key": key[0] ^= 1; break;
            case "unprotected": response = response[..48]; break;
            case "length": response[50] = 0xff; break;
        }
        Assert.Throws<ClockMeasurementException>(() => NtsProtocol.ParseResponse(request, response, key));
    }

    [Theory]
    [InlineData("missing-end")]
    [InlineData("missing-cookie")]
    [InlineData("duplicate-protocol")]
    [InlineData("wrong-aead")]
    [InlineData("unknown-critical")]
    [InlineData("error")]
    [InlineData("truncated")]
    [InlineData("after-end")]
    public void InvalidKeyNegotiationsAreRejected(string fault)
    {
        using var response = new MemoryStream();
        WriteRecord(response, 0x8001, [0, 0]);
        WriteRecord(response, 4, fault == "wrong-aead" ? [0, 1] : [0, 15]);
        if (fault != "missing-cookie")
            WriteRecord(response, 5, new byte[32]);
        if (fault == "duplicate-protocol") WriteRecord(response, 0x8001, [0, 0]);
        if (fault == "unknown-critical") WriteRecord(response, 0x8010, []);
        if (fault == "error") WriteRecord(response, 0x8002, [0, 1]);
        if (fault != "missing-end") WriteRecord(response, 0x8000, []);
        if (fault == "after-end") WriteRecord(response, 5, new byte[32]);
        var packet = response.ToArray();
        if (fault == "truncated") packet = packet[..^1];
        Assert.Throws<ClockMeasurementException>(() => NtsProtocol.ParseKeyExchangeResponse(packet, "127.0.0.1"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Tls13ExporterAndAuthenticatedUdpWorkTogetherAndReuseCookies(bool includeServerName)
    {
        using var certificate = CreateCertificate();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var source = new ClockSourceOptions { Protocol = "nts", Server = "localhost", Port = ((IPEndPoint)listener.LocalEndpoint).Port };
        var server = ServeKeyExchangeAsync(listener, certificate, ((IPEndPoint)udp.Client.LocalEndPoint!).Port,
            timeout.Token, includeServerName: includeServerName);
        using var probe = new NtsClockProbe(source, Options.Create(new ClockMonitorOptions
        {
            TimeoutSeconds = 5, MaximumRoundTripMilliseconds = 1000, MaximumRootDistanceMilliseconds = 1000
        }), TimeProvider.System)
        {
            EstablishSession = (configured, token) => NtsKeyExchange.EstablishAsync(configured, token, certificate)
        };
        var volley = Task.Run(async () =>
        {
            var keys = await server;
            for (var index = 0; index < 2; index++)
            {
                var received = await udp.ReceiveAsync(timeout.Token);
                VerifyClientPacket(received.Buffer, keys.ClientKey);
                var request = new NtsRequest(received.Buffer, received.Buffer[52..84], 1);
                await udp.SendAsync(ProtectedResponse(request, keys.ServerKey), received.RemoteEndPoint, timeout.Token);
            }
        }, timeout.Token);
        try
        {
            var first = await probe.MeasureAsync(timeout.Token);
            var second = await probe.MeasureAsync(timeout.Token);
            await volley;
            Assert.InRange(Math.Abs(first.OffsetMilliseconds), 0, 500);
            Assert.InRange(Math.Abs(second.OffsetMilliseconds), 0, 500);
            Assert.False(listener.Pending());
        }
        finally
        {
            timeout.Cancel();
            listener.Stop();
            try { await volley.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
        }
    }

    [Theory]
    [InlineData("untrusted")]
    [InlineData("hostname")]
    [InlineData("expired")]
    [InlineData("alpn")]
    [InlineData("tls12")]
    public async Task InvalidTlsPeersCannotEstablishNtsKeys(string fault)
    {
        using var certificate = CreateCertificate(fault == "hostname" ? "wrong.example.test" : "localhost",
            expired: fault == "expired");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var source = new ClockSourceOptions { Protocol = "nts", Server = "localhost", Port = ((IPEndPoint)listener.LocalEndpoint).Port };
        var server = ServeKeyExchangeAsync(listener, certificate, 123, timeout.Token,
            fault == "alpn" ? "wrong/1" : "ntske/1", fault == "tls12");
        try
        {
            var exception = await Record.ExceptionAsync(async () =>
            {
                using var session = await NtsKeyExchange.EstablishAsync(source, timeout.Token,
                    fault == "untrusted" ? null : certificate);
            });
            Assert.True(exception is ClockMeasurementException or TlsFatalAlert or TlsFatalAlertReceived, exception?.ToString());
        }
        finally
        {
            timeout.Cancel();
            listener.Stop();
            try { await server.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException) { }
        }
    }

    [Fact]
    public async Task MissingTlsReplyTimesOutAndCallerCancellationIsPreserved()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var source = new ClockSourceOptions { Protocol = "nts", Server = "127.0.0.1", Port = ((IPEndPoint)listener.LocalEndpoint).Port };
        using var probe = new NtsClockProbe(source, Options.Create(new ClockMonitorOptions { TimeoutSeconds = 1 }), TimeProvider.System);
        try
        {
            var accept = listener.AcceptTcpClientAsync();
            var measurement = probe.MeasureAsync(default);
            using var accepted = await accept.WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.ThrowsAsync<TimeoutException>(() => measurement);
            await Assert.ThrowsAsync<ClockMeasurementException>(() => probe.MeasureAsync(default));
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probe.MeasureAsync(cancelled.Token));
        }
        finally { listener.Stop(); }
    }

    private static byte[] ProtectedResponse(NtsRequest request, byte[] key, bool duplicateIdentifier = false)
    {
        var now = DateTimeOffset.UtcNow;
        var header = NtpProtocol.CreateRequest(now);
        header[0] = 0x24;
        header[1] = 1;
        NtpProtocol.CreateRequest(now.AddSeconds(-1)).AsSpan(40, 8).CopyTo(header.AsSpan(16));
        request.Packet.AsSpan(40, 8).CopyTo(header.AsSpan(24));
        header.AsSpan(40, 8).CopyTo(header.AsSpan(32));
        using var packet = new MemoryStream();
        packet.Write(header);
        NtsProtocol.WriteField(packet, 0x0104, request.UniqueIdentifier);
        if (duplicateIdentifier) NtsProtocol.WriteField(packet, 0x0104, request.UniqueIdentifier);
        using var plaintext = new MemoryStream();
        NtsProtocol.WriteField(plaintext, 0x0204, RandomNumberGenerator.GetBytes(32));
        NtsProtocol.WriteAuthenticator(packet, key, plaintext.ToArray());
        return packet.ToArray();
    }

    private static void VerifyClientPacket(byte[] packet, byte[] key)
    {
        var offset = 48;
        while (offset < packet.Length)
        {
            var type = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(offset));
            var length = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(offset + 2));
            if (type == 0x0404)
            {
                var body = packet.AsSpan(offset + 4, length - 4);
                var nonceLength = BinaryPrimitives.ReadUInt16BigEndian(body);
                var ciphertextLength = BinaryPrimitives.ReadUInt16BigEndian(body[2..]);
                Assert.Empty(NtsAesSiv.Decrypt(key, body.Slice(4 + nonceLength, ciphertextLength).ToArray(),
                    packet[..offset], body.Slice(4, nonceLength).ToArray()));
                return;
            }
            offset += length;
        }
        Assert.Fail("NTS request has no authenticator.");
    }

    private static async Task<(byte[] ClientKey, byte[] ServerKey)> ServeKeyExchangeAsync(TcpListener listener,
        X509Certificate2 certificate, int udpPort, CancellationToken token, string alpn = "ntske/1", bool tls12 = false,
        bool includeServerName = true)
    {
        using var client = await listener.AcceptTcpClientAsync(token);
        using var registration = token.Register(client.Dispose);
        return await Task.Run(() =>
        {
            var peer = new TestTlsServer(certificate, alpn, tls12);
            var protocol = new TlsServerProtocol(client.GetStream());
            try
            {
                protocol.Accept(peer);
                var request = new byte[NtsProtocol.KeyExchangeRequest.Length];
                protocol.Stream.ReadExactly(request);
                Assert.Equal(NtsProtocol.KeyExchangeRequest, request);
                using var response = new MemoryStream();
                WriteRecord(response, 0x8001, [0, 0]);
                WriteRecord(response, 4, [0, 15]);
                for (var index = 0; index < 8; index++) WriteRecord(response, 5, new byte[32]);
                if (includeServerName)
                    WriteRecord(response, 6, "127.0.0.1"u8.ToArray());
                var port = new byte[2];
                BinaryPrimitives.WriteUInt16BigEndian(port, (ushort)udpPort);
                WriteRecord(response, 7, port);
                WriteRecord(response, 0x8000, []);
                protocol.Stream.Write(response.ToArray());
                return (peer.ClientKey, peer.ServerKey);
            }
            finally { protocol.Close(); }
        }, token);
    }

    private static void WriteRecord(Stream stream, ushort type, byte[] body)
    {
        var header = new byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(header, type);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(2), (ushort)body.Length);
        stream.Write(header);
        stream.Write(body);
    }

    private static X509Certificate2 CreateCertificate(string host = "localhost", bool expired = false)
    {
        using var rsa = RSA.Create(2048);
        var request = new System.Security.Cryptography.X509Certificates.CertificateRequest($"CN={host}", rsa,
            System.Security.Cryptography.HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyCertSign, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(host);
        request.CertificateExtensions.Add(names.Build());
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(expired ? -1 : 1));
    }

    private sealed class TestTlsServer(X509Certificate2 certificate, string alpn, bool tls12)
        : DefaultTlsServer(new BcTlsCrypto())
    {
        public byte[] ClientKey { get; private set; } = [];
        public byte[] ServerKey { get; private set; } = [];
        protected override ProtocolVersion[] GetSupportedVersions() => [tls12 ? ProtocolVersion.TLSv12 : ProtocolVersion.TLSv13];
        protected override IList<ProtocolName> GetProtocolNames() => [ProtocolName.AsUtf8Encoding(alpn)];
        public override TlsCredentials GetCredentials() => GetRsaSignerCredentials();
        protected override TlsCredentialedSigner GetRsaSignerCredentials()
        {
            using var rsa = certificate.GetRSAPrivateKey()!;
            return new BcDefaultTlsCredentialedSigner(new TlsCryptoParameters(m_context), (BcTlsCrypto)Crypto,
                PrivateKeyFactory.CreateKey(rsa.ExportPkcs8PrivateKey()),
                new Org.BouncyCastle.Tls.Certificate([], [new CertificateEntry(Crypto.CreateCertificate(certificate.RawData), null)]),
                SignatureAndHashAlgorithm.rsa_pss_rsae_sha256);
        }
        public override void NotifyHandshakeComplete()
        {
            base.NotifyHandshakeComplete();
            ClientKey = m_context.ExportKeyingMaterial("EXPORTER-network-time-security", [0, 0, 0, 15, 0], 32);
            ServerKey = m_context.ExportKeyingMaterial("EXPORTER-network-time-security", [0, 0, 0, 15, 1], 32);
        }
    }
}
