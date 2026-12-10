using System.Net.Sockets;
using Microsoft.Extensions.Options;

namespace Yeti.TimeStamping.ClockMonitor;

/// <summary>
/// Outcome of a diagnostic check of one source.
/// </summary>
/// <param name="Source">The checked source.</param>
/// <param name="Measurement">The measurement, or <see langword="null"/> if the source could not be measured.</param>
/// <param name="WithinLimits"><see langword="true"/> if the measurement satisfies the configured acceptance limits.</param>
/// <param name="Error">Why the source failed or exceeded the limits; <see langword="null"/> on success.</param>
internal sealed record ClockSourceCheckResult(ClockSourceOptions Source, ClockMeasurement? Measurement,
    bool WithinLimits, string? Error);

/// <summary>
/// Read-only diagnostics that query every configured source once (the <c>--check-sources</c> command line mode).
/// </summary>
internal static class ClockSourceDiagnostics
{
    /// <summary>
    /// Measures all effective sources in parallel and reports each result separately.
    /// </summary>
    /// <param name="settings">A valid monitor configuration.</param>
    /// <param name="cancellationToken">Cancels the checks.</param>
    /// <param name="createProbe">Optional probe factory (used by tests); defaults to NTS or NTP probes according to the source protocol.
    /// Probes that implement <see cref="IDisposable"/> are disposed after use.</param>
    /// <returns>One result per effective source, in configuration order.</returns>
    /// <exception cref="ArgumentException"><paramref name="settings"/> is not valid.</exception>
    /// <remarks>
    /// Failures of an individual source (measurement, network, timeout or I/O errors) are reported in its result
    /// instead of being thrown.
    /// </remarks>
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
        var sources = settings.GetEffectiveSources();

        return await Task.WhenAll(sources.Select(async source =>
        {
            INtpClockProbe? probe = null;
            try
            {
                probe = createProbe(source, probeOptions);
                var measurement = await probe.MeasureAsync(cancellationToken);
                // The probes run without limits (see above), so the real limits are applied here to report
                // an out-of-limits measurement together with its values.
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
