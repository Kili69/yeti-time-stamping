using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Yeti.TimeStamping.ClockMonitor;

namespace Yeti.TimeStamping.Tests;

public sealed class ClockQuorumTests
{
    [Fact]
    public void MixedSourcesAndLegacySingleNtpAreValid()
    {
        var settings = Settings();
        Assert.True(ClockMonitorOptions.IsValid(settings));
        settings.Sources = [];
        settings.NtpServer = "legacy.example.test";
        Assert.True(ClockMonitorOptions.IsValid(settings));
        settings.NtpServer = "";
        settings.Sources = [Source("secure.example.test", true)];
        settings.MinimumSources = 1;
        Assert.True(ClockMonitorOptions.IsValid(settings));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void DefaultQuorumAcceptsTwoConsistentSourcesRegardlessOfProtocol(bool firstNts, bool secondNts)
    {
        var settings = Settings();
        settings.Sources = [Source("first.example.test", firstNts), Source("second.example.test", secondNts)];
        Assert.True(ClockMonitorOptions.IsValid(settings));
        var results = new[] { Result(settings.Sources[0].Server, firstNts, 10, 5),
            Result(settings.Sources[1].Server, secondNts, 12, 5) };
        var measurement = MultiSourceClockProbe.SelectQuorum(results, settings);
        Assert.Equal(11, measurement.OffsetMilliseconds);
        Assert.Equal(4, measurement.RootDistanceMilliseconds);
        Assert.Throws<ClockMeasurementException>(() => MultiSourceClockProbe.SelectQuorum(results[..1], settings));
    }

    [Fact]
    public async Task QuorumReportsPerSourceOffsetsAndAttestationPublishesThem()
    {
        var settings = Settings();
        settings.Sources = [Source("a.example.test", false), Source("b.example.test", true), Source("c.example.test", false),
            Source("down.example.test", false)];
        settings.MinimumSources = 2;
        var results = new[] { Result("a.example.test", false, 10, 5), Result("b.example.test", true, 12, 5),
            Result("c.example.test", false, 300, 5) };
        var measurement = MultiSourceClockProbe.SelectQuorum(results, settings);
        Assert.Equal([true, true, false], measurement.Sources!.Select(source => source.InQuorum));
        Assert.Equal(300, measurement.Sources![2].OffsetMilliseconds);

        var directory = Directory.CreateTempSubdirectory("Yeti.Sources.Attestation.");
        try
        {
            settings.AttestationPath = Path.Combine(directory.FullName, "clock-attestation.json");
            await new AttestationWriter(Options.Create(settings)).WriteAsync(measurement, default);
            using var json = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(settings.AttestationPath));
            var sources = json.RootElement.GetProperty("Sources").EnumerateArray().ToArray();
            Assert.Equal(4, sources.Length);
            Assert.Equal(10, sources[0].GetProperty("OffsetMilliseconds").GetDouble());
            Assert.True(sources[1].GetProperty("InQuorum").GetBoolean());
            Assert.False(sources[2].GetProperty("InQuorum").GetBoolean());
            Assert.Equal(System.Text.Json.JsonValueKind.Null, sources[3].GetProperty("OffsetMilliseconds").ValueKind);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void NtpAndNtsOnTheSameHostCountAsSeparateQuorumSources()
    {
        var settings = Settings();
        settings.Sources = [Source("same.example.test", false), Source("SAME.EXAMPLE.TEST.", true)];
        Assert.True(ClockMonitorOptions.IsValid(settings));
        var results = new[] { Result(settings.Sources[0].Server, false, 10, 5),
            Result(settings.Sources[1].Server, true, 12, 5) };
        var measurement = MultiSourceClockProbe.SelectQuorum(results, settings);
        Assert.Equal(11, measurement.OffsetMilliseconds);
        Assert.Equal(4, measurement.RootDistanceMilliseconds);
        Assert.Throws<ClockMeasurementException>(() => MultiSourceClockProbe.SelectQuorum(results[..1], settings));
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("too-few")]
    [InlineData("too-few-nts")]
    [InlineData("negative-nts")]
    [InlineData("zero")]
    [InlineData("protocol")]
    [InlineData("port")]
    [InlineData("host")]
    public void ImpossibleOrInvalidSourceConfigurationsPreventStartup(string fault)
    {
        var settings = Settings();
        switch (fault)
        {
            case "duplicate":
                settings.Sources[1].Protocol = "NTP";
                settings.Sources[1].Server = "NTP.EXAMPLE.TEST.";
                break;
            case "too-few": settings.MinimumSources = 3; break;
            case "too-few-nts": settings.MinimumNtsSources = 2; break;
            case "negative-nts": settings.MinimumNtsSources = -1; break;
            case "zero": settings.MinimumSources = 0; break;
            case "protocol": settings.Sources[0].Protocol = "https"; break;
            case "port": settings.Sources[1].Port = 0; break;
            case "host": settings.Sources[1].Server = "https://nts.example.test"; break;
        }
        Assert.False(ClockMonitorOptions.IsValid(settings));
    }

    [Fact]
    public void QuorumUsesOverlappingUncertaintyAndIgnoresOutliers()
    {
        var settings = Settings();
        var results = new[] { Result("ntp", false, 10, 5), Result("nts", true, 12, 5), Result("outlier", true, 200, 1) };
        var measurement = MultiSourceClockProbe.SelectQuorum(results, settings);
        Assert.Equal(11, measurement.OffsetMilliseconds);
        Assert.Equal(4, measurement.RootDistanceMilliseconds);
    }

    [Fact]
    public void QuorumIncludesRegionsWhereAnEarlierIntervalHasEnded()
    {
        var results = new[] { Result("broad", true, 50, 50), Result("early", false, 60, 10), Result("late", false, 70, 10) };
        var measurement = MultiSourceClockProbe.SelectQuorum(results, Settings());
        Assert.Equal(65, measurement.OffsetMilliseconds);
        Assert.Equal(15, measurement.RootDistanceMilliseconds);
    }

    [Theory]
    [InlineData("disagreement")]
    [InlineData("missing-nts")]
    [InlineData("insufficient")]
    [InlineData("ambiguous")]
    public void MissingOrConflictingQuorumsCannotAttest(string fault)
    {
        SourceMeasurement[] results = fault switch
        {
            "disagreement" => [Result("ntp", false, -100, 5), Result("nts", true, 100, 5)],
            "missing-nts" => [Result("ntp1", false, 0, 5), Result("ntp2", false, 0, 5)],
            "insufficient" => [Result("nts", true, 0, 5)],
            _ => [Result("ntp1", false, -100, 5), Result("nts1", true, -100, 5),
                Result("ntp2", false, 100, 5), Result("nts2", true, 100, 5)]
        };
        var settings = Settings();
        if (fault == "missing-nts") settings.MinimumNtsSources = 1;
        Assert.Throws<ClockMeasurementException>(() => MultiSourceClockProbe.SelectQuorum(results, settings));
    }

    [Fact]
    public async Task SourcesRunInParallelAndAnUnavailableNtsSourceDoesNotBlockTheDefaultQuorum()
    {
        var settings = Settings();
        settings.Sources = [Source("ntp", false), Source("backup-ntp", false), Source("offline", true)];
        var allStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = 0;
        using var probe = new MultiSourceClockProbe(Options.Create(settings), TimeProvider.System,
            NullLogger<MultiSourceClockProbe>.Instance, source => new DelegateProbe(async token =>
            {
                if (Interlocked.Increment(ref started) == 3) allStarted.SetResult();
                await release.Task.WaitAsync(token);
                if (source.Server == "offline") throw new TimeoutException("Unavailable test source.");
                return new ClockMeasurement(DateTimeOffset.UtcNow, 0, 1, 5);
            }));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var check = probe.MeasureAsync(timeout.Token);
        try
        {
            await allStarted.Task.WaitAsync(timeout.Token);
            release.SetResult();
            var measurement = await check;
            Assert.Equal(0, measurement.OffsetMilliseconds);
            Assert.Equal(5, measurement.RootDistanceMilliseconds);
        }
        finally
        {
            release.TrySetResult();
            await check;
        }
    }

    [Fact]
    public async Task LosingTheNtsQuorumInvalidatesAnExistingAttestation()
    {
        var directory = Directory.CreateTempSubdirectory("Yeti.TimeStamping.Quorum.Tests.");
        var settings = Settings();
        settings.MinimumNtsSources = 1;
        settings.AttestationPath = Path.Combine(directory.FullName, "clock-attestation.json");
        var options = Options.Create(settings);
        using var probe = new MultiSourceClockProbe(options, TimeProvider.System,
            NullLogger<MultiSourceClockProbe>.Instance, source => new DelegateProbe(_ =>
                source.IsNts ? Task.FromException<ClockMeasurement>(new TimeoutException())
                    : Task.FromResult(new ClockMeasurement(DateTimeOffset.UtcNow, 0, 1, 5))));
        using var worker = new ClockMonitorWorker(probe, new AttestationWriter(options), options, TimeProvider.System,
            NullLogger<ClockMonitorWorker>.Instance);
        try
        {
            await File.WriteAllTextAsync(settings.AttestationPath, "previous");
            Assert.False(await worker.CheckOnceAsync(default));
            Assert.False(File.Exists(settings.AttestationPath));
        }
        finally { directory.Delete(recursive: true); }
    }

    private static ClockMonitorOptions Settings() => new()
    {
        AttestationPath = Path.Combine(Path.GetTempPath(), "clock-attestation.json"),
        Sources = [Source("ntp.example.test", false), Source("nts.example.test", true)]
    };

    private static ClockSourceOptions Source(string server, bool nts) => new() { Server = server, Protocol = nts ? "nts" : "ntp" };
    private static SourceMeasurement Result(string server, bool nts, double offset, double uncertainty) =>
        new(Source(server, nts), new ClockMeasurement(DateTimeOffset.UtcNow, offset, 1, uncertainty));

    private sealed class DelegateProbe(Func<CancellationToken, Task<ClockMeasurement>> measure) : INtpClockProbe
    {
        public Task<ClockMeasurement> MeasureAsync(CancellationToken cancellationToken) => measure(cancellationToken);
    }
}
