using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Yeti.TimeStamping.ClockMonitor;

public sealed record SourceMeasurement(ClockSourceOptions Source, ClockMeasurement Measurement);

public sealed class MultiSourceClockProbe : INtpClockProbe, IDisposable
{
    private readonly (ClockSourceOptions Source, INtpClockProbe Probe)[] probes;
    private readonly bool[] failedSources;
    private readonly ClockMonitorOptions settings;
    private readonly TimeProvider timeProvider;
    private readonly ILogger<MultiSourceClockProbe> logger;

    public MultiSourceClockProbe(IOptions<ClockMonitorOptions> options, TimeProvider timeProvider,
        ILogger<MultiSourceClockProbe> logger)
        : this(options, timeProvider, logger, source => source.IsNts
            ? new NtsClockProbe(source, options, timeProvider)
            : new NtpClockProbe(options, timeProvider, source))
    {
    }

    public MultiSourceClockProbe(IOptions<ClockMonitorOptions> options, TimeProvider timeProvider,
        ILogger<MultiSourceClockProbe> logger, Func<ClockSourceOptions, INtpClockProbe> createProbe)
    {
        settings = options.Value;
        this.timeProvider = timeProvider;
        this.logger = logger;
        probes = settings.Sources.Select(source => (source, createProbe(source))).ToArray();
        failedSources = new bool[probes.Length];
    }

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
        if (Math.Abs(((finishedAt - startedAt) - timeProvider.GetElapsedTime(started)).TotalMilliseconds) > 10)
            throw new ClockMeasurementException("The host clock changed during the parallel source checks.");
        return SelectQuorum(results.OfType<SourceMeasurement>().ToArray(), settings);
    }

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
        foreach (var candidate in candidates.Skip(1))
        {
            if (candidate.Lower > upper)
                throw new ClockMeasurementException("Conflicting clock quorums exist; no unambiguous attestation is possible.");
            upper = Math.Max(upper, candidate.Upper);
        }
        var accepted = candidates.SelectMany(candidate => candidate.Members).Distinct().ToArray();
        var measurement = new ClockMeasurement(accepted.Min(result => result.Measurement.CheckedAtUtc),
            (lower + upper) / 2, accepted.Max(result => result.Measurement.RoundTripMilliseconds), (upper - lower) / 2);
        NtpProtocol.ValidateMeasurement(measurement, settings);
        return measurement;
    }

    public void Dispose()
    {
        foreach (var entry in probes)
            (entry.Probe as IDisposable)?.Dispose();
    }
}
