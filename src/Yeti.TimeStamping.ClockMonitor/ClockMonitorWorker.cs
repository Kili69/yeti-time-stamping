using System.Net.Sockets;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Yeti.TimeStamping.ClockMonitor;

public sealed class ClockMonitorWorker(INtpClockProbe probe, AttestationWriter writer,
    IOptions<ClockMonitorOptions> options, TimeProvider timeProvider,
    ILogger<ClockMonitorWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var ownership = writer.AcquireOwnership();
        try
        {
            InvalidateAttestation();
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
        }
    }

    public async Task<bool> CheckOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            logger.LogDebug("Starting clock measurement.");
            var measurement = await probe.MeasureAsync(cancellationToken);
            NtpProtocol.ValidateMeasurement(measurement, options.Value);
            await writer.WriteAsync(measurement, cancellationToken);
            logger.LogInformation(
                "Clock attested: offset {OffsetMilliseconds} ms, round trip {RoundTripMilliseconds} ms, root distance {RootDistanceMilliseconds} ms.",
                measurement.OffsetMilliseconds, measurement.RoundTripMilliseconds, measurement.RootDistanceMilliseconds);
            return true;
        }
        catch (Exception exception) when (exception is ClockMeasurementException or SocketException
            or TimeoutException or IOException or UnauthorizedAccessException)
        {
            logger.LogError(exception, "Clock check failed. Timestamp issuance is blocked until a successful measurement.");
            InvalidateAttestation();
            return false;
        }
    }

    private void InvalidateAttestation()
    {
        try
        {
            writer.Invalidate();
            logger.LogDebug("Clock attestation invalidated.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogCritical(exception, "Cannot remove the clock attestation. The monitor cannot safely continue.");
            throw;
        }
    }
}
