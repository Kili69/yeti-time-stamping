using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Options;

namespace Yeti.TimeStamping.ClockMonitor;

/// <summary>
/// Result of one clock measurement.
/// </summary>
/// <param name="CheckedAtUtc">UTC time at which the measurement was taken (when the reply was received; for a quorum, the earliest accepted source).</param>
/// <param name="OffsetMilliseconds">Host clock minus reference time in milliseconds: positive means the host clock is ahead of the source.</param>
/// <param name="RoundTripMilliseconds">Network round trip in milliseconds, excluding the server's processing time (never negative).</param>
/// <param name="RootDistanceMilliseconds">Estimated maximum error (uncertainty) of the offset in milliseconds, including the server's root delay and dispersion.</param>
/// <param name="Sources">Per-source details when the measurement was combined from several sources; <see langword="null"/> for a single source.</param>
public sealed record ClockMeasurement(DateTimeOffset CheckedAtUtc, double OffsetMilliseconds,
    double RoundTripMilliseconds, double RootDistanceMilliseconds, IReadOnlyList<SourceOffset>? Sources = null);

/// <summary>
/// Per-source result of one measurement; <paramref name="InQuorum"/> marks sources that contributed to the attested offset.
/// </summary>
/// <param name="Protocol">Source protocol: <c>ntp</c> or <c>nts</c>.</param>
/// <param name="Server">Configured host name or address of the source.</param>
/// <param name="Port">Effective port of the source.</param>
/// <param name="OffsetMilliseconds">Host clock minus source time in milliseconds (positive = host clock ahead).</param>
/// <param name="RoundTripMilliseconds">Network round trip to the source in milliseconds.</param>
/// <param name="UncertaintyMilliseconds">Root distance of the source's measurement in milliseconds.</param>
/// <param name="InQuorum"><see langword="true"/> if the source belongs to the accepted quorum.</param>
public sealed record SourceOffset(string Protocol, string Server, int Port, double OffsetMilliseconds,
    double RoundTripMilliseconds, double UncertaintyMilliseconds, bool InQuorum);

/// <summary>
/// Signals that a clock measurement could not be obtained or is not trustworthy (malformed or unauthenticated reply,
/// inconsistent timestamps, limits exceeded, no quorum, host clock stepped while measuring).
/// </summary>
/// <param name="message">Description of the problem.</param>
/// <param name="innerException">The underlying error, if any.</param>
public sealed class ClockMeasurementException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>
/// Measures the host clock against a reference time source.
/// </summary>
public interface INtpClockProbe
{
    /// <summary>Performs one measurement.</summary>
    /// <param name="cancellationToken">Cancels the measurement.</param>
    /// <returns>The measurement, validated against the configured acceptance limits.</returns>
    /// <exception cref="ClockMeasurementException">The source cannot be trusted or the limits are exceeded.</exception>
    /// <exception cref="TimeoutException">The source did not answer within <see cref="ClockMonitorOptions.TimeoutSeconds"/>.</exception>
    Task<ClockMeasurement> MeasureAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Plain NTPv4 client (RFC 5905) that measures the host clock against a single server over UDP.
/// </summary>
/// <param name="options">Monitor settings (timeout and acceptance limits, legacy server).</param>
/// <param name="timeProvider">Source of the host's UTC time and of the monotonic timer.</param>
/// <param name="source">The source to query; when <see langword="null"/>, the legacy <see cref="ClockMonitorOptions.NtpServer"/> is used.</param>
public sealed class NtpClockProbe(IOptions<ClockMonitorOptions> options, TimeProvider timeProvider,
    ClockSourceOptions? source = null) : INtpClockProbe
{
    /// <inheritdoc/>
    /// <exception cref="ClockMeasurementException">The reply is invalid, comes from another endpoint, or exceeds the limits.</exception>
    public async Task<ClockMeasurement> MeasureAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        // One timeout covers name resolution, send and receive.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        try
        {
            var endpoint = await ResolveEndpointAsync(source?.Server ?? settings.NtpServer,
                source?.EffectivePort ?? settings.NtpPort, timeout.Token);
            using var client = new UdpClient(endpoint.AddressFamily);
            client.Connect(endpoint);
            // Wall-clock times (sentAt/receivedAt) yield the offset; the monotonic timer (elapsed) is
            // used to detect a host clock change during the exchange.
            var started = timeProvider.GetTimestamp();
            var sentAt = timeProvider.GetUtcNow();
            var request = NtpProtocol.CreateRequest(sentAt);
            await client.SendAsync(request, timeout.Token);
            var response = await client.ReceiveAsync(timeout.Token);
            var receivedAt = timeProvider.GetUtcNow();
            var elapsed = timeProvider.GetElapsedTime(started);
            // Reject replies from an address other than the one that was queried.
            if (!response.RemoteEndPoint.Equals(endpoint))
                throw new ClockMeasurementException("NTP response came from an unexpected endpoint.");
            return NtpProtocol.ParseResponse(request, response.Buffer, sentAt, receivedAt, elapsed, settings);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Only the internal timeout fired, not the caller's token.
            throw new TimeoutException("NTP measurement timed out.");
        }
    }

    /// <summary>
    /// Resolves a host name to a single endpoint, preferring IPv4 over IPv6.
    /// </summary>
    /// <param name="host">Host name or IP address.</param>
    /// <param name="port">UDP port.</param>
    /// <param name="cancellationToken">Cancels the DNS lookup.</param>
    /// <returns>The endpoint to talk to; IPv4-mapped IPv6 addresses are converted to plain IPv4.</returns>
    /// <exception cref="ClockMeasurementException">The host has neither an IPv4 nor an IPv6 address.</exception>
    internal static async Task<IPEndPoint> ResolveEndpointAsync(string host, int port, CancellationToken cancellationToken)
    {
        var addresses = await Dns.GetHostAddressesAsync(host, cancellationToken);
        var address = addresses.FirstOrDefault(candidate => candidate.AddressFamily == AddressFamily.InterNetwork)
            ?? addresses.FirstOrDefault(candidate => candidate.AddressFamily == AddressFamily.InterNetworkV6)
            ?? throw new ClockMeasurementException("The configured time server has no usable address.");
        // A dual-mode NTS-KE connection can expose its IPv4 peer as mapped IPv6.
        return new IPEndPoint(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address, port);
    }
}

/// <summary>
/// Builds, parses and validates NTPv4 packets (RFC 5905) and derives offset, round trip and root distance from them.
/// </summary>
/// <remarks>
/// A 48-byte NTP packet is laid out as: byte 0 = leap indicator (2 bits), version (3 bits), mode (3 bits);
/// byte 1 = stratum; bytes 4-7 = root delay and 8-11 = root dispersion (both 16.16 fixed-point seconds);
/// 16-23 = reference timestamp; 24-31 = origin timestamp (echo of the client's transmit time);
/// 32-39 = receive timestamp; 40-47 = transmit timestamp. Timestamps are 32-bit seconds since 1900-01-01 plus a
/// 32-bit binary fraction, big-endian.
/// </remarks>
public static class NtpProtocol
{
    /// <summary>The NTP time origin, 1900-01-01T00:00:00Z.</summary>
    private static readonly DateTimeOffset Epoch = new(1900, 1, 1, 0, 0, 0, TimeSpan.Zero);
    /// <summary>Length of one NTP era in seconds (the 32-bit seconds field wraps every 2^32 seconds).</summary>
    private const long EraSeconds = 1L << 32;

    /// <summary>
    /// Creates a 48-byte NTPv4 client request.
    /// </summary>
    /// <param name="sentAt">The host's current UTC time; it is sent as transmit timestamp and echoed back by the server, which lets the client match the reply to this request.</param>
    /// <returns>The request packet.</returns>
    public static byte[] CreateRequest(DateTimeOffset sentAt)
    {
        var request = new byte[48];
        // Leap indicator 0, version 4, mode 3 (client).
        request[0] = 0x23;
        var ticks = (sentAt - Epoch).Ticks;
        var seconds = ticks / TimeSpan.TicksPerSecond;
        var fraction = (ulong)(ticks % TimeSpan.TicksPerSecond) * (1UL << 32) / TimeSpan.TicksPerSecond;
        // Transmit timestamp (bytes 40-47); seconds wrap into the 32-bit field.
        BinaryPrimitives.WriteUInt32BigEndian(request.AsSpan(40), unchecked((uint)seconds));
        BinaryPrimitives.WriteUInt32BigEndian(request.AsSpan(44), (uint)fraction);
        return request;
    }

    /// <summary>
    /// Validates a server reply and computes the clock measurement from it.
    /// </summary>
    /// <param name="request">The 48-byte request that was sent.</param>
    /// <param name="response">The 48-byte reply (for NTS, the authenticated header).</param>
    /// <param name="sentAt">Host UTC time when the request was sent (T1).</param>
    /// <param name="receivedAt">Host UTC time when the reply arrived (T4).</param>
    /// <param name="elapsed">Monotonic time between sending and receiving; used to detect host clock changes.</param>
    /// <param name="options">Acceptance limits applied to the result.</param>
    /// <returns>A validated measurement; the offset is positive when the host clock is ahead of the server.</returns>
    /// <exception cref="ClockMeasurementException">The reply is malformed, unsynchronized, does not match the request,
    /// has inconsistent timestamps, the host clock changed during the exchange, or the limits are exceeded.</exception>
    /// <remarks>
    /// With T1 = <paramref name="sentAt"/>, T2 = server receive time, T3 = server transmit time and
    /// T4 = <paramref name="receivedAt"/>: offset = ((T1 - T2) + (T4 - T3)) / 2 and round trip = elapsed - (T3 - T2).
    /// Root distance is rootDelay/2 + rootDispersion + roundTrip/2 plus half of the discrepancy between wall-clock and
    /// monotonic elapsed time.
    /// </remarks>
    public static ClockMeasurement ParseResponse(ReadOnlySpan<byte> request, ReadOnlySpan<byte> response,
        DateTimeOffset sentAt, DateTimeOffset receivedAt, TimeSpan elapsed, ClockMonitorOptions options)
    {
        // Mode 4 (server), version 3 or 4, leap indicator 0 (no leap second announced, clock not in alarm state),
        // stratum 1-15 (0 = unspecified or Kiss-o'-Death, 16 = unsynchronized).
        if (request.Length != 48 || response.Length != 48 ||
            (response[0] & 7) != 4 || ((response[0] >> 3) & 7) is not (3 or 4) ||
            response[0] >> 6 != 0 || response[1] is 0 or > 15)
            throw new ClockMeasurementException("NTP response is malformed, unsynchronized or announces a leap second.");
        // The server must echo our transmit timestamp (bytes 40-47) as origin timestamp (bytes 24-31).
        if (!response.Slice(24, 8).SequenceEqual(request.Slice(40, 8)))
            throw new ClockMeasurementException("NTP response does not match this request.");
        // Wall clock and monotonic timer must agree to within 10 ms, otherwise the host clock was adjusted.
        if (receivedAt < sentAt || elapsed < TimeSpan.Zero ||
            Math.Abs(((receivedAt - sentAt) - elapsed).TotalMilliseconds) > 10)
            throw new ClockMeasurementException("The host clock changed during the NTP measurement.");

        var reference = ReadTimestamp(response.Slice(16, 8), receivedAt);
        var remoteReceivedAt = ReadTimestamp(response.Slice(32, 8), receivedAt);
        var remoteSentAt = ReadTimestamp(response.Slice(40, 8), receivedAt);
        if (reference > remoteSentAt || remoteSentAt < remoteReceivedAt)
            throw new ClockMeasurementException("NTP server timestamps are inconsistent.");
        var roundTrip = (elapsed - (remoteSentAt - remoteReceivedAt)).TotalMilliseconds;
        // Tolerate 1 ms of measurement jitter, but not a server that claims to have worked longer than the whole exchange.
        if (roundTrip < -1)
            throw new ClockMeasurementException("NTP server processing time exceeds the measured round trip.");
        roundTrip = Math.Max(0, roundTrip);
        // Root delay and dispersion are 16.16 fixed-point seconds; convert to milliseconds.
        var rootDelay = BinaryPrimitives.ReadInt32BigEndian(response.Slice(4, 4)) * (1000d / 65536);
        var rootDispersion = BinaryPrimitives.ReadUInt32BigEndian(response.Slice(8, 4)) * (1000d / 65536);
        if (rootDelay < 0)
            throw new ClockMeasurementException("NTP server reports an invalid root delay.");
        var rootDistance = rootDelay / 2 + rootDispersion + roundTrip / 2 +
            Math.Abs(((receivedAt - sentAt) - elapsed).TotalMilliseconds) / 2;
        // Offset is the mean of the two one-way differences, so network delay cancels out for symmetric paths.
        var offset = ((sentAt - remoteReceivedAt).TotalMilliseconds +
            (receivedAt - remoteSentAt).TotalMilliseconds) / 2;
        var measurement = new ClockMeasurement(receivedAt, offset, roundTrip, rootDistance);
        ValidateMeasurement(measurement, options);
        return measurement;
    }

    /// <summary>
    /// Checks a measurement against the acceptance limits.
    /// </summary>
    /// <param name="measurement">The measurement to check.</param>
    /// <param name="options">The limits (<see cref="ClockMonitorOptions.MaximumRoundTripMilliseconds"/>,
    /// <see cref="ClockMonitorOptions.MaximumRootDistanceMilliseconds"/>, <see cref="ClockMonitorOptions.MaximumClockOffsetMilliseconds"/>).</param>
    /// <exception cref="ClockMeasurementException">A value is missing, not finite, negative, or exceeds a limit.
    /// The offset limit is applied to |offset| plus root distance, i.e. to the worst case, not to the offset alone.</exception>
    public static void ValidateMeasurement(ClockMeasurement measurement, ClockMonitorOptions options)
    {
        if (measurement.CheckedAtUtc == default || !double.IsFinite(measurement.OffsetMilliseconds) ||
            !double.IsFinite(measurement.RoundTripMilliseconds) || measurement.RoundTripMilliseconds < 0 ||
            measurement.RoundTripMilliseconds > options.MaximumRoundTripMilliseconds ||
            !double.IsFinite(measurement.RootDistanceMilliseconds) || measurement.RootDistanceMilliseconds < 0 ||
            measurement.RootDistanceMilliseconds > options.MaximumRootDistanceMilliseconds ||
            Math.Abs(measurement.OffsetMilliseconds) + measurement.RootDistanceMilliseconds >
                options.MaximumClockOffsetMilliseconds)
            throw new ClockMeasurementException(string.Create(CultureInfo.InvariantCulture,
                $"Clock offset or NTP measurement uncertainty exceeds the configured limits. " +
                $"Offset: {measurement.OffsetMilliseconds:R} ms. " +
                $"Round trip: {measurement.RoundTripMilliseconds:R} ms (maximum {options.MaximumRoundTripMilliseconds:R} ms). " +
                $"Root distance: {measurement.RootDistanceMilliseconds:R} ms (maximum {options.MaximumRootDistanceMilliseconds:R} ms). " +
                $"Absolute offset + root distance: {Math.Abs(measurement.OffsetMilliseconds) + measurement.RootDistanceMilliseconds:R} ms " +
                $"(maximum {options.MaximumClockOffsetMilliseconds:R} ms)."));
    }

    /// <summary>
    /// Converts a 64-bit NTP timestamp to a UTC time.
    /// </summary>
    /// <param name="timestamp">8 bytes: 32-bit seconds since 1900 and 32-bit fraction, big-endian.</param>
    /// <param name="reference">An approximately correct current time, used to resolve which 136-year NTP era is meant.</param>
    /// <returns>The UTC time.</returns>
    /// <exception cref="ClockMeasurementException">The timestamp is all zero (uninitialized).</exception>
    private static DateTimeOffset ReadTimestamp(ReadOnlySpan<byte> timestamp, DateTimeOffset reference)
    {
        var seconds = BinaryPrimitives.ReadUInt32BigEndian(timestamp);
        var fraction = BinaryPrimitives.ReadUInt32BigEndian(timestamp.Slice(4));
        if (seconds == 0 && fraction == 0)
            throw new ClockMeasurementException("NTP response contains an uninitialized timestamp.");
        var referenceSeconds = (reference - Epoch).TotalSeconds;
        // Select the nearest NTP era so the 2036 rollover does not invalidate measurements.
        var era = (long)Math.Round((referenceSeconds - seconds) / EraSeconds);
        var ticks = (era * EraSeconds + seconds) * TimeSpan.TicksPerSecond +
            ((long)fraction * TimeSpan.TicksPerSecond >> 32);
        return Epoch.AddTicks(ticks);
    }
}
