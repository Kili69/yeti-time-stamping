using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Yeti.TimeStamping.Server;

public interface ITimestampClock
{
    Task<DateTimeOffset> GetUtcNowAsync(CancellationToken cancellationToken);
}

public sealed class AttestedClock(IOptions<TsaOptions> options, TimeProvider timeProvider,
    ILogger<AttestedClock> logger) : ITimestampClock
{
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
        if (attestation is null || attestation.CheckedAtUtc == default ||
            attestation.CheckedAtUtc > now ||
            now - attestation.CheckedAtUtc > TimeSpan.FromSeconds(settings.ClockAttestationMaxAgeSeconds) ||
            !double.IsFinite(attestation.OffsetMilliseconds) ||
            Math.Abs(attestation.OffsetMilliseconds) > settings.MaximumClockOffsetMilliseconds)
            throw new TimestampRejectedException(14, "Clock attestation is stale or outside the allowed offset.");
        return now;
    }

    public sealed record ClockAttestation(
        [property: JsonRequired] DateTimeOffset CheckedAtUtc,
        [property: JsonRequired] double OffsetMilliseconds);
}
