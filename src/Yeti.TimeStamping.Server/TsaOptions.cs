using System.Security.Cryptography.X509Certificates;

namespace Yeti.TimeStamping.Server;

public sealed class TsaOptions
{
    public const string Section = "Timestamping";
    public string CertificateThumbprint { get; set; } = "";
    public string CertificateStoreName { get; set; } = "My";
    public StoreLocation CertificateStoreLocation { get; set; } = StoreLocation.LocalMachine;
    public string PolicyOid { get; set; } = "";
    public string ClockAttestationPath { get; set; } = "";
    public int ClockAttestationMaxAgeSeconds { get; set; } = 90;
    public int MaximumClockOffsetMilliseconds { get; set; } = 500;
    public int RequestsPerMinute { get; set; } = 60;
    public int ClientRequestIntervalSeconds { get; set; } = 10;
    public string[] BannedIpAddressesOrRanges { get; set; } = [];
    public const int MaximumRequestBytes = 16 * 1024;
}

public sealed class TimestampRejectedException(int failureBit, string message) : Exception(message)
{
    public int FailureBit { get; } = failureBit;
}

public sealed class SigningCapacityExceededException() : Exception("The global signing capacity is exhausted.");
