using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.EventLog;
using Microsoft.Extensions.Options;

namespace Yeti.TimeStamping.Logging;

/// <summary>
/// Windows Event Log provider that writes only compact messages: Information through Critical, with the
/// event ID, source and severity carried as event metadata instead of being repeated in the message text.
/// </summary>
/// <remarks>
/// It replaces the framework's <c>EventLogLoggerProvider</c> (see <see cref="ServiceLogging"/>) because that
/// provider repeats category and scopes in the message text. Messages longer than the Event Log limit are
/// split into several entries.
/// </remarks>
[SupportedOSPlatform("windows")]
[ProviderAlias("EventLog")]
internal sealed class CompactEventLogLoggerProvider : ILoggerProvider
{
    /// <summary>Maximum characters per Event Log entry; Windows rejects longer messages (limit is 31,839 characters).</summary>
    private const int MaximumMessageLength = 31839;
    private readonly EventLogSettings settings;
    private readonly Action<string, string, EventLogEntryType, int> writeEntry;
    private volatile bool disposed;

    /// <summary>Creates the provider for production use, writing through <see cref="EventLog.WriteEntry(string, string, EventLogEntryType, int)"/>.</summary>
    /// <param name="options">Event log settings (source name, log name and category filter).</param>
    public CompactEventLogLoggerProvider(IOptions<EventLogSettings> options)
        : this(options.Value, EventLog.WriteEntry)
    {
    }

    /// <summary>Creates the provider with an injectable writer so tests can capture entries without the Event Log.</summary>
    /// <param name="settings">Event log settings; <c>SourceName</c> is required.</param>
    /// <param name="writeEntry">Writer receiving source, message, entry type and event ID.</param>
    /// <exception cref="ArgumentException"><c>SourceName</c> is null, empty or whitespace.</exception>
    internal CompactEventLogLoggerProvider(EventLogSettings settings,
        Action<string, string, EventLogEntryType, int> writeEntry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.SourceName);
        this.settings = settings;
        this.writeEntry = writeEntry;
    }

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName) => new EventLogger(this, categoryName);

    /// <summary>Marks the provider as disposed; loggers created earlier then stop writing (hosts may log during shutdown).</summary>
    public void Dispose() => disposed = true;

    /// <summary>Per-category logger that maps log levels to Event Log entry types and writes the entries.</summary>
    private sealed class EventLogger(CompactEventLogLoggerProvider provider, string category) : ILogger
    {
        /// <summary>Scopes are not written to the Event Log, so none are tracked.</summary>
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        /// <summary>Enabled for Information to Critical while the provider is alive and the configured filter accepts the category.</summary>
        public bool IsEnabled(LogLevel logLevel) =>
            !provider.disposed && logLevel is >= LogLevel.Information and <= LogLevel.Critical &&
            (provider.settings.Filter?.Invoke(category, logLevel) ?? true);

        /// <summary>
        /// Formats the message (with the exception text appended) and writes it as one or more Event Log entries.
        /// </summary>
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
            // Split over-long messages into consecutive entries, never cutting a UTF-16 surrogate pair in half.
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
