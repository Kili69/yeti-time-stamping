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
    [InlineData(true)]
    [InlineData(false)]
    public void ApplicationLogReceivesInformationAndHigherOnlyInWindowsServices(bool windowsService)
    {
        if (OperatingSystem.IsWindows())
            AssertApplicationLogLevels(windowsService);
    }

    [SupportedOSPlatform("windows")]
    private void AssertApplicationLogLevels(bool windowsService)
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
            logging.AddYetiServiceLogging(configuration, "Yeti.TimeStamping.ClockMonitor", windowsService);
            logging.Services.Configure<EventLogSettings>(settings =>
            {
                Assert.Equal("Application", settings.LogName);
                Assert.Equal("Yeti.TimeStamping.ClockMonitor", settings.SourceName);
                settings.Filter = (_, level) =>
                {
                    observed.Add(level);
                    return false;
                };
            });
        });
        var logger = factory.CreateLogger("test");
        foreach (var level in Enum.GetValues<LogLevel>())
            logger.Log(level, "message-{Level}", level);
        Assert.Equal(windowsService
            ? [LogLevel.Information, LogLevel.Warning, LogLevel.Error, LogLevel.Critical]
            : Array.Empty<LogLevel>(), observed);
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
