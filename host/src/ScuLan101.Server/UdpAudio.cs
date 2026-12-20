using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using ScuLan101.Protocol;

namespace ScuLan101.Server;

/// <summary>
/// The UDP side of the enhanced audio link, on the same port number as the web page. Each
/// client sets its link up over TCP, which gives it a token, and the link ends with that TCP
/// connection. Packets count only with the right token and from the same computer.
/// </summary>
internal sealed class UdpAudio : BackgroundService
{
    private readonly ConcurrentDictionary<ulong, Link> _links = new();
    private readonly ILogger<UdpAudio> _logger;
    private readonly int _port;
    private Socket? _socket;

    public UdpAudio(ServerSettings settings, ILogger<UdpAudio> logger)
    {
        _port = settings.WebPort;
        _logger = logger;
    }

    /// <summary>The clock for packet timestamps, which wraps every 71 minutes.</summary>
    public static uint Microseconds => unchecked((uint)(Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 1_000_000)));

    /// <summary>Returns null if the port couldn't be opened.</summary>
    public Link? Open(IPAddress? client, PacketHandler? received)
    {
        if (_socket is null || client is null)
        {
            return null;
        }

        ulong token = BinaryPrimitives.ReadUInt64LittleEndian(RandomNumberGenerator.GetBytes(sizeof(ulong)));
        Link link = new(this, token, client, received);
        return _links.TryAdd(token, link) ? link : null;
    }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        Socket socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.Bind(new IPEndPoint(IPAddress.Any, _port));
            _socket = socket;
        }
        catch (SocketException ex)
        {
            _logger.LogWarning("UDP port {Port} could not be opened, so only the original audio link will work: {Message}",
                _port, ex.Message);
            socket.Dispose();
        }

        return base.StartAsync(cancellationToken);
    }

    public override void Dispose()
    {
        _socket?.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_socket is not Socket socket)
        {
            return;
        }

        byte[] data = new byte[2048];
        IPEndPoint any = new(IPAddress.Any, 0);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                SocketReceiveFromResult result = await socket.ReceiveFromAsync(data, SocketFlags.None, any, stoppingToken);
                Receive(data.AsSpan(0, result.ReceivedBytes), (IPEndPoint)result.RemoteEndPoint);
            }
            catch (SocketException ex)
            {
                _logger.LogDebug("UDP receive: {Message}", ex.Message);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private void Receive(ReadOnlySpan<byte> data, IPEndPoint from)
    {
        if (AudioPacket.TryRead(data, out AudioPacket packet) && _links.TryGetValue(packet.Token, out Link? link)
            && from.Address.Equals(link.Client))
        {
            link.Receive(packet, from);
        }
    }

    public delegate void PacketHandler(AudioPacket packet, uint nowMicroseconds);

    /// <summary>One client's link, in one direction. Disposing it ends it.</summary>
    internal sealed class Link : IDisposable
    {
        private readonly UdpAudio _owner;
        private readonly PacketHandler? _received;
        private long _heardAt = Stopwatch.GetTimestamp();
        private volatile IPEndPoint? _address;
        private volatile int _repeatMs = AudioPacket.ShortestRepeatMs;

        public Link(UdpAudio owner, ulong token, IPAddress client, PacketHandler? received)
        {
            _owner = owner;
            Token = token;
            Client = client;
            _received = received;
        }

        public ulong Token { get; }
        public IPAddress Client { get; }
        public int Port => _owner._port;

        /// <summary>How far behind the client wants each block's repeat. It can change at any time.</summary>
        public int RepeatMs => _repeatMs;

        /// <summary>How long since the client was last heard from, or since the link was opened.</summary>
        public TimeSpan Silence => Stopwatch.GetElapsedTime(Volatile.Read(ref _heardAt));

        /// <summary>What the client needs to know, sent over its TCP connection.</summary>
        public string Offer => $"udp {Port} {Token:x16}";

        public void Receive(AudioPacket packet, IPEndPoint from)
        {
            Volatile.Write(ref _heardAt, Stopwatch.GetTimestamp());
            if (!from.Equals(_address))
            {
                _address = from;
            }

            if (packet.WantedRepeatMs > 0)
            {
                _repeatMs = packet.WantedRepeatMs;
            }

            if (packet.Kind is PacketKind.Audio or PacketKind.Silence)
            {
                _received?.Invoke(packet, Microseconds);
            }
        }

        public async ValueTask SendAsync(ReadOnlyMemory<byte> packet, CancellationToken stop)
        {
            if (_address is not IPEndPoint address || _owner._socket is not Socket socket)
            {
                return;
            }

            try
            {
                await socket.SendToAsync(packet, SocketFlags.None, address, stop);
            }
            catch (SocketException ex)
            {
                // A pulled cable, perhaps. The link ends if the client stays silent.
                _owner._logger.LogDebug("UDP send: {Message}", ex.Message);
            }
        }

        public void Dispose()
        {
            _owner._links.TryRemove(Token, out _);
        }
    }
}
