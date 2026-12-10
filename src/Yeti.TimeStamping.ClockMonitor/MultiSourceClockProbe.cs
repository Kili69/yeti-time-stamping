using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Yeti.TimeStamping.ClockMonitor;

/// <summary>
/// A measurement of one source together with the source it came from.
/// </summary>
/// <param name="Source">The configured source.</param>
/// <param name="Measurement">Its measurement, already validated against the acceptance limits.</param>
public sealed record SourceMeasurement(ClockSourceOptions Source, ClockMeasurement Measurement);

/// <summary>
/// Measures all configured sources in parallel and condenses them into one measurement by forming a quorum
/// (see <see cref="SelectQuorum"/>).
/// </summary>
public sealed class MultiSourceClockProbe : INtpClockProbe, IDisposable
{
    /// <summary>One probe per entry of <see cref="ClockMonitorOptions.Sources"/>.</summary>
    private readonly (ClockSourceOptions Source, INtpClockProbe Probe)[] probes;
    /// <summary>Whether each source failed in its last cycle; limits failure/recovery logging to state changes.</summary>
    private readonly bool[] failedSources;
    private readonly ClockMonitorOptions settings;
    private readonly TimeProvider timeProvider;
    private readonly ILogger<MultiSourceClockProbe> logger;

    /// <summary>
    /// Creates the probe with the default per-source probes (NTS or NTP according to the source protocol).
    /// </summary>
    /// <param name="options">Monitor settings; <see cref="ClockMonitorOptions.Sources"/> defines the probes.</param>
    /// <param name="timeProvider">Clock and stopwatch abstraction.</param>
    /// <param name="logger">Logger for per-source events.</param>
    public MultiSourceClockProbe(IOptions<ClockMonitorOptions> options, TimeProvider timeProvider,
        ILogger<MultiSourceClockProbe> logger)
        : this(options, timeProvider, logger, source => source.IsNts
            ? new NtsClockProbe(source, options, timeProvider)
            : new NtpClockProbe(options, timeProvider, source))
    {
    }

    /// <summary>
    /// Creates the probe with a custom per-source probe factory (used by tests).
    /// </summary>
    /// <param name="options">Monitor settings; <see cref="ClockMonitorOptions.Sources"/> defines the probes.</param>
    /// <param name="timeProvider">Clock and stopwatch abstraction.</param>
    /// <param name="logger">Logger for per-source events.</param>
    /// <param name="createProbe">Creates the probe of one source.</param>
    public MultiSourceClockProbe(IOptions<ClockMonitorOptions> options, TimeProvider timeProvider,
        ILogger<MultiSourceClockProbe> logger, Func<ClockSourceOptions, INtpClockProbe> createProbe)
    {
        settings = options.Value;
        this.timeProvider = timeProvider;
        this.logger = logger;
        probes = settings.Sources.Select(source => (source, createProbe(source))).ToArray();
        failedSources = new bool[probes.Length];
    }

    /// <summary>
    /// Queries all sources in parallel and returns the quorum measurement.
    /// </summary>
    /// <param name="cancellationToken">Cancels all source measurements.</param>
    /// <returns>The combined measurement, with per-source details in <see cref="ClockMeasurement.Sources"/>.</returns>
    /// <exception cref="ClockMeasurementException">The host clock changed during the checks, or no unambiguous quorum exists.</exception>
    /// <remarks>
    /// A source that fails or exceeds the acceptance limits is logged and simply does not take part in the quorum.
    /// </remarks>
    public async Task<ClockMeasurement> MeasureAsync(CancellationToken cancellationToken)
    {
        var started = timeProvider.GetTimestamp();
        var startedAt = timeProvider.GetUtcNow();
        var results = await Task.WhenAll(probes.Select(async (entry, index) =>
        {
            try
            {
                var measurement = await entry.Probe.MeasureAsync(cancellationToken);
                NtpProtocol.ValidateMeasurement(measurement, settings);
                if (failedSources[index])
                    logger.LogInformation(ClockMonitorEventIds.SourceRecovered,
                        "{Protocol} source {Server} is available again.", entry.Source.Protocol, entry.Source.Server);
                failedSources[index] = false;
                logger.LogDebug(ClockMonitorEventIds.SourceMeasured,
                    "{Protocol} source {Server}: offset {OffsetMilliseconds} ms, uncertainty {RootDistanceMilliseconds} ms.",
                    entry.Source.Protocol, entry.Source.Server, measurement.OffsetMilliseconds, measurement.RootDistanceMilliseconds);
                return new SourceMeasurement(entry.Source, measurement);
            }
            catch (Exception exception) when (exception is ClockMeasurementException or SocketException
                or TimeoutException or IOException or UnauthorizedAccessException)
            {
                logger.Log(failedSources[index] ? LogLevel.Debug : LogLevel.Warning,
                    ClockMonitorEventIds.SourceFailed, exception,
                    "{Protocol} source {Server} failed and does not count toward the clock quorum.",
                    entry.Source.Protocol, entry.Source.Server);
                failedSources[index] = true;
                return null;
            }
        }));
        cancellationToken.ThrowIfCancellationRequested();
        var finishedAt = timeProvider.GetUtcNow();
        // Wall-clock time and the monotonic timer must agree; otherwise the host clock was stepped
        // while measuring and all offsets are unreliable.
        if (Math.Abs(((finishedAt - startedAt) - timeProvider.GetElapsedTime(started)).TotalMilliseconds) > 10)
            throw new ClockMeasurementException("The host clock changed during the parallel source checks.");
        return SelectQuorum(results.OfType<SourceMeasurement>().ToArray(), settings);
    }

    /// <summary>
    /// Combines per-source measurements into one measurement, or fails if they do not agree.
    /// </summary>
    /// <param name="results">Successful source measurements.</param>
    /// <param name="settings">Acceptance limits and quorum requirements (<see cref="ClockMonitorOptions.MinimumSources"/>
    /// and <see cref="ClockMonitorOptions.MinimumNtsSources"/>).</param>
    /// <returns>
    /// A measurement whose offset is the midpoint, and whose root distance is the half-width, of the combined agreement
    /// interval; the round trip is the largest of the accepted sources and <see cref="ClockMeasurement.CheckedAtUtc"/>
    /// the earliest of them. <see cref="ClockMeasurement.Sources"/> lists all inputs with their quorum membership.
    /// </returns>
    /// <exception cref="ClockMeasurementException">A measurement is outside the limits, no group of sources satisfies the quorum
    /// requirements, or the satisfying groups are mutually disjoint (ambiguous time).</exception>
    /// <remarks>
    /// Each source defines the interval [offset - rootDistance, offset + rootDistance] in which the true offset is expected
    /// (a Marzullo-style intersection). A point is a quorum candidate if enough sources (and enough NTS sources) cover it.
    /// Candidate intervals must overlap or touch each other; if they are separated, two inconsistent time truths exist and
    /// no attestation is produced.
    /// </remarks>
    public static ClockMeasurement SelectQuorum(IReadOnlyList<SourceMeasurement> results, ClockMonitorOptions settings)
    {
        foreach (var result in results)
            NtpProtocol.ValidateMeasurement(result.Measurement, settings);
        var intervals = results.Select(result => (
            Result: result,
            Lower: result.Measurement.OffsetMilliseconds - result.Measurement.RootDistanceMilliseconds,
            Upper: result.Measurement.OffsetMilliseconds + result.Measurement.RootDistanceMilliseconds)).ToArray();
        var candidates = new List<(double Lower, double Upper, SourceMeasurement[] Members)>();
        var boundaries = intervals.SelectMany(interval => new[] { interval.Lower, interval.Upper }).Distinct().Order().ToArray();
        // Test every interval boundary and every midpoint between neighbouring boundaries, which covers
        // each distinct combination of overlapping intervals.
        var points = boundaries.Concat(boundaries.Zip(boundaries.Skip(1), (left, right) => (left + right) / 2)).Order();
        foreach (var point in points)
        {
            var members = intervals.Where(interval => interval.Lower <= point && interval.Upper >= point).ToArray();
            if (members.Length >= settings.MinimumSources &&
                members.Count(member => member.Result.Source.IsNts) >= settings.MinimumNtsSources)
                candidates.Add((members.Max(member => member.Lower), members.Min(member => member.Upper),
                    members.Select(member => member.Result).ToArray()));
        }
        if (candidates.Count == 0)
            throw new ClockMeasurementException("No consistent clock quorum satisfies MinimumSources and MinimumNtsSources.");
        candidates.Sort((left, right) => left.Lower.CompareTo(right.Lower));
        var lower = candidates[0].Lower;
        var upper = candidates[0].Upper;
        // Merge the candidates into one range; a gap between them means conflicting quorums.
        foreach (var candidate in candidates.Skip(1))
        {
            if (candidate.Lower > upper)
                throw new ClockMeasurementException("Conflicting clock quorums exist; no unambiguous attestation is possible.");
            upper = Math.Max(upper, candidate.Upper);
        }
        var accepted = candidates.SelectMany(candidate => candidate.Members).Distinct().ToArray();
        var sourceOffsets = results.Select(result => new SourceOffset(
            result.Source.IsNts ? "nts" : "ntp", result.Source.Server, result.Source.EffectivePort,
            result.Measurement.OffsetMilliseconds, result.Measurement.RoundTripMilliseconds,
            result.Measurement.RootDistanceMilliseconds, accepted.Contains(result))).ToArray();
        var measurement = new ClockMeasurement(accepted.Min(result => result.Measurement.CheckedAtUtc),
            (lower + upper) / 2, accepted.Max(result => result.Measurement.RoundTripMilliseconds), (upper - lower) / 2,
            sourceOffsets);
        NtpProtocol.ValidateMeasurement(measurement, settings);
        return measurement;
    }

    /// <summary>Disposes all per-source probes that hold resources (for example NTS sessions and their keys).</summary>
    public void Dispose()
    {
        foreach (var entry in probes)
            (entry.Probe as IDisposable)?.Dispose();
    }
}
