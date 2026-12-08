using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Options;

namespace Yeti.TimeStamping.ClockMonitor;

public sealed record ClockMeasurement(DateTimeOffset CheckedAtUtc, double OffsetMilliseconds,
    double RoundTripMilliseconds, double RootDistanceMilliseconds);

public sealed class ClockMeasurementException(string message, Exception? innerException = null)
    : Exception(message, innerException);

public interface INtpClockProbe
{
    Task<ClockMeasurement> MeasureAsync(CancellationToken cancellationToken);
}

public sealed class NtpClockProbe(IOptions<ClockMonitorOptions> options, TimeProvider timeProvider,
    ClockSourceOptions? source = null) : INtpClockProbe
{
    public async Task<ClockMeasurement> MeasureAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        try
        {
            var endpoint = await ResolveEndpointAsync(source?.Server ?? settings.NtpServer,
                source?.EffectivePort ?? settings.NtpPort, timeout.Token);
            using var client = new UdpClient(endpoint.AddressFamily);
            client.Connect(endpoint);
            var started = timeProvider.GetTimestamp();
            var sentAt = timeProvider.GetUtcNow();
            var request = NtpProtocol.CreateRequest(sentAt);
            await client.SendAsync(request, timeout.Token);
            var response = await client.ReceiveAsync(timeout.Token);
            var receivedAt = timeProvider.GetUtcNow();
            var elapsed = timeProvider.GetElapsedTime(started);
            if (!response.RemoteEndPoint.Equals(endpoint))
                throw new ClockMeasurementException("NTP response came from an unexpected endpoint.");
            return NtpProtocol.ParseResponse(request, response.Buffer, sentAt, receivedAt, elapsed, settings);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("NTP measurement timed out.");
        }
    }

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

public static class NtpProtocol
{
    private static readonly DateTimeOffset Epoch = new(1900, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private const long EraSeconds = 1L << 32;

    public static byte[] CreateRequest(DateTimeOffset sentAt)
    {
        var request = new byte[48];
        request[0] = 0x23;
        var ticks = (sentAt - Epoch).Ticks;
        var seconds = ticks / TimeSpan.TicksPerSecond;
        var fraction = (ulong)(ticks % TimeSpan.TicksPerSecond) * (1UL << 32) / TimeSpan.TicksPerSecond;
        BinaryPrimitives.WriteUInt32BigEndian(request.AsSpan(40), unchecked((uint)seconds));
        BinaryPrimitives.WriteUInt32BigEndian(request.AsSpan(44), (uint)fraction);
        return request;
    }

    public static ClockMeasurement ParseResponse(ReadOnlySpan<byte> request, ReadOnlySpan<byte> response,
        DateTimeOffset sentAt, DateTimeOffset receivedAt, TimeSpan elapsed, ClockMonitorOptions options)
    {
        if (request.Length != 48 || response.Length != 48 ||
            (response[0] & 7) != 4 || ((response[0] >> 3) & 7) is not (3 or 4) ||
            response[0] >> 6 != 0 || response[1] is 0 or > 15)
            throw new ClockMeasurementException("NTP response is malformed, unsynchronized or announces a leap second.");
        if (!response.Slice(24, 8).SequenceEqual(request.Slice(40, 8)))
            throw new ClockMeasurementException("NTP response does not match this request.");
        if (receivedAt < sentAt || elapsed < TimeSpan.Zero ||
            Math.Abs(((receivedAt - sentAt) - elapsed).TotalMilliseconds) > 10)
            throw new ClockMeasurementException("The host clock changed during the NTP measurement.");

        var reference = ReadTimestamp(response.Slice(16, 8), receivedAt);
        var remoteReceivedAt = ReadTimestamp(response.Slice(32, 8), receivedAt);
        var remoteSentAt = ReadTimestamp(response.Slice(40, 8), receivedAt);
        if (reference > remoteSentAt || remoteSentAt < remoteReceivedAt)
            throw new ClockMeasurementException("NTP server timestamps are inconsistent.");
        var roundTrip = (elapsed - (remoteSentAt - remoteReceivedAt)).TotalMilliseconds;
        if (roundTrip < -1)
            throw new ClockMeasurementException("NTP server processing time exceeds the measured round trip.");
        roundTrip = Math.Max(0, roundTrip);
        var rootDelay = BinaryPrimitives.ReadInt32BigEndian(response.Slice(4, 4)) * (1000d / 65536);
        var rootDispersion = BinaryPrimitives.ReadUInt32BigEndian(response.Slice(8, 4)) * (1000d / 65536);
        if (rootDelay < 0)
            throw new ClockMeasurementException("NTP server reports an invalid root delay.");
        var rootDistance = rootDelay / 2 + rootDispersion + roundTrip / 2 +
            Math.Abs(((receivedAt - sentAt) - elapsed).TotalMilliseconds) / 2;
        var offset = ((sentAt - remoteReceivedAt).TotalMilliseconds +
            (receivedAt - remoteSentAt).TotalMilliseconds) / 2;
        var measurement = new ClockMeasurement(receivedAt, offset, roundTrip, rootDistance);
        ValidateMeasurement(measurement, options);
        return measurement;
    }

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
