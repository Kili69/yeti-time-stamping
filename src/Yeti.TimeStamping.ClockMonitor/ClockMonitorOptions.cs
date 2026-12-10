namespace Yeti.TimeStamping.ClockMonitor;

/// <summary>
/// Settings of the clock monitor, bound from the <see cref="Section"/> configuration section.
/// </summary>
/// <remarks>
/// Either the legacy single-server settings (<see cref="NtpServer"/>, <see cref="NtpPort"/>) or the
/// <see cref="Sources"/> list are used; a non-empty <see cref="Sources"/> list takes precedence.
/// </remarks>
public sealed class ClockMonitorOptions
{
    /// <summary>Name of the configuration section.</summary>
    public const string Section = "ClockMonitor";
    /// <summary>Legacy single NTP server host name or address; used only when <see cref="Sources"/> is empty.</summary>
    public string NtpServer { get; set; } = "";
    /// <summary>UDP port of the legacy <see cref="NtpServer"/> (1-65535, default 123).</summary>
    public int NtpPort { get; set; } = 123;
    /// <summary>Configured NTP/NTS reference sources (at most 16). When empty, the legacy single server is used.</summary>
    public ClockSourceOptions[] Sources { get; set; } = [];
    /// <summary>Minimum number of agreeing sources required for a quorum (1 to the number of sources, default 2).</summary>
    public int MinimumSources { get; set; } = 2;
    /// <summary>
    /// Minimum number of authenticated NTS sources that must take part in the quorum
    /// (0 to <see cref="MinimumSources"/>, default 0).
    /// </summary>
    public int MinimumNtsSources { get; set; } = 0;
    /// <summary>Fully qualified local path of the attestation JSON file (UNC paths are rejected).</summary>
    public string AttestationPath { get; set; } = "";
    /// <summary>Seconds between two measurements (5-1800, default 60).</summary>
    public int IntervalSeconds { get; set; } = 60;
    /// <summary>Seconds a single source measurement may take, including NTS key establishment (1-10, default 3; must be below <see cref="IntervalSeconds"/>).</summary>
    public int TimeoutSeconds { get; set; } = 3;
    /// <summary>
    /// Largest accepted |offset| + root distance in milliseconds (0-60000, default 500), i.e. the worst-case
    /// deviation of the host clock from the reference.
    /// </summary>
    public double MaximumClockOffsetMilliseconds { get; set; } = 500;
    /// <summary>Largest accepted network round trip in milliseconds (greater than 0 and at most 1000, default 500).</summary>
    public double MaximumRoundTripMilliseconds { get; set; } = 500;
    /// <summary>Largest accepted root distance (measurement uncertainty) in milliseconds (greater than 0 and at most 1000, default 500).</summary>
    public double MaximumRootDistanceMilliseconds { get; set; } = 500;

    // Sources replaces the legacy single NtpServer setting when it is not empty.
    /// <summary>
    /// Returns the sources that are actually monitored: <see cref="Sources"/>, or a single NTP source built from
    /// <see cref="NtpServer"/> and <see cref="NtpPort"/> when <see cref="Sources"/> is empty.
    /// </summary>
    /// <returns>The effective source list.</returns>
    public ClockSourceOptions[] GetEffectiveSources() => Sources.Length == 0
        ? [new ClockSourceOptions { Server = NtpServer, Port = NtpPort }]
        : Sources;

    /// <summary>
    /// Returns the quorum size that applies: 1 in legacy single-server mode, otherwise <see cref="MinimumSources"/>.
    /// </summary>
    /// <returns>The effective minimum number of sources.</returns>
    public int GetEffectiveMinimumSources() => Sources.Length == 0 ? 1 : MinimumSources;

    /// <summary>
    /// Validates a complete configuration (used for options validation at start-up).
    /// </summary>
    /// <param name="options">The options to check.</param>
    /// <returns><see langword="true"/> if the sources and quorum are feasible, the attestation path is an absolute local
    /// path with a file name, and all intervals and thresholds are within their allowed ranges.</returns>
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

    /// <summary>Checks the source list and quorum settings, honouring the legacy single-server fallback.</summary>
    /// <param name="options">The options to check.</param>
    /// <returns><see langword="true"/> if the sources are valid and a quorum is achievable.</returns>
    private static bool HasValidSources(ClockMonitorOptions options)
    {
        if (options.Sources is null)
            return false;
        if (options.Sources.Length == 0)
            return ClockSourceOptions.IsValidHost(options.NtpServer) && options.NtpPort is > 0 and <= 65535;
        // Sources are unique per protocol and host (case-insensitive, ignoring a trailing dot), and the
        // quorum requirements must be satisfiable with the configured number of (NTS) sources.
        return options.Sources.Length <= 16 &&
            options.Sources.All(source => source is not null && ClockSourceOptions.IsValid(source)) &&
            options.Sources.Select(source => $"{source.Protocol}:{source.Server.TrimEnd('.')}").Distinct(StringComparer.OrdinalIgnoreCase)
                .Count() == options.Sources.Length &&
            options.MinimumSources >= 1 && options.MinimumSources <= options.Sources.Length &&
            options.MinimumNtsSources >= 0 && options.MinimumNtsSources <= options.MinimumSources &&
            options.MinimumNtsSources <= options.Sources.Count(source => source.IsNts);
    }
}

/// <summary>
/// Configuration of one NTP or NTS reference source.
/// </summary>
public sealed class ClockSourceOptions
{
    /// <summary>Protocol of the source: <c>ntp</c> (plain NTP, RFC 5905) or <c>nts</c> (authenticated, RFC 8915); case-insensitive, default <c>ntp</c>.</summary>
    public string Protocol { get; set; } = "ntp";
    /// <summary>Host name or IP address of the source (for NTS: of the NTS-KE server, which also validates its TLS certificate).</summary>
    public string Server { get; set; } = "";
    /// <summary>Optional port override (1-65535); when unset, <see cref="EffectivePort"/> applies. For NTS this is the NTS-KE TCP port.</summary>
    public int? Port { get; set; }
    /// <summary>Gets a value indicating whether <see cref="Protocol"/> selects NTS.</summary>
    public bool IsNts => string.Equals(Protocol, "nts", StringComparison.OrdinalIgnoreCase);
    /// <summary>Gets the configured <see cref="Port"/>, or the protocol default: 4460 (NTS-KE) for NTS, 123 (NTP) otherwise.</summary>
    public int EffectivePort => Port ?? (IsNts ? 4460 : 123);

    /// <summary>Validates a single source.</summary>
    /// <param name="source">The source to check.</param>
    /// <returns><see langword="true"/> if the protocol is <c>ntp</c> or <c>nts</c>, the host is valid and the effective port is 1-65535.</returns>
    public static bool IsValid(ClockSourceOptions source) =>
        (source.IsNts || string.Equals(source.Protocol, "ntp", StringComparison.OrdinalIgnoreCase)) &&
        IsValidHost(source.Server) && source.EffectivePort is > 0 and <= 65535;

    /// <summary>Checks that a string is a plain ASCII DNS name or IP address.</summary>
    /// <param name="host">The host text to check.</param>
    /// <returns><see langword="true"/> if it is non-blank, has no surrounding whitespace, contains no <c>%</c> (IPv6 zone ids) or
    /// non-ASCII characters, and is recognised by <see cref="Uri.CheckHostName(string)"/>.</returns>
    public static bool IsValidHost(string host) =>
        !string.IsNullOrWhiteSpace(host) && host == host.Trim() &&
        !host.Contains('%') && host.All(character => character <= 127) &&
        Uri.CheckHostName(host) != UriHostNameType.Unknown;
}
