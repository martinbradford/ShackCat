using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace ScuLan101.Server;

/// <summary>What a computer may do. Anyone may still see the status page and stop a transmission.</summary>
internal enum AccessLevel
{
    Full,
    ReceiveOnly,
    Blocked,
}

/// <summary>
/// The connections to this server, grouped by computer, and what each computer may do.
/// Levels are kept by address until the server restarts. Clients don't sign in yet; when
/// they do, a level should come from the user's account instead.
/// </summary>
internal sealed class ClientList
{
    private static readonly TimeSpan _nameLimit = TimeSpan.FromSeconds(3);

    private readonly ConcurrentDictionary<Guid, Connection> _connections = new();
    private readonly ConcurrentDictionary<IPAddress, AccessLevel> _levels = new();
    private readonly ConcurrentDictionary<IPAddress, string> _names = new();

    /// <summary>Records a connection until it is disposed. Returns null if the computer is blocked.</summary>
    public Connection? Open(IPAddress? from, string purpose, CancellationToken stop)
    {
        IPAddress address = Normalise(from);
        Connection connection = new(this, address, purpose, stop);
        _connections[connection.Id] = connection;

        // Listed first, then checked, so that a block in between can't miss it.
        if (LevelOf(address) == AccessLevel.Blocked)
        {
            connection.Dispose();
            return null;
        }

        if (_names.TryAdd(address, ""))
        {
            _ = FindNameAsync(address);
        }

        return connection;
    }

    public AccessLevel LevelOf(IPAddress? address)
    {
        return _levels.GetValueOrDefault(Normalise(address), AccessLevel.Full);
    }

    /// <summary>Sets what a computer may do, and ends the connections it may no longer have.</summary>
    public void SetLevel(IPAddress address, AccessLevel level)
    {
        address = Normalise(address);
        _levels[address] = level;
        foreach (Connection connection in _connections.Values)
        {
            if (connection.Address.Equals(address) && (level == AccessLevel.Blocked
                || (level == AccessLevel.ReceiveOnly && connection.Purpose == Connection.TransmitAudio)))
            {
                connection.End();
            }
        }
    }

    /// <summary>The computer's name on the network, or its address.</summary>
    public string NameOf(IPAddress? address)
    {
        address = Normalise(address);
        return IPAddress.IsLoopback(address) ? "This Pi"
            : _names.TryGetValue(address, out string? name) && name.Length > 0 ? name
            : address.ToString();
    }

    public object[] Describe(IPAddress? viewer)
    {
        Connection[] connections = [.. _connections.Values];
        IEnumerable<IPAddress> limited = _levels.Where(pair => pair.Value != AccessLevel.Full).Select(pair => pair.Key);
        return [.. connections.Select(connection => connection.Address).Concat(limited).Distinct()
            .OrderBy(address => address.ToString(), StringComparer.Ordinal)
            .Select(address => new
            {
                address = address.ToString(),
                name = NameOf(address),
                level = LevelOf(address).ToString(),
                you = address.Equals(Normalise(viewer)),
                connections = connections.Where(connection => connection.Address.Equals(address))
                    .OrderBy(connection => connection.Since)
                    .Select(connection => new { purpose = connection.Purpose, since = connection.Since }),
            })];
    }

    private static IPAddress Normalise(IPAddress? address)
    {
        return address is null ? IPAddress.None
            : address.IsIPv4MappedToIPv6 ? address.MapToIPv4()
            : address;
    }

    private async Task FindNameAsync(IPAddress address)
    {
        try
        {
            using CancellationTokenSource limit = new(_nameLimit);
            IPHostEntry entry = await Dns.GetHostEntryAsync(address.ToString(), limit.Token);
            string name = entry.HostName.Split('.')[0];

            // Without a name, the answer is the address itself.
            if (!IPAddress.TryParse(entry.HostName, out _) && name.Length > 0)
            {
                _names[address] = name;
                return;
            }
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ArgumentException)
        {
            // Try again at its next connection.
        }

        _names.TryRemove(address, out _);
    }

    internal sealed class Connection : IDisposable
    {
        public const string Listening = "Receive audio";
        public const string TransmitAudio = "Transmit audio";
        public const string Spectrum = "Spectrum";
        public const string Cat = "Radio control (Hamlib)";
        public const string RawCat = "Radio control (Yaesu CAT)";

        private readonly ClientList _owner;
        private readonly CancellationTokenSource _stop;

        public Connection(ClientList owner, IPAddress address, string purpose, CancellationToken stop)
        {
            _owner = owner;
            _stop = CancellationTokenSource.CreateLinkedTokenSource(stop);
            Stopping = _stop.Token;
            Address = address;
            Purpose = purpose;
        }

        public Guid Id { get; } = Guid.NewGuid();
        public IPAddress Address { get; }
        public string Purpose { get; }
        public DateTimeOffset Since { get; } = DateTimeOffset.Now;

        /// <summary>Cancelled when the connection must end.</summary>
        public CancellationToken Stopping { get; }

        public void End()
        {
            try
            {
                _stop.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // It ended by itself at the same moment.
            }
        }

        public void Dispose()
        {
            _owner._connections.TryRemove(Id, out _);
            _stop.Dispose();
        }
    }
}
