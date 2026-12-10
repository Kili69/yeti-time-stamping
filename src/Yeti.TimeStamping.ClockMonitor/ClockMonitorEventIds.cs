using Microsoft.Extensions.Logging;

namespace Yeti.TimeStamping.ClockMonitor;

/// <summary>
/// Stable log event identifiers of the clock monitor, so operators can filter and alert on them.
/// </summary>
/// <remarks>
/// The ranges group the events: 1000-1099 service lifecycle and measurement flow, 1100-1199 threshold
/// warnings, 1200-1299 failures and attestation invalidation, 1300-1399 individual time sources.
/// </remarks>
internal static class ClockMonitorEventIds
{
    /// <summary>The monitor loop started.</summary>
    public static readonly EventId MonitorStarted = new(1000, nameof(MonitorStarted));
    /// <summary>The monitor loop stopped.</summary>
    public static readonly EventId MonitorStopped = new(1001, nameof(MonitorStopped));
    /// <summary>A measurement cycle is starting.</summary>
    public static readonly EventId MeasurementStarted = new(1002, nameof(MeasurementStarted));
    /// <summary>A valid attestation was written after none was available (first success or recovery).</summary>
    public static readonly EventId ClockAvailable = new(1003, nameof(ClockAvailable));
    /// <summary>A measurement was accepted and attested.</summary>
    public static readonly EventId MeasurementAccepted = new(1004, nameof(MeasurementAccepted));
    /// <summary>The attested clock offset crossed the warning threshold (still within the acceptance limits).</summary>
    public static readonly EventId OffsetWarning = new(1100, nameof(OffsetWarning));
    /// <summary>The attested clock offset is back below the warning threshold.</summary>
    public static readonly EventId OffsetRecovered = new(1101, nameof(OffsetRecovered));
    /// <summary>The attested round trip crossed the warning threshold (still within the acceptance limits).</summary>
    public static readonly EventId RoundTripWarning = new(1102, nameof(RoundTripWarning));
    /// <summary>The attested round trip is back below the warning threshold.</summary>
    public static readonly EventId RoundTripRecovered = new(1103, nameof(RoundTripRecovered));
    /// <summary>A measurement cycle failed, so no attestation is available and timestamp issuance is blocked.</summary>
    public static readonly EventId ClockUnavailable = new(1200, nameof(ClockUnavailable));
    /// <summary>The attestation file was removed (fail-closed).</summary>
    public static readonly EventId AttestationInvalidated = new(1201, nameof(AttestationInvalidated));
    /// <summary>The attestation file could not be removed; the monitor cannot continue safely.</summary>
    public static readonly EventId InvalidationFailed = new(1202, nameof(InvalidationFailed));
    /// <summary>A single time source delivered a measurement within the acceptance limits.</summary>
    public static readonly EventId SourceMeasured = new(1300, nameof(SourceMeasured));
    /// <summary>A single time source failed and does not count toward the quorum.</summary>
    public static readonly EventId SourceFailed = new(1301, nameof(SourceFailed));
    /// <summary>A previously failed time source delivered a valid measurement again.</summary>
    public static readonly EventId SourceRecovered = new(1302, nameof(SourceRecovered));
}
