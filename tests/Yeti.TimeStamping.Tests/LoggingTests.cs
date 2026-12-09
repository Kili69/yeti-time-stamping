using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.EventLog;
using Yeti.TimeStamping.Logging;

namespace Yeti.TimeStamping.Tests;

public sealed class LoggingTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"Yeti.Logging.Tests.{Guid.NewGuid():N}");
    private string LogPath => Path.Combine(directory, "service.log");
    private string BackupPath => Path.ChangeExtension(LogPath, ".save");

    [Fact]
    public void FileReceivesDebugAndHigherDespiteGlobalCategoryAndLegacyFilters()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Logging:LogLevel:Default"] = "Critical",
            ["Logging:LogLevel:Microsoft.AspNetCore"] = "Error",
            ["Logging:File:LogLevel:Default"] = "Warning",
            ["Logging:File:Path"] = LogPath
        }).Build();
        using var factory = LoggerFactory.Create(logging =>
        {
            logging.AddConfiguration(configuration.GetSection("Logging"));
            logging.AddYetiServiceLogging(configuration, "Yeti.TimeStamping.Server", windowsService: false);
        });
        var logger = factory.CreateLogger("Microsoft.AspNetCore.Test");
        foreach (var level in Enum.GetValues<LogLevel>())
            logger.Log(level, "message-{Level}", level);
        logger.LogError(new InvalidOperationException("test failure"), "with exception");
        var text = Encoding.UTF8.GetString(ReadShared(LogPath));
        Assert.DoesNotContain("message-Trace", text);
        Assert.DoesNotContain("message-None", text);
        foreach (var level in new[] { "Debug", "Information", "Warning", "Error", "Critical" })
            Assert.Contains($"message-{level}", text);
        Assert.Contains("System.InvalidOperationException: test failure", text);
    }

    [Theory]
    [InlineData(true, "Yeti.TimeStamping.ClockMonitor", "test")]
    [InlineData(false, "Yeti.TimeStamping.ClockMonitor", "test")]
    [InlineData(true, "Yeti.TimeStamping.ClockMonitor", "Microsoft.Hosting.Lifetime")]
    [InlineData(false, "Yeti.TimeStamping.ClockMonitor", "Microsoft.Hosting.Lifetime")]
    [InlineData(true, "Yeti.TimeStamping.Server", "Microsoft.Hosting.Lifetime")]
    [InlineData(true, "Yeti.TimeStamping.Server", "Microsoft.AspNetCore.Hosting.Diagnostics")]
    [InlineData(true, "Yeti.TimeStamping.Server", "System.Net.Http.HttpClient")]
    [InlineData(true, "Yeti.TimeStamping.Server", "Program")]
    public void ApplicationLogReceivesServiceEventsWithoutDuplicateMonitorLifetimeInformation(
        bool windowsService, string serviceName, string category)
    {
        if (OperatingSystem.IsWindows())
            AssertApplicationLogLevels(windowsService, serviceName, category);
    }

    [SupportedOSPlatform("windows")]
    private void AssertApplicationLogLevels(bool windowsService, string serviceName, string category)
    {
        var observed = new List<LogLevel>();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Logging:LogLevel:Default"] = "Critical",
            ["Logging:EventLog:LogLevel:Default"] = "Warning",
            ["Logging:File:Path"] = LogPath
        }).Build();
        using var factory = LoggerFactory.Create(logging =>
        {
            logging.AddConfiguration(configuration.GetSection("Logging"));
            logging.AddEventLog();
            logging.AddYetiServiceLogging(configuration, serviceName, windowsService);
            Assert.DoesNotContain(logging.Services, service =>
                service.ServiceType == typeof(ILoggerProvider) &&
                service.ImplementationType == typeof(EventLogLoggerProvider));
            logging.Services.Configure<EventLogSettings>(settings =>
            {
                Assert.Equal("Application", settings.LogName);
                Assert.Equal(serviceName, settings.SourceName);
                settings.Filter = (_, level) =>
                {
                    observed.Add(level);
                    return false;
                };
            });
        });
        var logger = factory.CreateLogger(category);
        foreach (var level in Enum.GetValues<LogLevel>())
            logger.Log(level, "message-{Level}", level);
        var expected = new List<LogLevel>();
        if (windowsService)
        {
            if (!category.StartsWith("Microsoft.", StringComparison.Ordinal) &&
                !category.StartsWith("System.", StringComparison.Ordinal))
                expected.Add(LogLevel.Information);
            expected.AddRange([LogLevel.Warning, LogLevel.Error, LogLevel.Critical]);
        }
        Assert.Equal(expected, observed);
        Assert.Contains("message-Information", Encoding.UTF8.GetString(ReadShared(LogPath)));
    }

    [Fact]
    public void ApplicationLogUsesOnlyTheMessageAndExceptionWhilePreservingEventMetadata()
    {
        if (OperatingSystem.IsWindows())
            AssertCompactApplicationLog();
    }

    [SupportedOSPlatform("windows")]
    private static void AssertCompactApplicationLog()
    {
        var entries = new List<(string Source, string Message, EventLogEntryType Type, int Id)>();
        using var provider = new CompactEventLogLoggerProvider(
            new EventLogSettings { SourceName = "Yeti.TimeStamping.Server" },
            (source, message, type, id) => entries.Add((source, message, type, id)));
        var logger = provider.CreateLogger("Program");
        using var scope = logger.BeginScope("RequestPath: /tsa; TraceId: test-trace");
        logger.LogInformation(new EventId(2100), "Timestamp response issued. TSA time (UTC): {Time}", "2026-12-09T16:50:47.005Z");
        var issued = Assert.Single(entries);
        Assert.Equal("Yeti.TimeStamping.Server", issued.Source);
        Assert.Equal(2100, issued.Id);
        Assert.Equal(EventLogEntryType.Information, issued.Type);
        Assert.Equal("Timestamp response issued. TSA time (UTC): 2026-12-09T16:50:47.005Z", issued.Message);
        var exception = new InvalidOperationException("test failure");
        logger.LogError(new EventId(2205), exception, "Timestamp signing failed.");
        Assert.Equal(2205, entries[1].Id);
        Assert.Equal(EventLogEntryType.Error, entries[1].Type);
        Assert.Equal($"Timestamp signing failed.{Environment.NewLine}{exception}", entries[1].Message);
    }

    [Fact]
    public void ApplicationLogSplitsOversizedUnicodeWithoutLosingCharactersOrEventMetadata()
    {
        if (OperatingSystem.IsWindows())
            AssertOversizedApplicationLog();
    }

    [SupportedOSPlatform("windows")]
    private static void AssertOversizedApplicationLog()
    {
        var parts = new List<string>();
        using var provider = new CompactEventLogLoggerProvider(
            new EventLogSettings { SourceName = "Yeti.TimeStamping.Server" },
            (_, message, type, id) =>
            {
                Assert.Equal(EventLogEntryType.Warning, type);
                Assert.Equal(2204, id);
                Assert.InRange(message.Length, 1, 31839);
                Assert.False(char.IsHighSurrogate(message[^1]));
                parts.Add(message);
            });
        var text = new string('x', 31838) + char.ConvertFromUtf32(0x1F9CA) + new string('y', 31840);
        provider.CreateLogger("test").LogWarning(new EventId(2204), "{Message}", text);
        Assert.Equal(3, parts.Count);
        Assert.Equal(text, string.Concat(parts));
    }

    [Fact]
    public void ApplicationLogWriteFailuresPropagate()
    {
        if (OperatingSystem.IsWindows())
            AssertApplicationLogWriteFailure();
    }

    [SupportedOSPlatform("windows")]
    private static void AssertApplicationLogWriteFailure()
    {
        using var provider = new CompactEventLogLoggerProvider(
            new EventLogSettings { SourceName = "Yeti.TimeStamping.Server" },
            (_, _, _, _) => throw new IOException("event log unavailable"));
        Assert.Throws<IOException>(() => provider.CreateLogger("test").LogError("failure"));
    }

    [Theory]
    [InlineData(1_048_575)]
    [InlineData(1_048_576)]
    public void RotationCopiesExistingBytesAndReplacesOnlyOneBackup(int initialSize)
    {
        Directory.CreateDirectory(directory);
        var original = Enumerable.Repeat((byte)'x', initialSize).ToArray();
        File.WriteAllBytes(LogPath, original);
        File.WriteAllText(BackupPath, "obsolete backup");
        using var provider = new RollingFileLoggerProvider(LogPath);
        provider.CreateLogger("test").LogDebug("new entry");
        Assert.Equal(original, File.ReadAllBytes(BackupPath));
        Assert.InRange(new FileInfo(LogPath).Length, 1, 1_048_576);
        Assert.Contains("new entry", Encoding.UTF8.GetString(ReadShared(LogPath)));
        Assert.Equal(2, Directory.GetFiles(directory).Length);
    }

    [Fact]
    public void OversizedUnicodeEntryIsSplitWithoutExceedingByteLimitOrBreakingUtf8()
    {
        var message = string.Concat(Enumerable.Repeat(char.ConvertFromUtf32(0x1F9CA), 300_000));
        using var provider = new RollingFileLoggerProvider(LogPath);
        provider.CreateLogger("test").LogDebug("{Message}", message);
        var utf8 = new UTF8Encoding(false, true);
        var backup = File.ReadAllBytes(BackupPath);
        var current = ReadShared(LogPath);
        Assert.InRange(backup.Length, 1, 1_048_576);
        Assert.InRange(current.Length, 1, 1_048_576);
        Assert.EndsWith(message + Environment.NewLine, utf8.GetString(backup) + utf8.GetString(current));
    }

    [Fact]
    public void ExactlyFullFileRotatesOnlyWhenTheNextEntryArrives()
    {
        int entrySize;
        using (var probe = new RollingFileLoggerProvider(LogPath))
        {
            probe.CreateLogger("test").LogDebug("entry");
            entrySize = ReadShared(LogPath).Length;
        }
        File.WriteAllBytes(LogPath, new byte[1_048_576 - entrySize]);
        using var provider = new RollingFileLoggerProvider(LogPath);
        var logger = provider.CreateLogger("test");
        logger.LogDebug("entry");
        Assert.Equal(1_048_576, new FileInfo(LogPath).Length);
        Assert.False(File.Exists(BackupPath));
        logger.LogDebug("next entry");
        Assert.Equal(1_048_576, new FileInfo(BackupPath).Length);
        Assert.InRange(new FileInfo(LogPath).Length, 1, 1_048_576);
    }

    [Fact]
    public void PreviouslyOversizedFileIsArchivedBeforeAnyNewWrites()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(LogPath, new byte[1_048_577]);
        using var provider = new RollingFileLoggerProvider(LogPath);
        Assert.Equal(0, new FileInfo(LogPath).Length);
        Assert.Equal(1_048_577, new FileInfo(BackupPath).Length);
    }

    [Fact]
    public void ConcurrentEntriesAreCompleteAndImmediatelyReadable()
    {
        using var provider = new RollingFileLoggerProvider(LogPath);
        var logger = provider.CreateLogger("test");
        Parallel.For(0, 1000, index => logger.LogDebug("entry-{Index:D4}-end", index));
        var lines = Encoding.UTF8.GetString(ReadShared(LogPath)).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(1000, lines.Length);
        for (var index = 0; index < 1000; index++)
            Assert.Single(lines, line => line.EndsWith($"entry-{index:D4}-end", StringComparison.Ordinal));
    }

    [Fact]
    public void RotationFailureDoesNotTruncateCurrentLogAndIsNotSwallowed()
    {
        Directory.CreateDirectory(directory);
        var original = Enumerable.Repeat((byte)'x', 1_048_576).ToArray();
        File.WriteAllBytes(LogPath, original);
        Directory.CreateDirectory(BackupPath);
        using var provider = new RollingFileLoggerProvider(LogPath);
        Assert.Throws<UnauthorizedAccessException>(() => provider.CreateLogger("test").LogError("cannot rotate"));
        Assert.Equal(original, ReadShared(LogPath));
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative.log")]
    [InlineData("relative.txt")]
    public void InvalidPathsFailExplicitly(string path) =>
        Assert.ThrowsAny<ArgumentException>(() => new RollingFileLoggerProvider(path));

    [Fact]
    public void UnusablePathFailsAndWindowsRejectsDuplicateWriters()
    {
        Directory.CreateDirectory(directory);
        var blocked = Path.Combine(directory, "blocked");
        File.WriteAllText(blocked, "not a directory");
        Assert.Throws<IOException>(() => new RollingFileLoggerProvider(Path.Combine(blocked, "service.log")));
        using var provider = new RollingFileLoggerProvider(LogPath);
        if (OperatingSystem.IsWindows())
            Assert.Throws<IOException>(() => new RollingFileLoggerProvider(LogPath));
    }

    [Fact]
    public void LateHostShutdownMessagesDoNotAccessADisposedFile()
    {
        var provider = new RollingFileLoggerProvider(LogPath);
        var logger = provider.CreateLogger("test");
        logger.LogInformation("before shutdown");
        provider.Dispose();
        logger.LogDebug("host stopped");
        Assert.False(logger.IsEnabled(LogLevel.Information));
        Assert.DoesNotContain("host stopped", File.ReadAllText(LogPath));
    }

    private static byte[] ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var contents = new MemoryStream();
        stream.CopyTo(contents);
        return contents.ToArray();
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }
}
