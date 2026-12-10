using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Yeti.TimeStamping.ClockMonitor;
using Yeti.TimeStamping.Server;

namespace Yeti.TimeStamping.Tests;

public sealed class ClockMonitorTests
{
    [Theory]
    [InlineData("2026-12-06T12:00:00Z", 20, 50)]
    [InlineData("2026-12-06T12:00:00Z", -20, 50)]
    [InlineData("2036-02-07T06:28:17Z", 20, 50)]
    [InlineData("2026-12-06T12:00:00Z", 1.2, 147)]
    [InlineData("2026-12-06T12:00:00Z", 20, 500)]
    public void NtpMeasurementComputesHostOffsetAndHandlesEraRollover(string utc, double offset, double roundTrip)
    {
        var sentAt = DateTimeOffset.Parse(utc);
        var request = NtpProtocol.CreateRequest(sentAt);
        var remoteReceivedAt = sentAt.AddMilliseconds(roundTrip / 2 - offset);
        var response = Response(request, remoteReceivedAt, remoteReceivedAt);
        var measurement = NtpProtocol.ParseResponse(request, response, sentAt,
            sentAt.AddMilliseconds(roundTrip), TimeSpan.FromMilliseconds(roundTrip), new ClockMonitorOptions());
        Assert.InRange(measurement.OffsetMilliseconds, offset - 0.001, offset + 0.001);
        Assert.Equal(roundTrip, measurement.RoundTripMilliseconds);
        Assert.Equal(roundTrip / 2, measurement.RootDistanceMilliseconds);
        Assert.Equal(sentAt.AddMilliseconds(roundTrip), measurement.CheckedAtUtc);
    }

    [Theory]
    [InlineData("short")]
    [InlineData("extended")]
    [InlineData("client-mode")]
    [InlineData("old-version")]
    [InlineData("unsynchronized")]
    [InlineData("leap-second")]
    [InlineData("kiss-of-death")]
    [InlineData("invalid-stratum")]
    [InlineData("wrong-request")]
    [InlineData("missing-timestamp")]
    [InlineData("reversed-timestamps")]
    [InlineData("future-reference")]
    [InlineData("negative-root-delay")]
    [InlineData("excessive-dispersion")]
    public void InvalidNtpResponsesCannotAttestTheClock(string fault)
    {
        var sentAt = DateTimeOffset.Parse("2026-12-06T12:00:00Z");
        var request = NtpProtocol.CreateRequest(sentAt);
        var response = Response(request, sentAt.AddMilliseconds(10), sentAt.AddMilliseconds(10));
        switch (fault)
        {
            case "short": Array.Resize(ref response, 47); break;
            case "extended": Array.Resize(ref response, 52); break;
            case "client-mode": response[0] = 0x23; break;
            case "old-version": response[0] = 0x14; break;
            case "unsynchronized": response[0] = 0xE4; break;
            case "leap-second": response[0] = 0x64; break;
            case "kiss-of-death": response[1] = 0; break;
            case "invalid-stratum": response[1] = 16; break;
            case "wrong-request": response[24] ^= 1; break;
            case "missing-timestamp": response.AsSpan(32, 8).Clear(); break;
            case "reversed-timestamps": Timestamp(response.AsSpan(40), sentAt); break;
            case "future-reference": Timestamp(response.AsSpan(16), sentAt.AddSeconds(1)); break;
            case "negative-root-delay": BinaryPrimitives.WriteInt32BigEndian(response.AsSpan(4), -1); break;
            case "excessive-dispersion": BinaryPrimitives.WriteUInt32BigEndian(response.AsSpan(8), 65536); break;
        }
        Assert.Throws<ClockMeasurementException>(() => NtpProtocol.ParseResponse(request, response,
            sentAt, sentAt.AddMilliseconds(20), TimeSpan.FromMilliseconds(20), new ClockMonitorOptions()));
    }

    [Fact]
    public void ClockStepDuringMeasurementIsRejected()
    {
        var sentAt = DateTimeOffset.Parse("2026-12-06T12:00:00Z");
        var request = NtpProtocol.CreateRequest(sentAt);
        var response = Response(request, sentAt.AddMilliseconds(10), sentAt.AddMilliseconds(10));
        Assert.Throws<ClockMeasurementException>(() => NtpProtocol.ParseResponse(request, response,
            sentAt, sentAt.AddMilliseconds(100), TimeSpan.FromMilliseconds(20), new ClockMonitorOptions()));
    }

    [Theory]
    [InlineData(400, 100, 100, true)]
    [InlineData(-400, 100, 100, true)]
    [InlineData(400.001, 100, 100, false)]
    [InlineData(-400.001, 100, 100, false)]
    [InlineData(1.2, 147, 73.5, true)]
    [InlineData(0, 500, 250, true)]
    [InlineData(0, 0, 500, true)]
    [InlineData(0, 500.001, 250, false)]
    [InlineData(0, 0, 500.001, false)]
    [InlineData(double.NaN, 0, 0, false)]
    public void OffsetBudgetIncludesMeasurementUncertainty(double offset, double roundTrip,
        double rootDistance, bool accepted)
    {
        var measurement = new ClockMeasurement(DateTimeOffset.UtcNow, offset, roundTrip, rootDistance);
        if (accepted)
            NtpProtocol.ValidateMeasurement(measurement, new ClockMonitorOptions());
        else
            Assert.Throws<ClockMeasurementException>(() =>
                NtpProtocol.ValidateMeasurement(measurement, new ClockMonitorOptions()));
    }

    [Fact]
    public void RejectedMeasurementReportsValuesAndConfiguredLimitsIndependentlyOfCulture()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var measurement = new ClockMeasurement(DateTimeOffset.UtcNow, -700.25, 90.75, 80.125);
            var options = new ClockMonitorOptions
            {
                MaximumClockOffsetMilliseconds = 750.25,
                MaximumRoundTripMilliseconds = 90.5,
                MaximumRootDistanceMilliseconds = 80
            };

            var failure = Assert.Throws<ClockMeasurementException>(() =>
                NtpProtocol.ValidateMeasurement(measurement, options));

            Assert.Contains("Offset: -700.25 ms.", failure.Message);
            Assert.Contains("Round trip: 90.75 ms (maximum 90.5 ms).", failure.Message);
            Assert.Contains("Root distance: 80.125 ms (maximum 80 ms).", failure.Message);
            Assert.Contains("Absolute offset + root distance: 780.375 ms (maximum 750.25 ms).", failure.Message);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::ffff:127.0.0.1")]
    public async Task ProbeMeasuresAgainstConfiguredUdpEndpoint(string serverAddress)
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var options = Options.Create(new ClockMonitorOptions
        {
            NtpServer = serverAddress,
            NtpPort = ((IPEndPoint)server.Client.LocalEndPoint!).Port,
            MaximumRoundTripMilliseconds = 1000,
            MaximumRootDistanceMilliseconds = 1000
        });
        var reply = Task.Run(async () =>
        {
            var received = await server.ReceiveAsync(timeout.Token);
            var remoteReceivedAt = DateTimeOffset.UtcNow;
            var response = Response(received.Buffer, remoteReceivedAt, DateTimeOffset.UtcNow);
            await server.SendAsync(response, received.RemoteEndPoint, timeout.Token);
        }, timeout.Token);
        var probe = new NtpClockProbe(options, TimeProvider.System);
        var measurement = await probe.MeasureAsync(timeout.Token);
        await reply;
        Assert.InRange(Math.Abs(measurement.OffsetMilliseconds) + measurement.RootDistanceMilliseconds, 0, 500);
    }

    [Fact]
    public async Task MissingNtpReplyTimesOutRatherThanAttesting()
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var probe = new NtpClockProbe(Options.Create(new ClockMonitorOptions
        {
            NtpServer = "127.0.0.1",
            NtpPort = ((IPEndPoint)server.Client.LocalEndPoint!).Port,
            TimeoutSeconds = 1
        }), TimeProvider.System);
        await Assert.ThrowsAsync<TimeoutException>(() => probe.MeasureAsync(default));
    }

    [Fact]
    public async Task ProbePreservesCallerCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var probe = new NtpClockProbe(Options.Create(new ClockMonitorOptions { NtpServer = "127.0.0.1" }),
            TimeProvider.System);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probe.MeasureAsync(cancellation.Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SourceDiagnosticsSeparateProtocolValidityFromRuntimeLimits(bool nts)
    {
        var source = new ClockSourceOptions { Protocol = nts ? "nts" : "ntp", Server = "clock.example.test" };
        var settings = new ClockMonitorOptions
        {
            Sources = [source], MinimumSources = 1,
            AttestationPath = Path.Combine(Path.GetTempPath(), $"Yeti.Diagnostics.{Guid.NewGuid():N}.json")
        };
        var measurement = new ClockMeasurement(DateTimeOffset.UtcNow, 300, 1500, 750);
        var result = Assert.Single(await ClockSourceDiagnostics.CheckAsync(settings, default, (_, probeOptions) =>
        {
            NtpProtocol.ValidateMeasurement(measurement, probeOptions.Value);
            return new FixedProbe(measurement);
        }));

        Assert.Same(measurement, result.Measurement);
        Assert.False(result.WithinLimits);
        Assert.Contains("Round trip: 1500 ms (maximum 500 ms)", result.Error);
        Assert.Throws<ClockMeasurementException>(() => NtpProtocol.ValidateMeasurement(measurement, settings));
        Assert.False(File.Exists(settings.AttestationPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SourceDiagnosticsValidateUdpRepliesWithoutPublishingAttestations(bool malformed)
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var settings = new ClockMonitorOptions
        {
            NtpServer = "127.0.0.1",
            NtpPort = ((IPEndPoint)server.Client.LocalEndPoint!).Port,
            AttestationPath = Path.Combine(Path.GetTempPath(), $"Yeti.Diagnostics.{Guid.NewGuid():N}.json")
        };
        var now = DateTimeOffset.UtcNow;
        var reply = Task.Run(async () =>
        {
            var received = await server.ReceiveAsync(timeout.Token);
            var response = malformed ? new byte[48]
                : Response(received.Buffer, now.AddMilliseconds(750), now.AddMilliseconds(750));
            await server.SendAsync(response, received.RemoteEndPoint, timeout.Token);
        }, timeout.Token);
        var result = Assert.Single(await ClockSourceDiagnostics.CheckAsync(settings, timeout.Token,
            (source, probeOptions) => new NtpClockProbe(probeOptions,
                new DiagnosticTimeProvider(now), source)));
        await reply;

        Assert.Equal(malformed, result.Measurement is null);
        Assert.False(result.WithinLimits);
        Assert.NotEmpty(result.Error!);
        if (!malformed)
            Assert.Equal(1500, result.Measurement!.RoundTripMilliseconds);
        Assert.False(File.Exists(settings.AttestationPath));
    }

    [Fact]
    public async Task SourceDiagnosticsPreserveCallerCancellation()
    {
        var settings = new ClockMonitorOptions
        {
            NtpServer = "127.0.0.1",
            AttestationPath = Path.Combine(Path.GetTempPath(), $"Yeti.Diagnostics.{Guid.NewGuid():N}.json")
        };
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ClockSourceDiagnostics.CheckAsync(settings, cancellation.Token));
    }

    [Fact]
    public async Task SuccessfulCheckAtomicallyReplacesReadableAttestationAndMatchesServerSchema()
    {
        var directory = Directory.CreateTempSubdirectory("Yeti.TimeStamping.ClockMonitor.Tests.");
        var path = Path.Combine(directory.FullName, "clock-attestation.json");
        try
        {
            await File.WriteAllTextAsync(path, "previous");
            await using var previous = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete);
            var now = DateTimeOffset.UtcNow;
            var options = Options.Create(new ClockMonitorOptions { AttestationPath = path });
            using var worker = new ClockMonitorWorker(
                new FixedProbe(new ClockMeasurement(now, 12.5, 10, 5)), new AttestationWriter(options),
                options, TimeProvider.System, NullLogger<ClockMonitorWorker>.Instance);
            Assert.True(await worker.CheckOnceAsync(default));
            using var reader = new StreamReader(previous);
            Assert.Equal("previous", await reader.ReadToEndAsync());
            using var json = JsonDocument.Parse(await File.ReadAllTextAsync(path));
            Assert.Equal(4, json.RootElement.EnumerateObject().Count());
            Assert.Equal(now, json.RootElement.GetProperty("CheckedAtUtc").GetDateTimeOffset());
            Assert.Equal(12.5, json.RootElement.GetProperty("OffsetMilliseconds").GetDouble());
            var clock = new AttestedClock(Options.Create(new TsaOptions { ClockAttestationPath = path }),
                new FixedTimeProvider(now), NullLogger<AttestedClock>.Instance);
            Assert.Equal(now, await clock.GetUtcNowAsync(default));
            Assert.Single(directory.GetFiles());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(0, 10, 0)]
    [InlineData(100, 100, 0)]
    [InlineData(-100, 100, 0)]
    [InlineData(100.001, 10, 1)]
    [InlineData(-100.001, 10, 1)]
    [InlineData(1.2, 147, 1)]
    [InlineData(-100.001, 147, 2)]
    public async Task AcceptedMeasurementsWarnIndependentlyAboveOffsetAndRoundTripThresholds(
        double offset, double roundTrip, int warningCount)
    {
        var directory = Directory.CreateTempSubdirectory("Yeti.TimeStamping.ClockMonitor.Tests.");
        var path = Path.Combine(directory.FullName, "clock-attestation.json");
        try
        {
            var options = Options.Create(new ClockMonitorOptions { AttestationPath = path });
            var logger = new RecordingLogger<ClockMonitorWorker>();
            using var worker = new ClockMonitorWorker(
                new FixedProbe(new ClockMeasurement(DateTimeOffset.UtcNow, offset, roundTrip, 5)),
                new AttestationWriter(options), options, TimeProvider.System, logger);

            Assert.True(await worker.CheckOnceAsync(default));
            Assert.True(await worker.CheckOnceAsync(default));
            Assert.True(File.Exists(path));
            var warnings = logger.Entries.Where(entry => entry.Level == LogLevel.Warning).ToArray();
            Assert.Equal(warningCount, warnings.Length);
            if (Math.Abs(offset) > 100)
                Assert.Contains(warnings, entry => entry.Message.Contains("Clock offset", StringComparison.Ordinal));
            if (roundTrip > 100)
                Assert.Contains(warnings, entry => entry.Message.Contains("Clock round trip", StringComparison.Ordinal));
            Assert.All(logger.Entries, entry => Assert.NotEqual(0, entry.EventId.Id));
            Assert.Single(logger.Entries, entry => entry.Level == LogLevel.Information && entry.EventId.Id == 1003);
            Assert.DoesNotContain(logger.Entries, entry => entry.Level >= LogLevel.Error);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task MeasurementWarningsReportRecoveryAndCanRecurWithoutRepeatingUnchangedWarnings()
    {
        var directory = Directory.CreateTempSubdirectory("Yeti.TimeStamping.ClockMonitor.Tests.");
        try
        {
            var options = Options.Create(new ClockMonitorOptions
            {
                AttestationPath = Path.Combine(directory.FullName, "clock-attestation.json")
            });
            var probe = new SwitchableProbe(new ClockMeasurement(DateTimeOffset.UtcNow, -101, 147, 5));
            var logger = new RecordingLogger<ClockMonitorWorker>();
            using var worker = new ClockMonitorWorker(probe, new AttestationWriter(options),
                options, TimeProvider.System, logger);
            Assert.True(await worker.CheckOnceAsync(default));
            Assert.True(await worker.CheckOnceAsync(default));
            probe.Measurement = probe.Measurement with { OffsetMilliseconds = -100, RoundTripMilliseconds = 100 };
            Assert.True(await worker.CheckOnceAsync(default));
            Assert.True(await worker.CheckOnceAsync(default));
            probe.Measurement = probe.Measurement with { OffsetMilliseconds = 101, RoundTripMilliseconds = 101 };
            Assert.True(await worker.CheckOnceAsync(default));

            Assert.Equal(new[] { 1100, 1102, 1101, 1103, 1100, 1102 },
                logger.Entries.Where(entry => entry.EventId.Id is >= 1100 and <= 1103)
                    .Select(entry => entry.EventId.Id));
            Assert.Equal(4, logger.Entries.Count(entry => entry.Level == LogLevel.Warning));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task ClockFailuresOnlyEmitEventsOnTransitionsButAlwaysInvalidateTheAttestation()
    {
        var directory = Directory.CreateTempSubdirectory("Yeti.TimeStamping.ClockMonitor.Tests.");
        var path = Path.Combine(directory.FullName, "clock-attestation.json");
        try
        {
            var options = Options.Create(new ClockMonitorOptions { AttestationPath = path });
            var probe = new SwitchableProbe(new ClockMeasurement(DateTimeOffset.UtcNow, 0, 10, 5));
            var logger = new RecordingLogger<ClockMonitorWorker>();
            using var worker = new ClockMonitorWorker(probe, new AttestationWriter(options),
                options, TimeProvider.System, logger);
            Assert.True(await worker.CheckOnceAsync(default));
            Assert.True(await worker.CheckOnceAsync(default));
            probe.Failure = new TimeoutException("Test timeout.");
            Assert.False(await worker.CheckOnceAsync(default));
            Assert.False(File.Exists(path));
            await File.WriteAllTextAsync(path, "must also be removed on repeated failures");
            Assert.False(await worker.CheckOnceAsync(default));
            Assert.False(File.Exists(path));
            probe.Failure = null;
            Assert.True(await worker.CheckOnceAsync(default));
            Assert.True(await worker.CheckOnceAsync(default));
            probe.Failure = new ClockMeasurementException("Test invalid response.");
            Assert.False(await worker.CheckOnceAsync(default));
            Assert.False(File.Exists(path));

            Assert.Equal(2, logger.Entries.Count(entry => entry.Level == LogLevel.Information && entry.EventId.Id == 1003));
            Assert.Equal(2, logger.Entries.Count(entry => entry.Level == LogLevel.Error && entry.EventId.Id == 1200));
            var repeated = Assert.Single(logger.Entries, entry => entry.Level == LogLevel.Debug && entry.EventId.Id == 1200);
            Assert.IsType<TimeoutException>(repeated.Exception);
            Assert.All(logger.Entries, entry => Assert.NotEqual(0, entry.EventId.Id));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task SourceEventsOnlyReportFailuresAndRecoveryPerSource()
    {
        var measurement = new ClockMeasurement(DateTimeOffset.UtcNow, 0, 10, 5);
        var first = new SwitchableProbe(measurement);
        var second = new SwitchableProbe(measurement);
        var settings = Options.Create(new ClockMonitorOptions
        {
            Sources = [new() { Server = "first.example.test" }, new() { Server = "second.example.test" }],
            MinimumSources = 1
        });
        var logger = new RecordingLogger<MultiSourceClockProbe>();
        using var probe = new MultiSourceClockProbe(settings, TimeProvider.System, logger,
            source => source.Server == "first.example.test" ? first : second);
        await probe.MeasureAsync(default);
        await probe.MeasureAsync(default);
        Assert.DoesNotContain(logger.Entries, entry => entry.Level >= LogLevel.Information);
        first.Failure = new TimeoutException("First source unavailable.");
        await probe.MeasureAsync(default);
        await probe.MeasureAsync(default);
        first.Failure = null;
        second.Failure = new TimeoutException("Second source unavailable.");
        await probe.MeasureAsync(default);
        await probe.MeasureAsync(default);
        second.Failure = null;
        await probe.MeasureAsync(default);

        foreach (var server in new[] { "first.example.test", "second.example.test" })
        {
            Assert.Single(logger.Entries, entry => entry.Level == LogLevel.Warning && entry.EventId.Id == 1301 &&
                entry.Message.Contains(server, StringComparison.Ordinal));
            Assert.Single(logger.Entries, entry => entry.Level == LogLevel.Information && entry.EventId.Id == 1302 &&
                entry.Message.Contains(server, StringComparison.Ordinal));
            Assert.Single(logger.Entries, entry => entry.Level == LogLevel.Debug && entry.EventId.Id == 1301 &&
                entry.Message.Contains(server, StringComparison.Ordinal));
        }
        Assert.All(logger.Entries, entry => Assert.NotEqual(0, entry.EventId.Id));
    }

    [Theory]
    [InlineData(null, 60)]
    [InlineData(15, 15)]
    [InlineData(120, 120)]
    public async Task WorkerUsesTheDefaultOrExplicitAttestationInterval(int? configuredSeconds, int expectedSeconds)
    {
        var directory = Directory.CreateTempSubdirectory("Yeti.TimeStamping.ClockMonitor.Tests.");
        var settings = new ClockMonitorOptions
        {
            AttestationPath = Path.Combine(directory.FullName, "clock-attestation.json")
        };
        if (configuredSeconds is { } seconds)
            settings.IntervalSeconds = seconds;
        var options = Options.Create(settings);
        var timeProvider = new DelayRecordingTimeProvider();
        var logger = new RecordingLogger<ClockMonitorWorker>();
        using var worker = new ClockMonitorWorker(
            new FixedProbe(new ClockMeasurement(DateTimeOffset.UtcNow, 0, 0, 0)),
            new AttestationWriter(options), options, timeProvider, logger);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await worker.StartAsync(timeout.Token);
            var delay = await timeProvider.ScheduledDelay.Task.WaitAsync(timeout.Token);
            Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), delay);
            Assert.True(File.Exists(settings.AttestationPath));
            await worker.StopAsync(timeout.Token);
            Assert.Equal(new[] { 1000, 1003, 1001 },
                logger.Entries.Where(entry => entry.Level >= LogLevel.Information).Select(entry => entry.EventId.Id));
        }
        finally
        {
            await worker.StopAsync(default);
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(5, true)]
    [InlineData(15, true)]
    [InlineData(60, true)]
    [InlineData(120, true)]
    [InlineData(1800, true)]
    [InlineData(1801, false)]
    public void ConfigurableIntervalsAllowTheNewDefaultAndPreserveExplicitShorterValues(int seconds, bool valid)
    {
        Assert.Equal(valid, ClockMonitorOptions.IsValid(new ClockMonitorOptions
        {
            NtpServer = "clock.example.test",
            AttestationPath = Path.Combine(Path.GetTempPath(), "clock-attestation.json"),
            IntervalSeconds = seconds
        }));
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("invalid-response")]
    [InlineData("unreachable")]
    [InlineData("excessive-offset")]
    public async Task FailedCheckRemovesPreviousAttestation(string fault)
    {
        var directory = Directory.CreateTempSubdirectory("Yeti.TimeStamping.ClockMonitor.Tests.");
        var path = Path.Combine(directory.FullName, "clock-attestation.json");
        try
        {
            await File.WriteAllTextAsync(path, "previous");
            var options = Options.Create(new ClockMonitorOptions { AttestationPath = path });
            INtpClockProbe probe = fault switch
            {
                "timeout" => new FailedProbe(new TimeoutException()),
                "invalid-response" => new FailedProbe(new ClockMeasurementException("Invalid packet.")),
                "unreachable" => new FailedProbe(new SocketException((int)SocketError.HostUnreachable)),
                _ => new FixedProbe(new ClockMeasurement(DateTimeOffset.UtcNow, 501, 0, 0))
            };
            using var worker = new ClockMonitorWorker(probe, new AttestationWriter(options),
                options, TimeProvider.System, NullLogger<ClockMonitorWorker>.Instance);
            Assert.False(await worker.CheckOnceAsync(default));
            Assert.False(File.Exists(path));
            Assert.Empty(directory.GetFiles());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task CancelledWriteDoesNotPublishOrLeaveTemporaryFiles()
    {
        var directory = Directory.CreateTempSubdirectory("Yeti.TimeStamping.ClockMonitor.Tests.");
        var path = Path.Combine(directory.FullName, "clock-attestation.json");
        try
        {
            await File.WriteAllTextAsync(path, "previous");
            var writer = new AttestationWriter(Options.Create(new ClockMonitorOptions { AttestationPath = path }));
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writer.WriteAsync(
                new ClockMeasurement(DateTimeOffset.UtcNow, 0, 0, 0), cancellation.Token));
            Assert.Equal("previous", await File.ReadAllTextAsync(path));
            Assert.Single(directory.GetFiles());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task WorkerOwnsOutputExclusivelyAndInvalidatesItOnShutdown()
    {
        var directory = Directory.CreateTempSubdirectory("Yeti.TimeStamping.ClockMonitor.Tests.");
        var path = Path.Combine(directory.FullName, "clock-attestation.json");
        var options = Options.Create(new ClockMonitorOptions { AttestationPath = path });
        using var worker = new ClockMonitorWorker(
            new FixedProbe(new ClockMeasurement(DateTimeOffset.UtcNow, 0, 0, 0)),
            new AttestationWriter(options), options, TimeProvider.System,
            NullLogger<ClockMonitorWorker>.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await worker.StartAsync(timeout.Token);
            while (!File.Exists(path))
                await Task.Delay(10, timeout.Token);
            Assert.Throws<IOException>(() => new AttestationWriter(options).AcquireOwnership());
            await worker.StopAsync(timeout.Token);
            Assert.False(File.Exists(path));
            using var ownership = new AttestationWriter(options).AcquireOwnership();
        }
        finally
        {
            await worker.StopAsync(default);
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("https://ntp.example.test")]
    [InlineData(" ntp.example.test")]
    public void MissingOrInvalidTimeSourcePreventsMonitorStartup(string host)
    {
        Assert.False(ClockMonitorOptions.IsValid(new ClockMonitorOptions
        {
            NtpServer = host,
            AttestationPath = Path.Combine(Path.GetTempPath(), "clock-attestation.json")
        }));
    }

    private static byte[] Response(byte[] request, DateTimeOffset receivedAt, DateTimeOffset sentAt)
    {
        var response = new byte[48];
        response[0] = 0x24;
        response[1] = 1;
        Timestamp(response.AsSpan(16), receivedAt.AddSeconds(-1));
        request.AsSpan(40, 8).CopyTo(response.AsSpan(24));
        Timestamp(response.AsSpan(32), receivedAt);
        Timestamp(response.AsSpan(40), sentAt);
        return response;
    }

    private static void Timestamp(Span<byte> destination, DateTimeOffset time)
    {
        var ticks = (time - new DateTimeOffset(1900, 1, 1, 0, 0, 0, TimeSpan.Zero)).Ticks;
        BinaryPrimitives.WriteUInt32BigEndian(destination, unchecked((uint)(ticks / TimeSpan.TicksPerSecond)));
        BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(4),
            (uint)((ulong)(ticks % TimeSpan.TicksPerSecond) * (1UL << 32) / TimeSpan.TicksPerSecond));
    }

    private sealed class FixedProbe(ClockMeasurement measurement) : INtpClockProbe
    {
        public Task<ClockMeasurement> MeasureAsync(CancellationToken cancellationToken) => Task.FromResult(measurement);
    }

    private sealed class SwitchableProbe(ClockMeasurement measurement) : INtpClockProbe
    {
        public ClockMeasurement Measurement { get; set; } = measurement;
        public Exception? Failure { get; set; }
        public Task<ClockMeasurement> MeasureAsync(CancellationToken cancellationToken) =>
            Failure is { } failure ? Task.FromException<ClockMeasurement>(failure) : Task.FromResult(Measurement);
    }

    private sealed class DelayRecordingTimeProvider : TimeProvider
    {
        public TaskCompletionSource<TimeSpan> ScheduledDelay { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ScheduledDelay.TrySetResult(dueTime);
            return base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, period);
        }
    }

    private sealed class FailedProbe(Exception exception) : INtpClockProbe
    {
        public Task<ClockMeasurement> MeasureAsync(CancellationToken cancellationToken) =>
            Task.FromException<ClockMeasurement>(exception);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class DiagnosticTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private int readings;
        private long timestamp;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Interlocked.Add(ref timestamp, 1500);
        public override DateTimeOffset GetUtcNow() =>
            now.AddMilliseconds(Interlocked.Increment(ref readings) == 1 ? 0 : 1500);
    }
}
