using System.Net.Sockets;
using Microsoft.Extensions.Options;

namespace Yeti.TimeStamping.ClockMonitor;

internal sealed record ClockSourceCheckResult(ClockSourceOptions Source, ClockMeasurement? Measurement,
    bool WithinLimits, string? Error);

internal static class ClockSourceDiagnostics
{
    internal static async Task<ClockSourceCheckResult[]> CheckAsync(ClockMonitorOptions settings,
        CancellationToken cancellationToken,
        Func<ClockSourceOptions, IOptions<ClockMonitorOptions>, INtpClockProbe>? createProbe = null)
    {
        if (!ClockMonitorOptions.IsValid(settings))
            throw new ArgumentException("Invalid clock-monitor configuration for source diagnostics.", nameof(settings));

        // Diagnostic probes never publish attestations or change the service's acceptance limits.
        var probeOptions = Options.Create(new ClockMonitorOptions
        {
            TimeoutSeconds = settings.TimeoutSeconds,
            MaximumClockOffsetMilliseconds = double.MaxValue,
            MaximumRoundTripMilliseconds = double.MaxValue,
            MaximumRootDistanceMilliseconds = double.MaxValue
        });
        createProbe ??= static (source, options) => source.IsNts
            ? new NtsClockProbe(source, options, TimeProvider.System)
            : new NtpClockProbe(options, TimeProvider.System, source);
        var sources = settings.Sources.Length == 0
            ? [new ClockSourceOptions { Server = settings.NtpServer, Port = settings.NtpPort }]
            : settings.Sources;

        return await Task.WhenAll(sources.Select(async source =>
        {
            INtpClockProbe? probe = null;
            try
            {
                probe = createProbe(source, probeOptions);
                var measurement = await probe.MeasureAsync(cancellationToken);
                try
                {
                    NtpProtocol.ValidateMeasurement(measurement, settings);
                    return new ClockSourceCheckResult(source, measurement, true, null);
                }
                catch (ClockMeasurementException exception)
                {
                    return new ClockSourceCheckResult(source, measurement, false, exception.Message);
                }
            }
            catch (Exception exception) when (exception is ClockMeasurementException or SocketException
                or TimeoutException or IOException or UnauthorizedAccessException)
            {
                return new ClockSourceCheckResult(source, null, false, exception.Message);
            }
            finally
            {
                (probe as IDisposable)?.Dispose();
            }
        }));
    }
}
