using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Yeti.TimeStamping.Server;

/// <summary>
/// Supplies the trusted UTC time that is written into issued timestamp tokens.
/// </summary>
public interface ITimestampClock
{
    /// <summary>
    /// Gets the current UTC time, but only if the clock is currently considered trustworthy.
    /// </summary>
    /// <param name="cancellationToken">Token that cancels the asynchronous operation.</param>
    /// <returns>The current UTC time.</returns>
    /// <exception cref="TimestampRejectedException">
    /// The clock cannot be trusted; failure bit 14 (<c>timeNotAvailable</c>) is reported to the client.
    /// </exception>
    Task<DateTimeOffset> GetUtcNowAsync(CancellationToken cancellationToken);
}

/// <summary>
/// A <see cref="ITimestampClock"/> that gates issuance on a clock attestation file written by the separate
/// clock-monitor service. The returned time is the local system time from <paramref name="timeProvider"/>; the
/// attestation only proves that this clock was recently checked against reference sources and is within tolerance.
/// </summary>
/// <param name="options">TSA settings providing the attestation path and the age and offset thresholds.</param>
/// <param name="timeProvider">Source of the local UTC time (replaceable in tests).</param>
/// <param name="logger">Logger used to report unreadable attestations.</param>
public sealed class AttestedClock(IOptions<TsaOptions> options, TimeProvider timeProvider,
    ILogger<AttestedClock> logger) : ITimestampClock
{
    /// <summary>
    /// Reads the clock attestation and returns the current UTC time if the attestation is fresh and the
    /// reported offset is within <see cref="TsaOptions.MaximumClockOffsetMilliseconds"/>.
    /// </summary>
    /// <param name="cancellationToken">Token that cancels reading the attestation file.</param>
    /// <returns>The current UTC time from the configured <see cref="TimeProvider"/>.</returns>
    /// <exception cref="TimestampRejectedException">
    /// Failure bit 14 (<c>timeNotAvailable</c>): no attestation path is configured, the file cannot be read or
    /// parsed, or the attestation is missing required values, dated in the future, older than
    /// <see cref="TsaOptions.ClockAttestationMaxAgeSeconds"/>, or has a non-finite or too large offset.
    /// </exception>
    public async Task<DateTimeOffset> GetUtcNowAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (string.IsNullOrWhiteSpace(settings.ClockAttestationPath))
            throw new TimestampRejectedException(14, "No trusted clock attestation is configured.");
        ClockAttestation? attestation;
        try
        {
            await using var stream = new FileStream(settings.ClockAttestationPath, FileMode.Open,
                FileAccess.Read, FileShare.Read | FileShare.Delete, 4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            attestation = await JsonSerializer.DeserializeAsync<ClockAttestation>(stream,
                cancellationToken: cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogError(ServerEventIds.AttestationReadFailed, exception, "Clock attestation could not be read.");
            throw new TimestampRejectedException(14, "Clock attestation is unavailable.");
        }
        var now = timeProvider.GetUtcNow();
        // Fail closed: a missing, future-dated, stale or out-of-tolerance attestation blocks issuance.
        if (attestation is null || attestation.CheckedAtUtc == default ||
            attestation.CheckedAtUtc > now ||
            now - attestation.CheckedAtUtc > TimeSpan.FromSeconds(settings.ClockAttestationMaxAgeSeconds) ||
            !double.IsFinite(attestation.OffsetMilliseconds) ||
            Math.Abs(attestation.OffsetMilliseconds) > settings.MaximumClockOffsetMilliseconds)
            throw new TimestampRejectedException(14, "Clock attestation is stale or outside the allowed offset.");
        return now;
    }

    /// <summary>
    /// The JSON document published by the clock-monitor service describing its latest clock check.
    /// </summary>
    /// <param name="CheckedAtUtc">UTC time at which the monitor last verified the clock; required in the JSON.</param>
    /// <param name="OffsetMilliseconds">
    /// Measured offset of the local clock against the reference sources, in milliseconds; required in the JSON.
    /// Only its absolute value is evaluated.
    /// </param>
    /// <param name="MinimumSources">
    /// Number of agreeing reference sources the monitor requires. Informational here: it is shown on the public
    /// status but not evaluated by <see cref="AttestedClock.GetUtcNowAsync"/>.
    /// </param>
    /// <param name="Sources">The reference sources consulted by the monitor, or <see langword="null"/> if not published.</param>
    public sealed record ClockAttestation(
        [property: JsonRequired] DateTimeOffset CheckedAtUtc,
        [property: JsonRequired] double OffsetMilliseconds,
        int MinimumSources = 0,
        ReferenceSource[]? Sources = null);

    /// <summary>
    /// One reference time source consulted by the clock monitor, shown on the public status page and /clock-status.
    /// </summary>
    /// <param name="Protocol">Time protocol name, for example <c>nts</c>.</param>
    /// <param name="Server">Host name or address of the time server.</param>
    /// <param name="Port">Port of the time server.</param>
    /// <param name="OffsetMilliseconds">Offset of the local clock to this source, in milliseconds.</param>
    /// <param name="RoundTripMilliseconds">Measured network round-trip time, in milliseconds.</param>
    /// <param name="UncertaintyMilliseconds">Estimated measurement uncertainty, in milliseconds.</param>
    /// <param name="InQuorum">Whether this source took part in the agreeing quorum; <see langword="null"/> if unknown.</param>
    public sealed record ReferenceSource(string Protocol, string Server, int Port,
        double? OffsetMilliseconds = null, double? RoundTripMilliseconds = null,
        double? UncertaintyMilliseconds = null, bool? InQuorum = null)
    {
        /// <summary>
        /// Gets a value indicating whether the source uses Network Time Security (<see cref="Protocol"/> is
        /// <c>nts</c>, compared case-insensitively).
        /// </summary>
        public bool IsNts => string.Equals(Protocol, "nts", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Reads the attestation file for display purposes only; it performs no freshness or offset checks.
    /// </summary>
    /// <param name="path">Path of the attestation file; may be <see langword="null"/> or blank.</param>
    /// <param name="cancellationToken">Token that cancels reading the file.</param>
    /// <returns>
    /// The attestation, or <see langword="null"/> if no path is configured, the file cannot be read or parsed,
    /// or it contains no source list.
    /// </returns>
    // Best effort for the public page; returns null when the monitor has published no source list.
    public static async Task<ClockAttestation?> TryReadSourcesAsync(string? path, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous);
            var attestation = await JsonSerializer.DeserializeAsync<ClockAttestation>(stream,
                cancellationToken: cancellationToken);
            return attestation?.Sources is { Length: > 0 } ? attestation : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
