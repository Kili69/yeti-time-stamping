using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.EventLog;

namespace Yeti.TimeStamping.Logging;

public static class ServiceLogging
{
    public static ILoggingBuilder AddYetiServiceLogging(this ILoggingBuilder logging,
        IConfiguration configuration, string serviceName, bool windowsService)
    {
        logging.Services.AddSingleton<ILoggerProvider>(_ => new RollingFileLoggerProvider(
            configuration["Logging:File:Path"] ?? DefaultPath(serviceName)));
        logging.AddFilter<RollingFileLoggerProvider>((_, level) => level is >= LogLevel.Debug and <= LogLevel.Critical);
        if (OperatingSystem.IsWindows())
        {
            logging.AddEventLog(settings =>
            {
                if (OperatingSystem.IsWindows())
                {
                    settings.LogName = "Application";
                    settings.SourceName = serviceName;
                }
            });
            logging.AddFilter<EventLogLoggerProvider>((_, level) =>
                windowsService && level is >= LogLevel.Information and <= LogLevel.Critical);
        }
        return logging;
    }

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
