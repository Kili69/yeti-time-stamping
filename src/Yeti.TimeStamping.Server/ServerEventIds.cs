namespace Yeti.TimeStamping.Server;

internal static class ServerEventIds
{
    public static readonly EventId ServerStarted = new(2000, nameof(ServerStarted));
    public static readonly EventId ServerStopped = new(2001, nameof(ServerStopped));
    public static readonly EventId TlsCertificateSelected = new(2002, nameof(TlsCertificateSelected));
    public static readonly EventId TimestampIssued = new(2100, nameof(TimestampIssued));
    public static readonly EventId InvalidLanguageHeader = new(2200, nameof(InvalidLanguageHeader));
    public static readonly EventId MissingSourceAddress = new(2201, nameof(MissingSourceAddress));
    public static readonly EventId AdmissionCapacityExhausted = new(2202, nameof(AdmissionCapacityExhausted));
    public static readonly EventId AttestationReadFailed = new(2203, nameof(AttestationReadFailed));
    public static readonly EventId TimestampIssuanceBlocked = new(2204, nameof(TimestampIssuanceBlocked));
    public static readonly EventId TimestampSigningFailed = new(2205, nameof(TimestampSigningFailed));
    public static readonly EventId PublicCertificateUnavailable = new(2206, nameof(PublicCertificateUnavailable));
}
