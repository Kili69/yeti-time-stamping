using System.Net.Sockets;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace Yeti.TimeStamping.ClockMonitor;

public sealed class NtsClockProbe(ClockSourceOptions source, IOptions<ClockMonitorOptions> options,
    TimeProvider timeProvider) : INtpClockProbe, IDisposable
{
    private NtsSession? session;
    private long retryStarted;
    private double retrySeconds;
    private int failures;
    internal Func<ClockSourceOptions, CancellationToken, Task<NtsSession>> EstablishSession { get; init; }
        = NtsKeyExchange.EstablishAsync;

    public async Task<ClockMeasurement> MeasureAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if ((session is null || session.Cookies.Count == 0) && failures != 0 &&
            timeProvider.GetElapsedTime(retryStarted).TotalSeconds < retrySeconds)
            throw new ClockMeasurementException("NTS-KE retry backoff is active.");
        var settings = options.Value;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        try
        {
            if (session is null || session.Cookies.Count == 0)
            {
                Dispose();
                session = await EstablishSession(source, timeout.Token);
            }
            var endpoint = await NtpClockProbe.ResolveEndpointAsync(session.Server, session.Port, timeout.Token);
            using var client = new UdpClient(endpoint.AddressFamily);
            client.Connect(endpoint);
            var cookie = session.Cookies.Dequeue();
            var started = timeProvider.GetTimestamp();
            var sentAt = timeProvider.GetUtcNow();
            var header = NtpProtocol.CreateRequest(sentAt);
            var request = NtsProtocol.CreateRequest(header, cookie, session.ClientKey, session.Cookies.Count);
            await client.SendAsync(request.Packet, timeout.Token);
            var response = await client.ReceiveAsync(timeout.Token);
            var receivedAt = timeProvider.GetUtcNow();
            var elapsed = timeProvider.GetElapsedTime(started);
            if (!response.RemoteEndPoint.Equals(endpoint))
                throw new ClockMeasurementException("NTS response came from an unexpected endpoint.");
            var authenticated = NtsProtocol.ParseResponse(request, response.Buffer, session.ServerKey);
            var measurement = NtpProtocol.ParseResponse(header, authenticated.Header, sentAt, receivedAt, elapsed, settings);
            foreach (var replacement in authenticated.Cookies)
            {
                if (session.Cookies.Count < 8)
                    session.Cookies.Enqueue(replacement);
            }
            failures = 0;
            return measurement;
        }
        catch (Exception exception) when (timeout.IsCancellationRequested &&
            exception is OperationCanceledException or IOException or SocketException)
        {
            if (cancellationToken.IsCancellationRequested)
                throw new OperationCanceledException("NTS measurement cancelled.", exception, cancellationToken);
            RecordFailure();
            throw new TimeoutException("NTS measurement, including key establishment, timed out.", exception);
        }
        catch (Exception exception) when (exception is ClockMeasurementException or IOException or SocketException
            or CryptographicException)
        {
            RecordFailure();
            throw new ClockMeasurementException("NTS measurement failed: " + exception.Message, exception);
        }
    }

    private void RecordFailure()
    {
        Dispose();
        retryStarted = timeProvider.GetTimestamp();
        retrySeconds = Math.Min(10 * Math.Pow(1.5, Math.Min(failures++, 30)), 432000);
    }

    public void Dispose()
    {
        session?.Dispose();
        session = null;
    }
}
