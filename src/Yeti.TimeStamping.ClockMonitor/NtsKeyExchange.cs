using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;

namespace Yeti.TimeStamping.ClockMonitor;

/// <summary>
/// Keys and cookies negotiated by NTS key establishment (NTS-KE) for authenticating NTP exchanges.
/// </summary>
/// <remarks>Disposing the session zeroes the keys and cookies.</remarks>
/// <param name="negotiation">The negotiated NTP server, port and initial cookies.</param>
/// <param name="clientKey">Client-to-server (C2S) key used to authenticate requests (32 bytes).</param>
/// <param name="serverKey">Server-to-client (S2C) key used to authenticate and decrypt responses (32 bytes).</param>
public sealed class NtsSession(NtsNegotiation negotiation, byte[] clientKey, byte[] serverKey) : IDisposable
{
    /// <summary>Host name or address of the NTP server to query, as negotiated by NTS-KE.</summary>
    public string Server { get; } = negotiation.Server;
    /// <summary>UDP port of the NTP server.</summary>
    public int Port { get; } = negotiation.Port;
    /// <summary>Unused cookies; each NTP request consumes one and the server's response replenishes them.</summary>
    public Queue<byte[]> Cookies { get; } = new(negotiation.Cookies);
    /// <summary>Client-to-server AES-SIV-CMAC-256 key.</summary>
    public byte[] ClientKey { get; } = clientKey;
    /// <summary>Server-to-client AES-SIV-CMAC-256 key.</summary>
    public byte[] ServerKey { get; } = serverKey;

    /// <summary>Zeroes the keys and cookies and empties the cookie queue.</summary>
    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(ClientKey);
        CryptographicOperations.ZeroMemory(ServerKey);
        foreach (var cookie in Cookies)
            CryptographicOperations.ZeroMemory(cookie);
        Cookies.Clear();
    }
}

/// <summary>
/// NTS key establishment (NTS-KE, RFC 8915 section 4): a TLS 1.3 connection over TCP in which client and server agree
/// on NTPv4 and AES-SIV-CMAC-256, the server hands out cookies, and both sides derive the NTP keys from the TLS session.
/// </summary>
/// <remarks>
/// Bouncy Castle TLS is used for the handshake; its TLS context provides the keying-material exporter
/// (RFC 5705 / RFC 8446 section 7.5) from which the NTP keys are derived.
/// </remarks>
public static class NtsKeyExchange
{
    /// <summary>
    /// Performs NTS-KE with the server and trusts the operating system's certificate store.
    /// </summary>
    /// <param name="source">The NTS source; <see cref="ClockSourceOptions.Server"/> is also the name the server certificate must match.</param>
    /// <param name="cancellationToken">Cancels the connection and negotiation.</param>
    /// <returns>The negotiated session.</returns>
    /// <exception cref="ClockMeasurementException">The TLS or NTS-KE negotiation is invalid or the certificate is not trusted.</exception>
    public static async Task<NtsSession> EstablishAsync(ClockSourceOptions source, CancellationToken cancellationToken)
        => await EstablishAsync(source, cancellationToken, null);

    /// <summary>
    /// Performs NTS-KE, optionally with a custom trust anchor (used by tests).
    /// </summary>
    /// <param name="source">The NTS source.</param>
    /// <param name="cancellationToken">Cancels the connection and negotiation.</param>
    /// <param name="trustAnchor">If given, it is the only trusted root for the server certificate chain; otherwise the OS trust store is used.</param>
    /// <returns>The negotiated session.</returns>
    /// <exception cref="ClockMeasurementException">The TLS or NTS-KE negotiation is invalid or the certificate is not trusted.</exception>
    internal static async Task<NtsSession> EstablishAsync(ClockSourceOptions source, CancellationToken cancellationToken,
        X509Certificate2? trustAnchor)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(source.Server, source.EffectivePort, cancellationToken);
        using var network = client.GetStream();
        // If the server does not name an NTP server, NTP is sent to the address the NTS-KE connection used.
        var peerAddress = ((IPEndPoint)client.Client.RemoteEndPoint!).Address.ToString();
        using var peer = new NtsTlsClient(source.Server, trustAnchor);
        var tls = new TlsClientProtocol();
        try
        {
            tls.Connect(peer);
            var buffer = new byte[16384];

            // The Bouncy Castle TLS protocol is driven manually: bytes to send are pulled from it and written to
            // the socket, bytes read from the socket are offered to it.
            async Task FlushAsync()
            {
                while (tls.GetAvailableOutputBytes() > 0)
                {
                    var count = tls.ReadOutput(buffer, 0, buffer.Length);
                    await network.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
                }
            }
            async Task ReceiveAsync()
            {
                var count = await network.ReadAsync(buffer, cancellationToken);
                if (count == 0)
                    throw new ClockMeasurementException("NTS-KE connection closed before negotiation completed.");
                tls.OfferInput(buffer, 0, count);
                await FlushAsync();
            }
            // Fills the destination completely from decrypted application data, reading from the network as needed.
            async Task ReadExactlyAsync(byte[] destination)
            {
                var offset = 0;
                while (offset < destination.Length)
                {
                    if (tls.GetAvailableInputBytes() == 0)
                    {
                        if (tls.IsClosed)
                            throw new ClockMeasurementException("NTS-KE TLS channel closed before End of Message.");
                        await ReceiveAsync();
                        continue;
                    }
                    offset += tls.ReadInput(destination, offset, destination.Length - offset);
                }
            }

            await FlushAsync();
            while (!tls.IsConnected)
                await ReceiveAsync();
            var request = NtsProtocol.KeyExchangeRequest;
            tls.WriteApplicationData(request, 0, request.Length);
            await FlushAsync();
            using var response = new MemoryStream();
            // Collect NTS-KE records (4-byte header: type with critical bit, body length) until End of Message (type 0).
            while (true)
            {
                var header = new byte[4];
                await ReadExactlyAsync(header);
                var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2));
                // Cap the total size so a misbehaving server cannot make the client buffer unbounded data.
                if (response.Length + 4 + length > 65536)
                    throw new ClockMeasurementException("NTS-KE response exceeds the message size limit.");
                response.Write(header);
                var body = new byte[length];
                await ReadExactlyAsync(body);
                response.Write(body);
                if ((BinaryPrimitives.ReadUInt16BigEndian(header) & 0x7fff) == 0)
                    break;
            }
            if (tls.GetAvailableInputBytes() != 0)
                throw new ClockMeasurementException("NTS-KE response contains records after End of Message.");
            var negotiation = NtsProtocol.ParseKeyExchangeResponse(response.ToArray(), peerAddress);
            // Direction 0 = client-to-server key, 1 = server-to-client key (RFC 8915 section 5.1).
            var clientKey = peer.ExportKey(0);
            var serverKey = peer.ExportKey(1);
            try
            {
                // Close the TLS channel now that the negotiation is complete.
                tls.Close();
                await FlushAsync();
                cancellationToken.ThrowIfCancellationRequested();
                return new NtsSession(negotiation, clientKey, serverKey);
            }
            catch
            {
                // Do not leave key material behind if the session could not be handed out.
                CryptographicOperations.ZeroMemory(clientKey);
                CryptographicOperations.ZeroMemory(serverKey);
                throw;
            }
        }
        finally
        {
            tls.Close();
        }
    }

    /// <summary>
    /// TLS client that offers only TLS 1.3 and the <c>ntske/1</c> ALPN protocol, verifies the server certificate and
    /// exports the NTS keys at the end of the handshake.
    /// </summary>
    /// <param name="host">The configured NTS-KE host; used for SNI and certificate name matching.</param>
    /// <param name="trustAnchor">Optional custom trusted root (tests); <see langword="null"/> uses the OS trust store.</param>
    private sealed class NtsTlsClient(string host, X509Certificate2? trustAnchor)
        : DefaultTlsClient(new BcTlsCrypto()), IDisposable
    {
        private byte[] clientKey = [];
        private byte[] serverKey = [];
        /// <inheritdoc/>
        protected override ProtocolVersion[] GetSupportedVersions() => [ProtocolVersion.TLSv13];
        /// <inheritdoc/>
        protected override IList<ProtocolName> GetProtocolNames() => [ProtocolName.AsUtf8Encoding("ntske/1")];
        /// <inheritdoc/>
        /// <remarks>No SNI is sent when the host is an IP literal.</remarks>
        protected override IList<ServerName>? GetSniServerNames() =>
            IPAddress.TryParse(host, out _) ? null : [new ServerName(NameType.host_name, Encoding.ASCII.GetBytes(host.TrimEnd('.')))];
        /// <inheritdoc/>
        public override int GetMaxCertificateChainLength() => 16;
        /// <inheritdoc/>
        public override TlsAuthentication GetAuthentication() => new ServerAuthentication(host, trustAnchor);

        /// <summary>
        /// Verifies that TLS 1.3 and <c>ntske/1</c> were negotiated and exports the C2S and S2C keys.
        /// </summary>
        /// <remarks>
        /// RFC 8915 section 5.1: key = TLS-Exporter("EXPORTER-network-time-security", context, 32) where the context is
        /// the next-protocol ID (0 = NTPv4), the AEAD algorithm ID (15 = AES-SIV-CMAC-256) and a direction byte
        /// (0 = client to server, 1 = server to client).
        /// </remarks>
        /// <exception cref="ClockMeasurementException">TLS 1.3 or the <c>ntske/1</c> application protocol was not negotiated.</exception>
        public override void NotifyHandshakeComplete()
        {
            base.NotifyHandshakeComplete();
            var parameters = m_context.SecurityParameters;
            if (!ProtocolVersion.TLSv13.Equals(parameters.NegotiatedVersion) ||
                !ProtocolName.AsUtf8Encoding("ntske/1").Equals(parameters.ApplicationProtocol))
                throw new ClockMeasurementException("NTS-KE requires TLS 1.3 and the ntske/1 application protocol.");
            // Bouncy Castle permits exporter access only during this callback.
            clientKey = m_context.ExportKeyingMaterial("EXPORTER-network-time-security", [0, 0, 0, 15, 0], 32);
            serverKey = m_context.ExportKeyingMaterial("EXPORTER-network-time-security", [0, 0, 0, 15, 1], 32);
        }

        /// <summary>Returns a copy of an exported key.</summary>
        /// <param name="direction">0 for the client-to-server key, any other value for the server-to-client key.</param>
        /// <returns>A copy of the 32-byte key; the caller owns and must clear it.</returns>
        public byte[] ExportKey(byte direction) => (direction == 0 ? clientKey : serverKey).ToArray();

        /// <summary>Zeroes the exported keys held by this client.</summary>
        public void Dispose()
        {
            CryptographicOperations.ZeroMemory(clientKey);
            CryptographicOperations.ZeroMemory(serverKey);
        }
    }

    /// <summary>
    /// Server-only TLS authentication: validates the server certificate and requests no client certificate.
    /// </summary>
    /// <param name="host">The configured NTS-KE host the certificate must match.</param>
    /// <param name="trustAnchor">Optional custom trusted root (tests); <see langword="null"/> uses the OS trust store.</param>
    private sealed class ServerAuthentication(string host, X509Certificate2? trustAnchor) : ServerOnlyTlsAuthentication
    {
        /// <summary>
        /// Checks that the leaf certificate matches the host name (subject alternative names only, no common-name fallback)
        /// and that the chain builds to a trusted root for the server-authentication purpose.
        /// </summary>
        /// <param name="serverCertificate">The certificate chain presented by the server.</param>
        /// <exception cref="ClockMeasurementException">The name does not match or the chain is not trusted.</exception>
        public override void NotifyServerCertificate(TlsServerCertificate serverCertificate)
        {
            var certificates = new List<X509Certificate2>();
            try
            {
                foreach (var certificate in serverCertificate.Certificate.GetCertificateList())
                    certificates.Add(X509CertificateLoader.LoadCertificate(certificate.GetEncoded()));
                if (certificates.Count == 0 || !certificates[0].MatchesHostname(host.TrimEnd('.'), allowCommonName: false))
                    throw new ClockMeasurementException("NTS-KE certificate does not match the configured server.");
                using var chain = new X509Chain();
                if (trustAnchor is not null)
                {
                    chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                    chain.ChainPolicy.CustomTrustStore.Add(trustAnchor);
                }
                // Intermediates sent by the server help to build the chain; only the roots decide trust.
                chain.ChainPolicy.ExtraStore.AddRange(certificates.Skip(1).ToArray());
                // Require the Server Authentication extended key usage.
                chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
                // Like SslStream's default, use OS trust without network revocation lookups.
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                chain.ChainPolicy.DisableCertificateDownloads = true;
                if (!chain.Build(certificates[0]))
                    throw new ClockMeasurementException("NTS-KE certificate chain is not trusted: " +
                        string.Join(", ", chain.ChainStatus.Select(status => status.Status.ToString())));
            }
            finally
            {
                foreach (var certificate in certificates)
                    certificate.Dispose();
            }
        }
    }
}
