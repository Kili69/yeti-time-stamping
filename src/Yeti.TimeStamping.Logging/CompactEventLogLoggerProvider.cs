using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.EventLog;
using Microsoft.Extensions.Options;

namespace Yeti.TimeStamping.Logging;

[SupportedOSPlatform("windows")]
[ProviderAlias("EventLog")]
internal sealed class CompactEventLogLoggerProvider : ILoggerProvider
{
    private const int MaximumMessageLength = 31839;
    private readonly EventLogSettings settings;
    private readonly Action<string, string, EventLogEntryType, int> writeEntry;
    private volatile bool disposed;

    public CompactEventLogLoggerProvider(IOptions<EventLogSettings> options)
        : this(options.Value, EventLog.WriteEntry)
    {
    }

    internal CompactEventLogLoggerProvider(EventLogSettings settings,
        Action<string, string, EventLogEntryType, int> writeEntry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.SourceName);
        this.settings = settings;
        this.writeEntry = writeEntry;
    }

    public ILogger CreateLogger(string categoryName) => new EventLogger(this, categoryName);
    public void Dispose() => disposed = true;

    private sealed class EventLogger(CompactEventLogLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) =>
            !provider.disposed && logLevel is >= LogLevel.Information and <= LogLevel.Critical &&
            (provider.settings.Filter?.Invoke(category, logLevel) ?? true);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
                return;
            var message = formatter(state, exception);
            if (exception is not null)
                message += $"{Environment.NewLine}{exception}";
            var entryType = logLevel switch
            {
                LogLevel.Warning => EventLogEntryType.Warning,
                LogLevel.Error or LogLevel.Critical => EventLogEntryType.Error,
                _ => EventLogEntryType.Information
            };
            for (var offset = 0; offset < message.Length;)
            {
                var length = Math.Min(MaximumMessageLength, message.Length - offset);
                if (offset + length < message.Length && char.IsHighSurrogate(message[offset + length - 1]) &&
                    char.IsLowSurrogate(message[offset + length]))
                    length--;
                provider.writeEntry(provider.settings.SourceName!, message.Substring(offset, length), entryType, eventId.Id);
                offset += length;
            }
        }
    }
}
