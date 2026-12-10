using System.Net.Sockets;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace Yeti.TimeStamping.ClockMonitor;

/// <summary>
/// Measures the host clock against an NTS-protected NTP server (RFC 8915).
/// </summary>
/// <remarks>
/// The probe lazily performs NTS key establishment (NTS-KE) to obtain a session of keys and cookies, then spends one
/// cookie per NTP request and refills its cookie queue from the encrypted replies. After a failure the session is
/// discarded and new key establishment attempts are delayed by an exponential backoff.
/// </remarks>
/// <param name="source">The NTS source (NTS-KE host and port).</param>
/// <param name="options">Monitor settings (timeout and acceptance limits).</param>
/// <param name="timeProvider">Source of the host's UTC time and of the monotonic timer.</param>
public sealed class NtsClockProbe(ClockSourceOptions source, IOptions<ClockMonitorOptions> options,
    TimeProvider timeProvider) : INtpClockProbe, IDisposable
{
    /// <summary>The current NTS session, or <see langword="null"/> if none has been established or it was discarded.</summary>
    private NtsSession? session;
    /// <summary>Timestamp (from <see cref="TimeProvider.GetTimestamp"/>) of the last failure.</summary>
    private long retryStarted;
    /// <summary>Seconds to wait after <see cref="retryStarted"/> before establishing a new session.</summary>
    private double retrySeconds;
    /// <summary>Number of consecutive failures; reset after a successful measurement.</summary>
    private int failures;
    /// <summary>Establishes an NTS session; replaceable so tests can avoid real NTS-KE traffic.</summary>
    internal Func<ClockSourceOptions, CancellationToken, Task<NtsSession>> EstablishSession { get; init; }
        = NtsKeyExchange.EstablishAsync;

    /// <summary>
    /// Performs one authenticated measurement, establishing an NTS session first if none (or no cookie) is left.
    /// </summary>
    /// <param name="cancellationToken">Cancels the measurement.</param>
    /// <returns>The validated measurement.</returns>
    /// <exception cref="ClockMeasurementException">The measurement failed (including authentication failures), or the
    /// NTS-KE retry backoff is still active.</exception>
    /// <exception cref="TimeoutException">Key establishment plus the NTP exchange exceeded <see cref="ClockMonitorOptions.TimeoutSeconds"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public async Task<ClockMeasurement> MeasureAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Do not hammer the NTS-KE server after a failure.
        if ((session is null || session.Cookies.Count == 0) && failures != 0 &&
            timeProvider.GetElapsedTime(retryStarted).TotalSeconds < retrySeconds)
            throw new ClockMeasurementException("NTS-KE retry backoff is active.");
        var settings = options.Value;
        // One timeout covers key establishment, name resolution and the NTP exchange.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        try
        {
            if (session is null || session.Cookies.Count == 0)
            {
                Dispose();
                session = await EstablishSession(source, timeout.Token);
            }
            // NTP is spoken with the server and port negotiated by NTS-KE, which can differ from the NTS-KE endpoint.
            var endpoint = await NtpClockProbe.ResolveEndpointAsync(session.Server, session.Port, timeout.Token);
            using var client = new UdpClient(endpoint.AddressFamily);
            client.Connect(endpoint);
            // A cookie can be used only once, so it is removed from the queue before sending.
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
            // Authenticate first; only the authenticated NTP header is then evaluated as a time measurement.
            var authenticated = NtsProtocol.ParseResponse(request, response.Buffer, session.ServerKey);
            var measurement = NtpProtocol.ParseResponse(header, authenticated.Header, sentAt, receivedAt, elapsed, settings);
            foreach (var replacement in authenticated.Cookies)
            {
                // Keep at most 8 cookies.
                if (session.Cookies.Count < 8)
                    session.Cookies.Enqueue(replacement);
            }
            failures = 0;
            return measurement;
        }
        catch (Exception exception) when (timeout.IsCancellationRequested &&
            exception is OperationCanceledException or IOException or SocketException)
        {
            // Cancellation by the caller is not a source failure; a timeout is, and forces a new session.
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

    /// <summary>
    /// Discards the session and starts the retry backoff: 10 s after the first failure, growing by a factor of 1.5
    /// per consecutive failure, capped at 432000 s (5 days).
    /// </summary>
    private void RecordFailure()
    {
        Dispose();
        retryStarted = timeProvider.GetTimestamp();
        retrySeconds = Math.Min(10 * Math.Pow(1.5, Math.Min(failures++, 30)), 432000);
    }

    /// <summary>Discards the current NTS session and securely clears its keys and cookies.</summary>
    public void Dispose()
    {
        session?.Dispose();
        session = null;
    }
}
