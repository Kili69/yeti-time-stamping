using System.Text;
using Microsoft.Extensions.Logging;

namespace Yeti.TimeStamping.Logging;

/// <summary>
/// Diagnostic file logger with a hard size cap: the active <c>.log</c> file never exceeds
/// <see cref="MaximumFileSize"/> bytes, and one <c>.save</c> backup is kept.
/// </summary>
/// <remarks>
/// When the next entry would exceed the limit, the active file is copied over the <c>.save</c> backup (replacing an
/// older one) and then emptied. Only the current file and one backup exist, so this is diagnostic logging, not an
/// audit archive. Entries contain a UTC timestamp, level, category, event ID, message and exception text, UTF-8 encoded.
/// </remarks>
[ProviderAlias("File")]
public sealed class RollingFileLoggerProvider : ILoggerProvider
{
    /// <summary>Maximum size of the active log file in bytes (1 MiB).</summary>
    public const int MaximumFileSize = 1_048_576;
    private readonly object sync = new();
    private readonly FileStream stream;
    private readonly string backupPath;
    private volatile bool disposed;

    /// <summary>Opens (or creates) the log file and rotates it immediately when it is already over the size limit.</summary>
    /// <param name="path">
    /// Absolute local path ending in <c>.log</c>. Environment variables and <c>%ProgramData%</c> are expanded; UNC
    /// paths are rejected. Missing directories are created.
    /// </param>
    /// <exception cref="ArgumentException">The path is empty, relative, a UNC path or has another extension.</exception>
    public RollingFileLoggerProvider(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        path = Environment.ExpandEnvironmentVariables(path).Replace("%ProgramData%",
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            StringComparison.OrdinalIgnoreCase);
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            !string.Equals(Path.GetExtension(path), ".log", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Logging:File:Path must be an absolute local .log file path.", nameof(path));
        path = Path.GetFullPath(path);
        backupPath = Path.ChangeExtension(path, ".save");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // The file stays open for the provider's lifetime; other processes may read but not write it.
        stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        var initialized = false;
        try
        {
            if (stream.Length > MaximumFileSize)
                Rotate();
            stream.Position = stream.Length;
            initialized = true;
        }
        finally
        {
            // Do not leak the file handle when initialization fails.
            if (!initialized)
                stream.Dispose();
        }
    }

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    /// <summary>Formats one entry and appends it to the file, rotating first when it would not fit.</summary>
    /// <param name="category">Logger category (usually the class name).</param>
    /// <param name="level">Severity.</param>
    /// <param name="eventId">Event ID; only the numeric ID is written.</param>
    /// <param name="message">Formatted message text.</param>
    /// <param name="exception">Optional exception whose full text is appended.</param>
    private void Write(string category, LogLevel level, EventId eventId, string message, Exception? exception)
    {
        var text = $"{DateTimeOffset.UtcNow:O} [{level}] {category}[{eventId.Id}] {message}{Environment.NewLine}";
        if (exception is not null)
            text += $"{exception}{Environment.NewLine}";
        var bytes = Encoding.UTF8.GetBytes(text);
        lock (sync)
        {
            // Hosts can finish shutdown logging after disposing their providers.
            if (disposed)
                return;
            if (stream.Length > 0 && stream.Length + bytes.Length > MaximumFileSize)
                Rotate();
            // An entry larger than the whole file is written in chunks across rotations.
            var remaining = bytes.AsSpan();
            while (!remaining.IsEmpty)
            {
                if (stream.Length == MaximumFileSize)
                    Rotate();
                var count = Math.Min(remaining.Length, MaximumFileSize - (int)stream.Length);
                // Keep oversized messages valid UTF-8 in both retained files.
                while (count < remaining.Length && (remaining[count] & 0xC0) == 0x80)
                    count--;
                stream.Write(remaining[..count]);
                remaining = remaining[count..];
                if (!remaining.IsEmpty)
                    Rotate();
            }
            stream.Flush();
        }
    }

    /// <summary>
    /// Copies the active file over the <c>.save</c> backup and empties the active file. Must be called under the lock
    /// (or during construction).
    /// </summary>
    private void Rotate()
    {
        stream.Flush();
        stream.Position = 0;
        try
        {
            using var backup = new FileStream(backupPath, FileMode.Create, FileAccess.Write, FileShare.Read);
            stream.CopyTo(backup);
            backup.Flush();
        }
        finally
        {
            // Restore the append position even when the backup failed, so no data is lost or overwritten.
            stream.Position = stream.Length;
        }
        stream.SetLength(0);
        stream.Position = 0;
    }

    /// <summary>Closes the file; later log calls (for example during host shutdown) are silently ignored.</summary>
    public void Dispose()
    {
        lock (sync)
        {
            if (disposed)
                return;
            stream.Dispose();
            disposed = true;
        }
    }

    /// <summary>Per-category logger that forwards Debug to Critical entries to the shared file.</summary>
    private sealed class FileLogger(RollingFileLoggerProvider provider, string category) : ILogger
    {
        /// <summary>Scopes are not written to the file, so none are tracked.</summary>
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        /// <summary>Enabled for Debug to Critical while the provider is alive.</summary>
        public bool IsEnabled(LogLevel logLevel) =>
            !provider.disposed && logLevel is >= LogLevel.Debug and <= LogLevel.Critical;

        /// <summary>Formats the message and writes it when the level is enabled.</summary>
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                provider.Write(category, logLevel, eventId, formatter(state, exception), exception);
        }
    }
}
