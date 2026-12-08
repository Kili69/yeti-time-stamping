using System.Net;
using Microsoft.Extensions.Options;
using Yeti.TimeStamping.Server;

namespace Yeti.TimeStamping.Tests;

public sealed class ClientRequestProtectionTests
{
    [Theory]
    [InlineData(10)]
    [InlineData(30)]
    public void CooldownIsExactAndStartsAfterRequestCompletion(int seconds)
    {
        var time = new ManualTimeProvider();
        var protection = new ClientRequestProtection(
            Options.Create(new TsaOptions { ClientRequestIntervalSeconds = seconds }), time);
        var address = IPAddress.Parse("192.0.2.1");
        Assert.True(protection.TryEnter(address).Allowed);
        time.Advance(TimeSpan.FromSeconds(100));
        Assert.False(protection.TryEnter(address).Allowed);
        protection.Complete(address);
        time.Advance(TimeSpan.FromSeconds(seconds) - TimeSpan.FromMilliseconds(1));
        var blocked = protection.TryEnter(address);
        Assert.False(blocked.Allowed);
        Assert.Equal(1, blocked.RetryAfterSeconds);
        Assert.True(protection.TryEnter(IPAddress.Parse("192.0.2.2")).Allowed);
        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(protection.TryEnter(address.MapToIPv6()).Allowed);
    }

    [Theory]
    [InlineData("192.0.2.5", "192.0.2.5", true)]
    [InlineData("192.0.2.5", "192.0.2.6", false)]
    [InlineData("192.0.2.0/24", "::ffff:192.0.2.5", true)]
    [InlineData("192.0.2.0/24", "192.0.3.1", false)]
    [InlineData("2001:db8::/32", "2001:db8::1234", true)]
    [InlineData("2001:db8::/32", "2001:db9::1", false)]
    [InlineData("::1", "::1", true)]
    [InlineData("::ffff:192.0.2.0/120", "192.0.2.5", true)]
    public void AddressAndCidrBansHandleBothAddressFamilies(string ban, string client, bool blocked)
    {
        var protection = new ClientRequestProtection(
            Options.Create(new TsaOptions { BannedIpAddressesOrRanges = [ban] }), TimeProvider.System);
        Assert.Equal(blocked, protection.IsBanned(IPAddress.Parse(client)));
    }

    [Theory]
    [InlineData("not-an-ip")]
    [InlineData("192.0.2.0/33")]
    [InlineData("192.0.2.5/24")]
    public void InvalidBansAreRejectedInsteadOfSilentlyIgnored(string value)
    {
        Assert.False(ClientRequestProtection.IpBan.IsValid(value));
        Assert.Throws<InvalidOperationException>(() => ClientRequestProtection.IpBan.Parse(value));
    }

    [Fact]
    public void ClientStateCapacityIsBoundedAndExpiredEntriesCanBeReclaimed()
    {
        var time = new ManualTimeProvider();
        var protection = new ClientRequestProtection(Options.Create(new TsaOptions()), time);
        for (var index = 0; index < 10000; index++)
            Assert.True(protection.TryEnter(new IPAddress(new byte[] { 192, 0, (byte)(index >> 8), (byte)index })).Allowed);
        var extra = IPAddress.Parse("198.51.100.1");
        Assert.True(protection.TryEnter(extra).CapacityExhausted);
        protection.Complete(IPAddress.Parse("192.0.0.0"));
        time.Advance(TimeSpan.FromSeconds(10));
        Assert.True(protection.TryEnter(extra).Allowed);
    }

    [Fact]
    public void Ipv6ClientsShareTheirSlash64Cooldown()
    {
        var protection = new ClientRequestProtection(Options.Create(new TsaOptions()), new ManualTimeProvider());
        Assert.True(protection.TryEnter(IPAddress.Parse("2001:db8:1:2::1")).Allowed);
        Assert.False(protection.TryEnter(IPAddress.Parse("2001:db8:1:2:ffff::9")).Allowed);
        Assert.True(protection.TryEnter(IPAddress.Parse("2001:db8:1:3::1")).Allowed);
    }

    [Fact]
    public void FullTableEvictsTheOldestCooldownInsteadOfRejectingNewClients()
    {
        var time = new ManualTimeProvider();
        var protection = new ClientRequestProtection(Options.Create(new TsaOptions()), time);
        for (var index = 0; index < 10000; index++)
        {
            var address = new IPAddress(new byte[] { 192, 0, (byte)(index >> 8), (byte)index });
            Assert.True(protection.TryEnter(address).Allowed);
            protection.Complete(address);
            time.Advance(TimeSpan.FromMilliseconds(1));
        }
        Assert.True(protection.TryEnter(IPAddress.Parse("198.51.100.1")).Allowed);
        Assert.True(protection.TryEnter(IPAddress.Parse("192.0.0.0")).Allowed);
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private long timestamp;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => timestamp;
        public void Advance(TimeSpan duration) => timestamp += (long)duration.TotalMilliseconds;
    }
}
