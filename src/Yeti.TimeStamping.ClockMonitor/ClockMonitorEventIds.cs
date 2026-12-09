using Microsoft.Extensions.Logging;

namespace Yeti.TimeStamping.ClockMonitor;

internal static class ClockMonitorEventIds
{
    public static readonly EventId MonitorStarted = new(1000, nameof(MonitorStarted));
    public static readonly EventId MonitorStopped = new(1001, nameof(MonitorStopped));
    public static readonly EventId MeasurementStarted = new(1002, nameof(MeasurementStarted));
    public static readonly EventId ClockAvailable = new(1003, nameof(ClockAvailable));
    public static readonly EventId MeasurementAccepted = new(1004, nameof(MeasurementAccepted));
    public static readonly EventId OffsetWarning = new(1100, nameof(OffsetWarning));
    public static readonly EventId OffsetRecovered = new(1101, nameof(OffsetRecovered));
    public static readonly EventId RoundTripWarning = new(1102, nameof(RoundTripWarning));
    public static readonly EventId RoundTripRecovered = new(1103, nameof(RoundTripRecovered));
    public static readonly EventId ClockUnavailable = new(1200, nameof(ClockUnavailable));
    public static readonly EventId AttestationInvalidated = new(1201, nameof(AttestationInvalidated));
    public static readonly EventId InvalidationFailed = new(1202, nameof(InvalidationFailed));
    public static readonly EventId SourceMeasured = new(1300, nameof(SourceMeasured));
    public static readonly EventId SourceFailed = new(1301, nameof(SourceFailed));
    public static readonly EventId SourceRecovered = new(1302, nameof(SourceRecovered));
}
