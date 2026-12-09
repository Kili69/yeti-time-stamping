using System.Net.Sockets;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Yeti.TimeStamping.ClockMonitor;

public sealed class ClockMonitorWorker(INtpClockProbe probe, AttestationWriter writer,
    IOptions<ClockMonitorOptions> options, TimeProvider timeProvider,
    ILogger<ClockMonitorWorker> logger) : BackgroundService
{
    private const double WarningThresholdMilliseconds = 100;
    private bool? attestationAvailable;
    private bool offsetWarning;
    private bool roundTripWarning;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var ownership = writer.AcquireOwnership();
        try
        {
            InvalidateAttestation();
            logger.LogInformation(ClockMonitorEventIds.MonitorStarted,
                "Clock monitor started. Attestation interval: {IntervalSeconds} seconds.",
                options.Value.IntervalSeconds);
            while (!stoppingToken.IsCancellationRequested)
            {
                await CheckOnceAsync(stoppingToken);
                await Task.Delay(TimeSpan.FromSeconds(options.Value.IntervalSeconds), timeProvider, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            InvalidateAttestation();
            logger.LogInformation(ClockMonitorEventIds.MonitorStopped, "Clock monitor stopped.");
        }
    }

    public async Task<bool> CheckOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            logger.LogDebug(ClockMonitorEventIds.MeasurementStarted, "Starting clock measurement.");
            var measurement = await probe.MeasureAsync(cancellationToken);
            NtpProtocol.ValidateMeasurement(measurement, options.Value);
            await writer.WriteAsync(measurement, cancellationToken);
            if (attestationAvailable is not true)
                logger.LogInformation(ClockMonitorEventIds.ClockAvailable, "Clock attestation is available.");
            attestationAvailable = true;
            var exceedsOffset = Math.Abs(measurement.OffsetMilliseconds) > WarningThresholdMilliseconds;
            var exceedsRoundTrip = measurement.RoundTripMilliseconds > WarningThresholdMilliseconds;
            if (exceedsOffset && !offsetWarning)
                logger.LogWarning(ClockMonitorEventIds.OffsetWarning,
                    "Clock offset {OffsetMilliseconds} ms exceeds the {WarningThresholdMilliseconds} ms warning threshold; the measurement remains within configured acceptance limits.",
                    measurement.OffsetMilliseconds, WarningThresholdMilliseconds);
            if (!exceedsOffset && offsetWarning)
                logger.LogInformation(ClockMonitorEventIds.OffsetRecovered,
                    "Clock offset {OffsetMilliseconds} ms is back within the {WarningThresholdMilliseconds} ms warning threshold.",
                    measurement.OffsetMilliseconds, WarningThresholdMilliseconds);
            if (exceedsRoundTrip && !roundTripWarning)
                logger.LogWarning(ClockMonitorEventIds.RoundTripWarning,
                    "Clock round trip {RoundTripMilliseconds} ms exceeds the {WarningThresholdMilliseconds} ms warning threshold; the measurement remains within configured acceptance limits.",
                    measurement.RoundTripMilliseconds, WarningThresholdMilliseconds);
            if (!exceedsRoundTrip && roundTripWarning)
                logger.LogInformation(ClockMonitorEventIds.RoundTripRecovered,
                    "Clock round trip {RoundTripMilliseconds} ms is back within the {WarningThresholdMilliseconds} ms warning threshold.",
                    measurement.RoundTripMilliseconds, WarningThresholdMilliseconds);
            offsetWarning = exceedsOffset;
            roundTripWarning = exceedsRoundTrip;
            logger.LogDebug(ClockMonitorEventIds.MeasurementAccepted,
                "Clock attested: offset {OffsetMilliseconds} ms, round trip {RoundTripMilliseconds} ms, root distance {RootDistanceMilliseconds} ms.",
                measurement.OffsetMilliseconds, measurement.RoundTripMilliseconds, measurement.RootDistanceMilliseconds);
            return true;
        }
        catch (Exception exception) when (exception is ClockMeasurementException or SocketException
            or TimeoutException or IOException or UnauthorizedAccessException)
        {
            logger.Log(attestationAvailable is false ? LogLevel.Debug : LogLevel.Error,
                ClockMonitorEventIds.ClockUnavailable, exception,
                "Clock check failed. Timestamp issuance is blocked until a successful measurement.");
            attestationAvailable = false;
            InvalidateAttestation();
            return false;
        }
    }

    private void InvalidateAttestation()
    {
        try
        {
            writer.Invalidate();
            logger.LogDebug(ClockMonitorEventIds.AttestationInvalidated, "Clock attestation invalidated.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogCritical(ClockMonitorEventIds.InvalidationFailed, exception,
                "Cannot remove the clock attestation. The monitor cannot safely continue.");
            throw;
        }
    }
}
