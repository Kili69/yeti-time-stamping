using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Yeti.TimeStamping.ClockMonitor;

public sealed class AttestationWriter(IOptions<ClockMonitorOptions> options)
{
    public FileStream AcquireOwnership() => new(options.Value.AttestationPath + ".lock",
        FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);

    public async Task WriteAsync(ClockMeasurement measurement, CancellationToken cancellationToken)
    {
        var path = options.Value.AttestationPath;
        var temporaryPath = Path.Combine(Path.GetDirectoryName(path)!,
            $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream,
                    new { measurement.CheckedAtUtc, measurement.OffsetMilliseconds },
                    cancellationToken: cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(path))
                File.Replace(temporaryPath, path, destinationBackupFileName: null);
            else
                File.Move(temporaryPath, path);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    public void Invalidate() => File.Delete(options.Value.AttestationPath);
}
