using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Yeti.TimeStamping.ClockMonitor;

/// <summary>
/// Publishes the clock attestation: a small JSON file at <see cref="ClockMonitorOptions.AttestationPath"/>
/// that the time-stamp server reads to decide whether the host clock is currently trustworthy.
/// </summary>
/// <remarks>
/// The attestation is fail-closed: it exists only while the latest measurement was accepted. Writes are atomic
/// (temporary file, flush to disk, replace) so a reader never observes a partially written file.
/// The JSON contains <c>CheckedAtUtc</c>, <c>OffsetMilliseconds</c>, <c>MinimumSources</c> and a <c>Sources</c>
/// array (property names are written as declared, without a naming policy).
/// </remarks>
/// <param name="options">Monitor settings that supply the attestation path and the configured sources.</param>
public sealed class AttestationWriter(IOptions<ClockMonitorOptions> options)
{
    /// <summary>
    /// Takes exclusive ownership of the attestation by holding an exclusive lock on
    /// <c>&lt;AttestationPath&gt;.lock</c>, so only one monitor instance can write the attestation.
    /// </summary>
    /// <returns>The open lock file; the caller must keep it open for as long as it owns the attestation and dispose it afterwards.</returns>
    /// <exception cref="IOException">The lock file is already held by another process.</exception>
    public FileStream AcquireOwnership() => new(options.Value.AttestationPath + ".lock",
        FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);

    /// <summary>
    /// Atomically writes the attestation for an accepted measurement, replacing any previous attestation.
    /// </summary>
    /// <param name="measurement">The accepted measurement; <see cref="ClockMeasurement.OffsetMilliseconds"/> is
    /// positive when the host clock is ahead of the reference time.</param>
    /// <param name="cancellationToken">Cancels the write; the temporary file is removed and the previous attestation stays untouched.</param>
    /// <returns>A task that completes when the attestation has been replaced.</returns>
    /// <remarks>
    /// Every configured source is listed, including those without a result in this cycle (their measurement
    /// values are <see langword="null"/>), so the server can show the complete source list.
    /// </remarks>
    public async Task WriteAsync(ClockMeasurement measurement, CancellationToken cancellationToken)
    {
        var path = options.Value.AttestationPath;
        // The temporary file lives next to the target so that the final replace stays on one volume.
        var temporaryPath = Path.Combine(Path.GetDirectoryName(path)!,
            $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                var settings = options.Value;
                var offsets = measurement.Sources ?? [];
                // The sources are informational: the server shows them on its public page.
                await JsonSerializer.SerializeAsync(stream,
                    new
                    {
                        measurement.CheckedAtUtc,
                        measurement.OffsetMilliseconds,
                        MinimumSources = settings.GetEffectiveMinimumSources(),
                        Sources = settings.GetEffectiveSources().Select(source =>
                        {
                            var protocol = source.IsNts ? "nts" : "ntp";
                            var result = offsets.FirstOrDefault(offset => offset.Protocol == protocol &&
                                string.Equals(offset.Server, source.Server, StringComparison.OrdinalIgnoreCase) &&
                                offset.Port == source.EffectivePort);
                            // A single configured source is the attested measurement itself.
                            if (result is null && offsets.Count == 0 && settings.GetEffectiveSources().Length == 1)
                                result = new SourceOffset(protocol, source.Server, source.EffectivePort,
                                    measurement.OffsetMilliseconds, measurement.RoundTripMilliseconds,
                                    measurement.RootDistanceMilliseconds, true);
                            return new
                            {
                                Protocol = protocol,
                                source.Server,
                                Port = source.EffectivePort,
                                OffsetMilliseconds = result?.OffsetMilliseconds,
                                RoundTripMilliseconds = result?.RoundTripMilliseconds,
                                UncertaintyMilliseconds = result?.UncertaintyMilliseconds,
                                InQuorum = result?.InQuorum
                            };
                        })
                    },
                    cancellationToken: cancellationToken);
                await stream.FlushAsync(cancellationToken);
                // Force the data to disk before it becomes visible under the final name.
                stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            // File.Replace needs an existing target; otherwise a plain move creates it.
            if (File.Exists(path))
                File.Replace(temporaryPath, path, destinationBackupFileName: null);
            else
                File.Move(temporaryPath, path);
        }
        finally
        {
            // Removes the temporary file after a failure; after a successful replace it no longer exists.
            File.Delete(temporaryPath);
        }
    }

    /// <summary>
    /// Deletes the attestation file so the server stops trusting the clock (fail-closed).
    /// </summary>
    /// <exception cref="IOException">The file cannot be deleted.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to the file is denied.</exception>
    public void Invalidate() => File.Delete(options.Value.AttestationPath);
}
