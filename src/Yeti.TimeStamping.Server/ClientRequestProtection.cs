using System.Net;
using Microsoft.Extensions.Options;

namespace Yeti.TimeStamping.Server;

public sealed class ClientRequestProtection(IOptions<TsaOptions> options, TimeProvider timeProvider)
{
    private const int MaximumTrackedClients = 10000;
    private readonly object gate = new();
    private readonly Dictionary<IPAddress, ClientState> clients = [];
    private readonly IpBan[] bans = options.Value.BannedIpAddressesOrRanges.Select(IpBan.Parse).ToArray();

    public bool IsBanned(IPAddress address) => bans.Any(ban => ban.Contains(Normalize(address)));

    public Admission TryEnter(IPAddress address)
    {
        address = Normalize(address);
        lock (gate)
        {
            if (!clients.TryGetValue(address, out var state))
            {
                if (clients.Count >= MaximumTrackedClients)
                {
                    foreach (var pair in clients.Where(pair => !pair.Value.Active && Remaining(pair.Value) <= 0).ToArray())
                        clients.Remove(pair.Key);
                    if (clients.Count >= MaximumTrackedClients)
                        return new Admission(false, true, options.Value.ClientRequestIntervalSeconds);
                }
                state = new ClientState();
                clients.Add(address, state);
            }
            var remaining = Remaining(state);
            if (state.Active || remaining > 0)
                return new Admission(false, false, state.Active
                    ? options.Value.ClientRequestIntervalSeconds : (int)Math.Ceiling(remaining));
            state.Active = true;
            return new Admission(true, false, 0);
        }
    }

    public void Complete(IPAddress address)
    {
        lock (gate)
        {
            var state = clients[Normalize(address)];
            state.CompletedAt = timeProvider.GetTimestamp();
            state.HasCompleted = true;
            state.Active = false;
        }
    }

    private double Remaining(ClientState state) => state.HasCompleted
        ? options.Value.ClientRequestIntervalSeconds - timeProvider.GetElapsedTime(state.CompletedAt).TotalSeconds : 0;

    private static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    public sealed record Admission(bool Allowed, bool CapacityExhausted, int RetryAfterSeconds);

    private sealed class ClientState
    {
        public bool Active { get; set; }
        public bool HasCompleted { get; set; }
        public long CompletedAt { get; set; }
    }

    public sealed class IpBan
    {
        private readonly IPAddress? address;
        private readonly IPNetwork? network;

        private IpBan(IPAddress address) => this.address = Normalize(address);
        private IpBan(IPNetwork network) => this.network = network;

        public static bool IsValid(string value) => IPAddress.TryParse(value, out _) || TryNetwork(value, out _);

        public static IpBan Parse(string value)
        {
            if (IPAddress.TryParse(value, out var address))
                return new IpBan(address);
            if (TryNetwork(value, out var network))
            {
                if (network.BaseAddress.IsIPv4MappedToIPv6 && network.PrefixLength >= 96)
                    network = new IPNetwork(network.BaseAddress.MapToIPv4(), network.PrefixLength - 96);
                return new IpBan(network);
            }
            throw new InvalidOperationException("An IP ban is not a valid address or canonical CIDR network.");
        }

        public bool Contains(IPAddress candidate) => address?.Equals(candidate) == true || network?.Contains(candidate) == true;

        private static bool TryNetwork(string value, out IPNetwork network)
        {
            if (!IPNetwork.TryParse(value, out network))
                return false;
            var separator = value.IndexOf('/');
            if (separator < 0 || !IPAddress.TryParse(value[..separator], out var baseAddress))
                return false;
            var bytes = baseAddress.GetAddressBytes();
            for (var index = 0; index < bytes.Length; index++)
            {
                var prefixBits = Math.Clamp(network.PrefixLength - index * 8, 0, 8);
                if ((bytes[index] & (0xff >> prefixBits)) != 0)
                    return false;
            }
            return true;
        }
    }
}
