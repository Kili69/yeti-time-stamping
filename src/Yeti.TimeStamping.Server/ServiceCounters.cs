namespace Yeti.TimeStamping.Server;

/// <summary>
/// Thread-safe in-memory counters of issued and rejected timestamp requests since process start.
/// </summary>
public sealed class ServiceCounters
{
    private long issued;
    private long rejected;
    /// <summary>Gets the number of timestamp responses issued since start.</summary>
    public long Issued => Interlocked.Read(ref issued);
    /// <summary>Gets the number of requests answered with a rejection or a signing-failure response since start.</summary>
    public long Rejected => Interlocked.Read(ref rejected);
    /// <summary>Gets the UTC time at which this counter instance (and thus the service) was created.</summary>
    public DateTimeOffset StartedAtUtc { get; } = DateTimeOffset.UtcNow;
    /// <summary>Counts one issued timestamp.</summary>
    public void RecordIssued() => Interlocked.Increment(ref issued);
    /// <summary>Counts one rejected request.</summary>
    public void RecordRejected() => Interlocked.Increment(ref rejected);
}
