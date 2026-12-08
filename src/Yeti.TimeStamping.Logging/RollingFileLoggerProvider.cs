using System.Text;
using Microsoft.Extensions.Logging;

namespace Yeti.TimeStamping.Logging;

[ProviderAlias("File")]
public sealed class RollingFileLoggerProvider : ILoggerProvider
{
    public const int MaximumFileSize = 1_048_576;
    private readonly object sync = new();
    private readonly FileStream stream;
    private readonly string backupPath;
    private volatile bool disposed;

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
            if (!initialized)
                stream.Dispose();
        }
    }

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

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
            stream.Position = stream.Length;
        }
        stream.SetLength(0);
        stream.Position = 0;
    }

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

    private sealed class FileLogger(RollingFileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) =>
            !provider.disposed && logLevel is >= LogLevel.Debug and <= LogLevel.Critical;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                provider.Write(category, logLevel, eventId, formatter(state, exception), exception);
        }
    }
}
