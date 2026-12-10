using System.Net.Sockets;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Yeti.TimeStamping.ClockMonitor;

/// <summary>
/// Background service that periodically measures the host clock and publishes or withdraws the clock attestation.
/// </summary>
/// <remarks>
/// Fail-closed behaviour: the attestation is removed on start-up, after every failed measurement and on shutdown,
/// so a stale attestation can never vouch for the clock while the monitor is not running.
/// </remarks>
/// <param name="probe">Source of clock measurements (single source or multi-source quorum).</param>
/// <param name="writer">Writes and removes the attestation file.</param>
/// <param name="options">Monitor settings (interval and acceptance limits).</param>
/// <param name="timeProvider">Time abstraction used for the delay between measurements.</param>
/// <param name="logger">Logger for operational events (see <c>ClockMonitorEventIds</c>).</param>
public sealed class ClockMonitorWorker(INtpClockProbe probe, AttestationWriter writer,
    IOptions<ClockMonitorOptions> options, TimeProvider timeProvider,
    ILogger<ClockMonitorWorker> logger) : BackgroundService
{
    /// <summary>Offset or round trip (milliseconds) above which a warning is logged; independent of the configured acceptance limits.</summary>
    private const double WarningThresholdMilliseconds = 100;
    /// <summary>Whether the last cycle produced an attestation; <see langword="null"/> until the first cycle has run.</summary>
    private bool? attestationAvailable;
    /// <summary>Whether the offset warning is currently active (used to log only on state changes).</summary>
    private bool offsetWarning;
    /// <summary>Whether the round-trip warning is currently active (used to log only on state changes).</summary>
    private bool roundTripWarning;

    /// <summary>
    /// Runs the measurement loop until the host stops: take ownership of the attestation, then measure once per
    /// <see cref="ClockMonitorOptions.IntervalSeconds"/>.
    /// </summary>
    /// <param name="stoppingToken">Signals host shutdown.</param>
    /// <returns>A task that completes when the loop has ended and the attestation has been invalidated.</returns>
    /// <exception cref="IOException">Another monitor owns the attestation, or the attestation cannot be removed.</exception>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var ownership = writer.AcquireOwnership();
        try
        {
            // Discard any attestation left over from a previous run.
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

    /// <summary>
    /// Performs one measurement cycle: measure, validate against the acceptance limits, write the attestation and
    /// log threshold transitions. On failure the attestation is removed.
    /// </summary>
    /// <param name="cancellationToken">Cancels the measurement.</param>
    /// <returns><see langword="true"/> if an attestation was written; <see langword="false"/> if the measurement failed
    /// and the attestation was invalidated.</returns>
    /// <remarks>
    /// Measurement, network, timeout and file errors are handled here; other exceptions propagate.
    /// A failure is logged as an error only for the first failure after a success (or at start); repeated failures are logged at debug level.
    /// </remarks>
    public async Task<bool> CheckOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            logger.LogDebug(ClockMonitorEventIds.MeasurementStarted, "Starting clock measurement.");
            var measurement = await probe.MeasureAsync(cancellationToken);
            // Re-check the limits here as well, whatever the probe did.
            NtpProtocol.ValidateMeasurement(measurement, options.Value);
            await writer.WriteAsync(measurement, cancellationToken);
            if (attestationAvailable is not true)
                logger.LogInformation(ClockMonitorEventIds.ClockAvailable, "Clock attestation is available.");
            attestationAvailable = true;
            var exceedsOffset = Math.Abs(measurement.OffsetMilliseconds) > WarningThresholdMilliseconds;
            var exceedsRoundTrip = measurement.RoundTripMilliseconds > WarningThresholdMilliseconds;
            // Warnings are edge-triggered: log when the threshold is crossed and when it is left, not every cycle.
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
            // Fail closed: without a fresh valid measurement the server must not issue timestamps.
            attestationAvailable = false;
            InvalidateAttestation();
            return false;
        }
    }

    /// <summary>
    /// Removes the attestation file and logs it.
    /// </summary>
    /// <exception cref="IOException">The attestation cannot be removed; this is logged as critical and rethrown because the monitor cannot continue safely.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to the attestation file is denied; handled like <see cref="IOException"/>.</exception>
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
