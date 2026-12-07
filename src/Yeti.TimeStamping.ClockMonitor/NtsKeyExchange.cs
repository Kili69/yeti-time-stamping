using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;

namespace Yeti.TimeStamping.ClockMonitor;

public sealed class NtsSession(NtsNegotiation negotiation, byte[] clientKey, byte[] serverKey) : IDisposable
{
    public string Server { get; } = negotiation.Server;
    public int Port { get; } = negotiation.Port;
    public Queue<byte[]> Cookies { get; } = new(negotiation.Cookies);
    public byte[] ClientKey { get; } = clientKey;
    public byte[] ServerKey { get; } = serverKey;

    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(ClientKey);
        CryptographicOperations.ZeroMemory(ServerKey);
        foreach (var cookie in Cookies)
            CryptographicOperations.ZeroMemory(cookie);
        Cookies.Clear();
    }
}

public static class NtsKeyExchange
{
    public static async Task<NtsSession> EstablishAsync(ClockSourceOptions source, CancellationToken cancellationToken)
        => await EstablishAsync(source, cancellationToken, null);

    internal static async Task<NtsSession> EstablishAsync(ClockSourceOptions source, CancellationToken cancellationToken,
        X509Certificate2? trustAnchor)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(source.Server, source.EffectivePort, cancellationToken);
        using var network = client.GetStream();
        var peerAddress = ((IPEndPoint)client.Client.RemoteEndPoint!).Address.ToString();
        using var peer = new NtsTlsClient(source.Server, trustAnchor);
        var tls = new TlsClientProtocol();
        try
        {
            tls.Connect(peer);
            var buffer = new byte[16384];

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
            while (true)
            {
                var header = new byte[4];
                await ReadExactlyAsync(header);
                var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2));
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
            var clientKey = peer.ExportKey(0);
            var serverKey = peer.ExportKey(1);
            try
            {
                tls.Close();
                await FlushAsync();
                cancellationToken.ThrowIfCancellationRequested();
                return new NtsSession(negotiation, clientKey, serverKey);
            }
            catch
            {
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

    private sealed class NtsTlsClient(string host, X509Certificate2? trustAnchor)
        : DefaultTlsClient(new BcTlsCrypto()), IDisposable
    {
        private byte[] clientKey = [];
        private byte[] serverKey = [];
        protected override ProtocolVersion[] GetSupportedVersions() => [ProtocolVersion.TLSv13];
        protected override IList<ProtocolName> GetProtocolNames() => [ProtocolName.AsUtf8Encoding("ntske/1")];
        protected override IList<ServerName>? GetSniServerNames() =>
            IPAddress.TryParse(host, out _) ? null : [new ServerName(NameType.host_name, Encoding.ASCII.GetBytes(host.TrimEnd('.')))];
        public override int GetMaxCertificateChainLength() => 16;
        public override TlsAuthentication GetAuthentication() => new ServerAuthentication(host, trustAnchor);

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

        public byte[] ExportKey(byte direction) => (direction == 0 ? clientKey : serverKey).ToArray();

        public void Dispose()
        {
            CryptographicOperations.ZeroMemory(clientKey);
            CryptographicOperations.ZeroMemory(serverKey);
        }
    }

    private sealed class ServerAuthentication(string host, X509Certificate2? trustAnchor) : ServerOnlyTlsAuthentication
    {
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
                chain.ChainPolicy.ExtraStore.AddRange(certificates.Skip(1).ToArray());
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
