using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Yeti.TimeStamping.Logging;

namespace Yeti.TimeStamping.ClockMonitor;

/// <summary>
/// Entry point of the clock monitor Windows service; with <c>--check-sources</c> it runs a one-off source diagnostic instead.
/// </summary>
internal static class Program
{
    /// <summary>
    /// Starts the service, or, when the only argument is <c>--check-sources</c>, queries every configured source once and
    /// prints the results as JSON.
    /// </summary>
    /// <param name="args">Command-line arguments; <c>--check-sources</c> selects the diagnostic mode.</param>
    /// <returns>0 on success (the diagnostic mode also returns 0 when individual sources fail; see the printed results).</returns>
    /// <exception cref="InvalidOperationException">The <c>ClockMonitor</c> configuration section is missing in diagnostic mode.</exception>
    /// <remarks>
    /// The configuration comes solely from the JSON file resolved by <c>ServiceConfiguration.ResolvePath</c>; the default
    /// configuration sources (environment variables, command line) are cleared. If the monitor loop faulted, the
    /// exception is rethrown so the process fails visibly.
    /// </remarks>
    public static async Task<int> Main(string[] args)
    {
        var checkSources = args is ["--check-sources"];
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = checkSources ? [] : args,
            ContentRootPath = AppContext.BaseDirectory
        });
        builder.Configuration.Sources.Clear();
        builder.Configuration.SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile(ServiceConfiguration.ResolvePath("ClockMonitor", AppContext.BaseDirectory,
                AppContext.BaseDirectory, WindowsServiceHelpers.IsWindowsService()),
                optional: false, reloadOnChange: false);
        if (checkSources)
        {
            var settings = builder.Configuration.GetSection(ClockMonitorOptions.Section).Get<ClockMonitorOptions>()
                ?? throw new InvalidOperationException("Missing ClockMonitor configuration.");
            var results = await ClockSourceDiagnostics.CheckAsync(settings, CancellationToken.None);
            Console.WriteLine(JsonSerializer.Serialize(results));
            return 0;
        }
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
            // No Sources configured: legacy single-server mode; otherwise form a quorum over all sources.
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
        // BackgroundService faults do not necessarily surface from RunAsync; propagate the worker's failure.
        if (worker.ExecuteTask is { IsFaulted: true } failedTask)
            await failedTask;
        return 0;
    }
}
