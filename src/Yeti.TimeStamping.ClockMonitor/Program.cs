using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Yeti.TimeStamping.Logging;

namespace Yeti.TimeStamping.ClockMonitor;

internal static class Program
{
    public static async Task Main(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory
        });
        builder.Configuration.Sources.Clear();
        builder.Configuration.SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: false, reloadOnChange: false);
        builder.Services.AddWindowsService(options => options.ServiceName = "Yeti.TimeStamping.ClockMonitor");
        builder.Logging.AddYetiServiceLogging(builder.Configuration, "Yeti.TimeStamping.ClockMonitor",
            WindowsServiceHelpers.IsWindowsService());
        builder.Services.AddOptions<ClockMonitorOptions>().BindConfiguration(ClockMonitorOptions.Section)
            .Validate(ClockMonitorOptions.IsValid,
                "Configure trusted NTP/NTS sources, a feasible quorum, an absolute local attestation path and valid monitoring thresholds.")
            .ValidateOnStart();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<INtpClockProbe>(provider =>
        {
            var options = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<ClockMonitorOptions>>();
            var timeProvider = provider.GetRequiredService<TimeProvider>();
            return options.Value.Sources.Length == 0
                ? new NtpClockProbe(options, timeProvider)
                : new MultiSourceClockProbe(options, timeProvider,
                    provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<MultiSourceClockProbe>>());
        });
        builder.Services.AddSingleton<AttestationWriter>();
        builder.Services.AddSingleton<ClockMonitorWorker>();
        builder.Services.AddHostedService(provider => provider.GetRequiredService<ClockMonitorWorker>());
        using var host = builder.Build();
        var worker = host.Services.GetRequiredService<ClockMonitorWorker>();
        await host.RunAsync();
        if (worker.ExecuteTask is { IsFaulted: true } failedTask)
            await failedTask;
    }
}
