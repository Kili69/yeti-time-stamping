namespace Yeti.TimeStamping.Server;

public sealed class ServiceCounters
{
    private long issued;
    private long rejected;
    public long Issued => Interlocked.Read(ref issued);
    public long Rejected => Interlocked.Read(ref rejected);
    public DateTimeOffset StartedAtUtc { get; } = DateTimeOffset.UtcNow;
    public void RecordIssued() => Interlocked.Increment(ref issued);
    public void RecordRejected() => Interlocked.Increment(ref rejected);
}
