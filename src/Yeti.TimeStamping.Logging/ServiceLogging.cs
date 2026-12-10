using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Configuration;
using Microsoft.Extensions.Logging.EventLog;

namespace Yeti.TimeStamping.Logging;

/// <summary>
/// Registers the logging setup shared by the server and the clock-monitor service.
/// </summary>
public static class ServiceLogging
{
    /// <summary>
    /// Adds the rolling diagnostic file log (Debug and higher) and, on Windows, the compact Windows Event Log provider.
    /// </summary>
    /// <param name="logging">The logging builder to extend.</param>
    /// <param name="configuration">
    /// Application configuration; <c>Logging:File:Path</c> overrides the default log file location.
    /// </param>
    /// <param name="serviceName">
    /// <c>Yeti.TimeStamping.Server</c> or <c>Yeti.TimeStamping.ClockMonitor</c>; also used as the Event Log source name.
    /// </param>
    /// <param name="windowsService">
    /// <c>true</c> when running as a Windows service. Console runs never write Windows events.
    /// </param>
    /// <returns>The same builder for chaining.</returns>
    /// <remarks>
    /// Windows events are limited to Information and above, and routine framework chatter is suppressed: messages from
    /// <c>Microsoft.*</c> and <c>System.*</c> categories reach the Event Log only as warnings or errors.
    /// </remarks>
    public static ILoggingBuilder AddYetiServiceLogging(this ILoggingBuilder logging,
        IConfiguration configuration, string serviceName, bool windowsService)
    {
        logging.Services.AddSingleton<ILoggerProvider>(_ => new RollingFileLoggerProvider(
            configuration["Logging:File:Path"] ?? DefaultPath(serviceName)));
        logging.AddFilter<RollingFileLoggerProvider>((_, level) => level is >= LogLevel.Debug and <= LogLevel.Critical);
        if (OperatingSystem.IsWindows())
        {
            // Swap the framework's Event Log provider for the compact one; both would otherwise write duplicate entries.
            foreach (var provider in logging.Services.Where(service =>
                service.ServiceType == typeof(ILoggerProvider) &&
                service.ImplementationType == typeof(EventLogLoggerProvider)).ToArray())
                logging.Services.Remove(provider);
            logging.Services.TryAddEnumerable(
                ServiceDescriptor.Singleton<ILoggerProvider, CompactEventLogLoggerProvider>());
            LoggerProviderOptions.RegisterProviderOptions<EventLogSettings, CompactEventLogLoggerProvider>(logging.Services);
            logging.Services.Configure<EventLogSettings>(settings =>
            {
                if (OperatingSystem.IsWindows())
                {
                    settings.LogName = "Application";
                    settings.SourceName = serviceName;
                }
            });
            logging.AddFilter<CompactEventLogLoggerProvider>((category, level) =>
                windowsService && level is >= LogLevel.Information and <= LogLevel.Critical &&
                (level >= LogLevel.Warning ||
                    (category?.StartsWith("Microsoft.", StringComparison.Ordinal) != true &&
                        category?.StartsWith("System.", StringComparison.Ordinal) != true)));
        }
        return logging;
    }

    /// <summary>Default log file path under <c>%ProgramData%\yeti-time-stamping\Logs</c> for the given service.</summary>
    /// <exception cref="ArgumentException">The service name is not one of the two known services.</exception>
    private static string DefaultPath(string serviceName) => serviceName switch
    {
        "Yeti.TimeStamping.Server" => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "yeti-time-stamping", "Logs", "Server", "server.log"),
        "Yeti.TimeStamping.ClockMonitor" => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "yeti-time-stamping", "Logs", "ClockMonitor", "clock-monitor.log"),
        _ => throw new ArgumentException("Unknown service name.", nameof(serviceName))
    };
}
