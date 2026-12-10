namespace Yeti.TimeStamping.Server;

/// <summary>
/// Event IDs used for the structured log entries of the server (2000 series), so operators can filter and alert on them.
/// </summary>
internal static class ServerEventIds
{
    /// <summary>The server has started.</summary>
    public static readonly EventId ServerStarted = new(2000, nameof(ServerStarted));
    /// <summary>The server has stopped.</summary>
    public static readonly EventId ServerStopped = new(2001, nameof(ServerStopped));
    /// <summary>The TLS server certificate for the listener was chosen at startup.</summary>
    public static readonly EventId TlsCertificateSelected = new(2002, nameof(TlsCertificateSelected));
    /// <summary>A timestamp response was issued.</summary>
    public static readonly EventId TimestampIssued = new(2100, nameof(TimestampIssued));
    /// <summary>The Accept-Language header could not be parsed; the page falls back to English.</summary>
    public static readonly EventId InvalidLanguageHeader = new(2200, nameof(InvalidLanguageHeader));
    /// <summary>A request was refused because the connection has no remote IP address.</summary>
    public static readonly EventId MissingSourceAddress = new(2201, nameof(MissingSourceAddress));
    /// <summary>The client admission table is full of active clients, so a new client was refused.</summary>
    public static readonly EventId AdmissionCapacityExhausted = new(2202, nameof(AdmissionCapacityExhausted));
    /// <summary>The clock attestation file could not be read or parsed.</summary>
    public static readonly EventId AttestationReadFailed = new(2203, nameof(AttestationReadFailed));
    /// <summary>Issuance was refused because the clock is not trusted (failure bit 14).</summary>
    public static readonly EventId TimestampIssuanceBlocked = new(2204, nameof(TimestampIssuanceBlocked));
    /// <summary>Signing failed with a certificate, key or access error (reported to the client as failure bit 25).</summary>
    public static readonly EventId TimestampSigningFailed = new(2205, nameof(TimestampSigningFailed));
    /// <summary>The public TSA certificate could not be loaded for the home page or a certificate download.</summary>
    public static readonly EventId PublicCertificateUnavailable = new(2206, nameof(PublicCertificateUnavailable));
}
