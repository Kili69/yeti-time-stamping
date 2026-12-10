using System.Net;
using Microsoft.Extensions.Options;

namespace Yeti.TimeStamping.Server;

/// <summary>
/// Per-client admission control and IP banning for the /tsa endpoint. Each client may have at most one request in
/// flight and must wait <see cref="TsaOptions.ClientRequestIntervalSeconds"/> after its previous request completed.
/// </summary>
/// <param name="options">TSA settings providing the request interval and the configured IP bans.</param>
/// <param name="timeProvider">Monotonic time source used to measure cooldowns (replaceable in tests).</param>
public sealed class ClientRequestProtection(IOptions<TsaOptions> options, TimeProvider timeProvider)
{
    /// <summary>Upper bound for the number of clients tracked at once; limits memory use under address flooding.</summary>
    private const int MaximumTrackedClients = 10000;
    /// <summary>Guards <see cref="clients"/> and the <see cref="ClientState"/> instances stored in it.</summary>
    private readonly object gate = new();
    /// <summary>Admission state per client key (see <see cref="ClientKey"/>).</summary>
    private readonly Dictionary<IPAddress, ClientState> clients = [];
    /// <summary>Parsed ban entries, read once from the configuration at construction.</summary>
    private readonly IpBan[] bans = options.Value.BannedIpAddressesOrRanges.Select(IpBan.Parse).ToArray();

    /// <summary>Determines whether an address matches a configured ban.</summary>
    /// <param name="address">The client address; IPv4-mapped IPv6 addresses are treated as IPv4.</param>
    /// <returns><see langword="true"/> if the address is covered by a banned address or network.</returns>
    public bool IsBanned(IPAddress address) => bans.Any(ban => ban.Contains(Normalize(address)));

    /// <summary>
    /// Tries to admit a request from a client. On success the client is marked active until
    /// <see cref="Complete"/> is called.
    /// </summary>
    /// <param name="address">The client address; IPv6 clients are tracked per /64.</param>
    /// <returns>
    /// An <see cref="Admission"/> that is allowed, or denied with the number of seconds to wait; if the table of
    /// tracked clients is full of active clients it is denied with <see cref="Admission.CapacityExhausted"/>.
    /// </returns>
    public Admission TryEnter(IPAddress address)
    {
        address = ClientKey(address);
        lock (gate)
        {
            if (!clients.TryGetValue(address, out var state))
            {
                if (clients.Count >= MaximumTrackedClients)
                {
                    // Prefer dropping idle clients whose cooldown has already expired.
                    foreach (var pair in clients.Where(pair => !pair.Value.Active && Remaining(pair.Value) <= 0).ToArray())
                        clients.Remove(pair.Key);
                    if (clients.Count >= MaximumTrackedClients)
                    {
                        // Evict the longest-completed cooldown so new clients are not locked out; only all-active tables are full. the longest-completed cooldown so new clients are not locked out; only all-active tables are full.
                        var oldest = clients.Where(pair => !pair.Value.Active)
                            .OrderBy(pair => pair.Value.CompletedAt).Select(pair => pair.Key).Cast<IPAddress?>().FirstOrDefault();
                        if (oldest is null)
                            return new Admission(false, true, options.Value.ClientRequestIntervalSeconds);
                        clients.Remove(oldest);
                    }
                }
                state = new ClientState();
                clients.Add(address, state);
            }
            var remaining = Remaining(state);
            // Deny while a request is in flight or the cooldown after the last completed request has not elapsed.
            if (state.Active || remaining > 0)
                return new Admission(false, false, state.Active
                    ? options.Value.ClientRequestIntervalSeconds : (int)Math.Ceiling(remaining));
            state.Active = true;
            return new Admission(true, false, 0);
        }
    }

    /// <summary>
    /// Marks the client's admitted request as finished and starts its cooldown.
    /// </summary>
    /// <param name="address">The same address that was admitted by <see cref="TryEnter"/>.</param>
    /// <exception cref="KeyNotFoundException">The client was never admitted; call only after a successful <see cref="TryEnter"/>.</exception>
    public void Complete(IPAddress address)
    {
        lock (gate)
        {
            var state = clients[ClientKey(address)];
            state.CompletedAt = timeProvider.GetTimestamp();
            state.HasCompleted = true;
            state.Active = false;
        }
    }

    /// <summary>Computes the cooldown left for a client, in seconds; zero or negative if none (or no request completed yet).</summary>
    /// <param name="state">The client's admission state.</param>
    private double Remaining(ClientState state) => state.HasCompleted
        ? options.Value.ClientRequestIntervalSeconds - timeProvider.GetElapsedTime(state.CompletedAt).TotalSeconds : 0;

    /// <summary>Converts IPv4-mapped IPv6 addresses to plain IPv4 so both forms compare equal.</summary>
    /// <param name="address">The address to normalize.</param>
    private static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    /// <summary>Derives the dictionary key under which a client is tracked.</summary>
    /// <param name="address">The client address.</param>
    /// <returns>The normalized IPv4 address, or the IPv6 address with its lower 64 bits cleared.</returns>
    // IPv6 clients usually control a whole /64, so the cooldown is tracked per /64 rather than per address.
    private static IPAddress ClientKey(IPAddress address)
    {
        address = Normalize(address);
        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6)
            return address;
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes);
    }

    /// <summary>The outcome of <see cref="TryEnter"/>.</summary>
    /// <param name="Allowed">Whether the request may proceed.</param>
    /// <param name="CapacityExhausted">
    /// Whether the request was denied because all tracked-client slots are held by active clients; the caller should
    /// answer with 503 rather than 429.
    /// </param>
    /// <param name="RetryAfterSeconds">Seconds the client should wait before retrying; zero when allowed.</param>
    public sealed record Admission(bool Allowed, bool CapacityExhausted, int RetryAfterSeconds);

    /// <summary>Mutable admission state of one tracked client; accessed only while holding the gate lock.</summary>
    private sealed class ClientState
    {
        /// <summary>Gets or sets a value indicating whether a request from this client is currently being processed.</summary>
        public bool Active { get; set; }
        /// <summary>Gets or sets a value indicating whether at least one request has completed (so <see cref="CompletedAt"/> is meaningful).</summary>
        public bool HasCompleted { get; set; }
        /// <summary>Gets or sets the <see cref="TimeProvider.GetTimestamp"/> value taken when the last request completed.</summary>
        public long CompletedAt { get; set; }
    }

    /// <summary>
    /// A configured IP ban: either a single address or a canonical CIDR network. IPv4-mapped IPv6 values are
    /// converted to IPv4.
    /// </summary>
    public sealed class IpBan
    {
        private readonly IPAddress? address;
        private readonly IPNetwork? network;

        private IpBan(IPAddress address) => this.address = Normalize(address);
        private IpBan(IPNetwork network) => this.network = network;

        /// <summary>Checks whether a configuration value is a valid ban entry.</summary>
        /// <param name="value">An IP address or a canonical CIDR network such as <c>192.0.2.0/24</c>.</param>
        /// <returns><see langword="true"/> if <see cref="Parse"/> would accept the value.</returns>
        public static bool IsValid(string value) => IPAddress.TryParse(value, out _) || TryNetwork(value, out _);

        /// <summary>Parses a ban entry.</summary>
        /// <param name="value">An IP address or a canonical CIDR network.</param>
        /// <returns>The parsed ban.</returns>
        /// <exception cref="InvalidOperationException">The value is neither an address nor a canonical CIDR network.</exception>
        public static IpBan Parse(string value)
        {
            if (IPAddress.TryParse(value, out var address))
                return new IpBan(address);
            if (TryNetwork(value, out var network))
            {
                // A mapped network such as ::ffff:192.0.2.0/120 is converted so it matches IPv4 clients.
                if (network.BaseAddress.IsIPv4MappedToIPv6 && network.PrefixLength >= 96)
                    network = new IPNetwork(network.BaseAddress.MapToIPv4(), network.PrefixLength - 96);
                return new IpBan(network);
            }
            throw new InvalidOperationException("An IP ban is not a valid address or canonical CIDR network.");
        }

        /// <summary>Determines whether a candidate address is covered by this ban.</summary>
        /// <param name="candidate">The address to test; callers should normalize IPv4-mapped IPv6 addresses first.</param>
        public bool Contains(IPAddress candidate) => address?.Equals(candidate) == true || network?.Contains(candidate) == true;

        /// <summary>Parses a CIDR network and requires it to be canonical.</summary>
        /// <param name="value">The text to parse; must contain a <c>/</c> prefix length.</param>
        /// <param name="network">The parsed network when the method returns <see langword="true"/>.</param>
        /// <returns><see langword="true"/> if the value is a CIDR network whose host bits are all zero.</returns>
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
                // Number of network bits in this byte; any set bit beyond them is a host bit, so the CIDR is not canonical.
                var prefixBits = Math.Clamp(network.PrefixLength - index * 8, 0, 8);
                if ((bytes[index] & (0xff >> prefixBits)) != 0)
                    return false;
            }
            return true;
        }
    }
}
