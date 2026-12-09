namespace Yeti.TimeStamping.ClockMonitor;

public sealed class ClockMonitorOptions
{
    public const string Section = "ClockMonitor";
    public string NtpServer { get; set; } = "";
    public int NtpPort { get; set; } = 123;
    public ClockSourceOptions[] Sources { get; set; } = [];
    public int MinimumSources { get; set; } = 2;
    public int MinimumNtsSources { get; set; } = 0;
    public string AttestationPath { get; set; } = "";
    public int IntervalSeconds { get; set; } = 60;
    public int TimeoutSeconds { get; set; } = 3;
    public double MaximumClockOffsetMilliseconds { get; set; } = 500;
    public double MaximumRoundTripMilliseconds { get; set; } = 500;
    public double MaximumRootDistanceMilliseconds { get; set; } = 500;

    public static bool IsValid(ClockMonitorOptions options) =>
        HasValidSources(options) &&
        Path.IsPathFullyQualified(options.AttestationPath) &&
        !options.AttestationPath.StartsWith(@"\\", StringComparison.Ordinal) &&
        !string.IsNullOrWhiteSpace(Path.GetFileName(options.AttestationPath)) &&
        options.IntervalSeconds is >= 5 and <= 1800 &&
        options.TimeoutSeconds is >= 1 and <= 10 &&
        options.TimeoutSeconds < options.IntervalSeconds &&
        double.IsFinite(options.MaximumClockOffsetMilliseconds) &&
        options.MaximumClockOffsetMilliseconds is >= 0 and <= 60000 &&
        double.IsFinite(options.MaximumRoundTripMilliseconds) &&
        options.MaximumRoundTripMilliseconds is > 0 and <= 1000 &&
        double.IsFinite(options.MaximumRootDistanceMilliseconds) &&
        options.MaximumRootDistanceMilliseconds is > 0 and <= 1000;

    private static bool HasValidSources(ClockMonitorOptions options)
    {
        if (options.Sources is null)
            return false;
        if (options.Sources.Length == 0)
            return ClockSourceOptions.IsValidHost(options.NtpServer) && options.NtpPort is > 0 and <= 65535;
        return options.Sources.Length <= 16 &&
            options.Sources.All(source => source is not null && ClockSourceOptions.IsValid(source)) &&
            options.Sources.Select(source => $"{source.Protocol}:{source.Server.TrimEnd('.')}").Distinct(StringComparer.OrdinalIgnoreCase)
                .Count() == options.Sources.Length &&
            options.MinimumSources >= 1 && options.MinimumSources <= options.Sources.Length &&
            options.MinimumNtsSources >= 0 && options.MinimumNtsSources <= options.MinimumSources &&
            options.MinimumNtsSources <= options.Sources.Count(source => source.IsNts);
    }
}

public sealed class ClockSourceOptions
{
    public string Protocol { get; set; } = "ntp";
    public string Server { get; set; } = "";
    public int? Port { get; set; }
    public bool IsNts => string.Equals(Protocol, "nts", StringComparison.OrdinalIgnoreCase);
    public int EffectivePort => Port ?? (IsNts ? 4460 : 123);

    public static bool IsValid(ClockSourceOptions source) =>
        (source.IsNts || string.Equals(source.Protocol, "ntp", StringComparison.OrdinalIgnoreCase)) &&
        IsValidHost(source.Server) && source.EffectivePort is > 0 and <= 65535;

    public static bool IsValidHost(string host) =>
        !string.IsNullOrWhiteSpace(host) && host == host.Trim() &&
        !host.Contains('%') && host.All(character => character <= 127) &&
        Uri.CheckHostName(host) != UriHostNameType.Unknown;
}
