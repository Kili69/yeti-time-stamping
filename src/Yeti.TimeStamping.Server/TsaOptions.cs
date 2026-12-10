using System.Security.Cryptography.X509Certificates;

namespace Yeti.TimeStamping.Server;

/// <summary>
/// Configuration of the timestamp authority, bound from the <c>Timestamping</c> section of the server configuration.
/// </summary>
public sealed class TsaOptions
{
    /// <summary>Name of the configuration section.</summary>
    public const string Section = "Timestamping";
    /// <summary>Gets or sets the SHA-1 thumbprint (40 hex characters) of the TSA signing certificate.</summary>
    public string CertificateThumbprint { get; set; } = "";
    /// <summary>Gets or sets the certificate store name that contains the TSA certificate (default <c>My</c>).</summary>
    public string CertificateStoreName { get; set; } = "My";
    /// <summary>Gets or sets the certificate store location of the TSA certificate (default LocalMachine).</summary>
    public StoreLocation CertificateStoreLocation { get; set; } = StoreLocation.LocalMachine;
    /// <summary>
    /// Gets or sets the TSA policy OID embedded in every token. It must be an OID owned by the operator; issuance
    /// fails while it is empty.
    /// </summary>
    public string PolicyOid { get; set; } = "";
    /// <summary>Gets or sets the path of the clock attestation JSON file written by the clock-monitor service.</summary>
    public string ClockAttestationPath { get; set; } = "";
    /// <summary>
    /// Gets or sets the maximum age of the clock attestation, in seconds, after which issuance is blocked
    /// (default 90; startup validation requires 1 to 3600).
    /// </summary>
    public int ClockAttestationMaxAgeSeconds { get; set; } = 90;
    /// <summary>
    /// Gets or sets the maximum accepted absolute clock offset reported by the attestation, in milliseconds
    /// (default 500; startup validation requires 0 to 60000).
    /// </summary>
    public int MaximumClockOffsetMilliseconds { get; set; } = 500;
    /// <summary>
    /// Gets or sets the global number of timestamps that may be signed per one-minute window across all clients
    /// (default 60; must be greater than zero).
    /// </summary>
    public int RequestsPerMinute { get; set; } = 60;
    /// <summary>
    /// Gets or sets the minimum pause per client, in seconds, between the completion of one request and the next
    /// admitted request (default 10; startup validation requires 1 to 3600).
    /// </summary>
    public int ClientRequestIntervalSeconds { get; set; } = 10;
    /// <summary>
    /// Gets or sets the banned client addresses or canonical CIDR networks (for example <c>192.0.2.7</c> or
    /// <c>198.51.100.0/24</c>); matching clients receive 403 on every endpoint.
    /// </summary>
    public string[] BannedIpAddressesOrRanges { get; set; } = [];
    /// <summary>Maximum accepted size of a timestamp request body in bytes (16 KiB).</summary>
    public const int MaximumRequestBytes = 16 * 1024;
}

/// <summary>
/// Signals that a request must be answered with a rejection response carrying an RFC 3161 failure bit.
/// </summary>
/// <param name="failureBit">PKIFailureInfo bit number, for example 2 badRequest or 14 timeNotAvailable.</param>
/// <param name="message">Reason sent to the client as status string.</param>
public sealed class TimestampRejectedException(int failureBit, string message) : Exception(message)
{
    /// <summary>Gets the PKIFailureInfo bit number to report to the client.</summary>
    public int FailureBit { get; } = failureBit;
}

/// <summary>
/// Signals that the global signing rate limit (<see cref="TsaOptions.RequestsPerMinute"/>) is exhausted; the
/// request is answered with HTTP 429 instead of a timestamp response.
/// </summary>
public sealed class SigningCapacityExceededException() : Exception("The global signing capacity is exhausted.");
