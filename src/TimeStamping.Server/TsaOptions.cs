namespace TimeStamping.Server;

public sealed class TsaOptions
{
    public const string Section = "Timestamping";
    public string VaultUri { get; set; } = "";
    public string CertificateName { get; set; } = "";
    public string CertificateVersion { get; set; } = "";
    public string PolicyOid { get; set; } = "";
    public string ClockAttestationPath { get; set; } = "";
    public int ClockAttestationMaxAgeSeconds { get; set; } = 60;
    public int MaximumClockOffsetMilliseconds { get; set; } = 500;
    public int RequestsPerMinute { get; set; } = 60;
    public const int MaximumRequestBytes = 16 * 1024;
}

public sealed class TimestampRejectedException(int failureBit, string message) : Exception(message)
{
    public int FailureBit { get; } = failureBit;
}
