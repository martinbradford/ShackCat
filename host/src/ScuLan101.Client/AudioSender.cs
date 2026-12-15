using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using ScuLan101.Protocol;

namespace ScuLan101.Client;

/// <summary>
/// Sends transmit audio to the Pi. The Pi decides whether any of it reaches the radio, and
/// drops the radio back to receive if this stream stops. Some virtual cables deliver nothing
/// until a program plays into them, so silence fills in: otherwise the Pi would refuse to
/// transmit for want of audio, and the program would wait for the transmitter before playing.
/// </summary>
internal sealed class AudioSender
{
    private const int HeaderBytes = 4;

    // 5 ms of 48 kHz, 16-bit stereo, the same as the receive audio.
    private const int AudioBytes = 240 * 4;

    private static readonly TimeSpan _sendLimit = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan _blockLength = TimeSpan.FromMilliseconds(5);
    private static readonly TimeSpan _idleAfter = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan _idleStep = TimeSpan.FromMilliseconds(20);

    private readonly Uri _address;
    private readonly AudioLink _link;
    private readonly AudioFormat _format;
    private readonly PacketChannels _channels;

    // Late transmit audio is useless, so at most half a second waits for the network.
    private readonly Channel<byte[]> _blocks = Channel.CreateBounded<byte[]>(
        new BoundedChannelOptions(100) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true });

    private byte[] _block = new byte[HeaderBytes + AudioBytes];
    private int _filled;
    private int _peak;
    private uint _sequence;
    private volatile string _state = "Connecting";

    public AudioSender(string server, int bufferMs, bool automatic, AudioLink link, AudioFormat format)
    {
        _link = link;
        _format = format;

        // One channel halves the traffic. Programs such as WSJT-X play the same on both.
        _channels = link == AudioLink.Tcp && format == AudioFormat.Full ? PacketChannels.Both : PacketChannels.Mixed;
        _address = new Uri($"ws://{server}/transmit-audio?bufferMs={bufferMs}&automatic={automatic}&channels={_channels}&format={format}{(link == AudioLink.Udp ? "&link=udp" : "")}");
    }

    public string State => _state;
    public TrafficMeter Traffic { get; } = new();

    /// <summary>The loudest sample heard since the last call, from 0 to 1.</summary>
    public double TakePeak()
    {
        return Interlocked.Exchange(ref _peak, 0) / 32768.0;
    }

    /// <summary>Takes 48 kHz, 16-bit stereo audio in pieces of any size, from one thread.</summary>
    public void Write(ReadOnlySpan<byte> audio)
    {
        int peak = Volatile.Read(ref _peak);
        foreach (short sample in MemoryMarshal.Cast<byte, short>(audio))
        {
            peak = Math.Max(peak, Math.Abs((int)sample));
        }

        Volatile.Write(ref _peak, peak);
        while (audio.Length > 0)
        {
            int count = Math.Min(audio.Length, AudioBytes - _filled);
            audio[..count].CopyTo(_block.AsSpan(HeaderBytes + _filled));
            audio = audio[count..];
            _filled += count;
            if (_filled == AudioBytes)
            {
                _blocks.Writer.TryWrite(_block);
                _block = new byte[HeaderBytes + AudioBytes];
                _filled = 0;
            }
        }
    }

    public async Task RunAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            using ClientWebSocket socket = new();
            socket.Options.Proxy = null;
            socket.Options.AddSubProtocol(AudioFormats.SubProtocol);
            socket.Options.CollectHttpResponseDetails = true;
            try
            {
                await SendUntilErrorAsync(socket, stop).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is WebSocketException or SocketException or IOException or OperationCanceledException or InvalidDataException)
            {
                _state = socket.HttpStatusCode switch
                {
                    HttpStatusCode.Locked => "Transmit is locked on the Pi",
                    HttpStatusCode.Forbidden => "The Pi's dashboard has set this computer to receive only",
                    HttpStatusCode.Conflict => "Another computer is sending transmit audio",
                    _ => ex is OperationCanceledException ? "The Pi isn't accepting audio, retrying" : $"{ex.Message} Retrying",
                };
            }

            await Task.Delay(1000, stop).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        _state = "Off";
    }

    private async Task SendUntilErrorAsync(ClientWebSocket socket, CancellationToken stop)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(_sendLimit);
        await socket.ConnectAsync(_address, timeout.Token).ConfigureAwait(false);
        PacketLink.CheckVersion(socket);
        if (_link == AudioLink.Tcp)
        {
            AudioEncoder encoder = new(_format, _channels);
            byte[] encoded = new byte[HeaderBytes + _format.BlockBytes(encoder.ChannelCount)];
            await SendBlocksAsync(block => SendBlockAsync(socket, encoder, block, encoded, timeout), Task.Delay(Timeout.Infinite, stop), stop)
                .ConfigureAwait(false);
            return;
        }

        (Socket udp, ulong token) = await PacketLink.OpenAsync(socket, _address.Host, timeout.Token).ConfigureAwait(false);
        using Socket owned = udp;
        timeout.CancelAfter(Timeout.InfiniteTimeSpan);

        PacketBuilder builder = new(token, _format, _channels);
        byte[] packet = new byte[AudioPacket.MaximumBytes];
        Task closed = PacketLink.WaitForCloseAsync(socket, timeout.Token);
        await SendBlocksAsync(async block =>
        {
            int length = builder.Build(_sequence++, 0, PacketLink.Microseconds, block.AsSpan(HeaderBytes), packet);
            Traffic.Add(length + TrafficMeter.UdpOverhead);
            await udp.SendAsync(packet.AsMemory(0, length), SocketFlags.None, timeout.Token).ConfigureAwait(false);
        }, closed, stop).ConfigureAwait(false);
        _state = "Disconnected by the Pi, retrying";
    }

    /// <summary>Sends what comes from the cable, or silence when it's idle, until the link closes.</summary>
    private async Task SendBlocksAsync(Func<byte[], Task> send, Task closed, CancellationToken stop)
    {
        while (_blocks.Reader.TryRead(out byte[]? _))
        {
            // Left over from before the link came up.
        }

        byte[] silence = new byte[HeaderBytes + AudioBytes];
        long idleSince = 0;
        long silentBlocks = 0;
        Task<bool> arrival = _blocks.Reader.WaitToReadAsync(stop).AsTask();
        while (!stop.IsCancellationRequested && !closed.IsCompleted)
        {
            TimeSpan patience = idleSince == 0 ? _idleAfter : _idleStep;
            long waitedFrom = Stopwatch.GetTimestamp();
            if (await Task.WhenAny(arrival, Task.Delay(patience, stop)).ConfigureAwait(false) == arrival)
            {
                idleSince = 0;
                while (_blocks.Reader.TryRead(out byte[]? block))
                {
                    await send(block).ConfigureAwait(false);
                }

                arrival = _blocks.Reader.WaitToReadAsync(stop).AsTask();
                _state = "Receiving from the cable";
                continue;
            }

            if (idleSince == 0)
            {
                idleSince = waitedFrom;
                silentBlocks = 0;
            }

            // Keep pace with the clock, however late the timer was.
            long due = (long)(Stopwatch.GetElapsedTime(idleSince) / _blockLength);
            for (; silentBlocks < due; silentBlocks++)
            {
                await send(silence).ConfigureAwait(false);
            }

            _state = "Ready, the cable is idle";
        }
    }

    private async Task SendBlockAsync(ClientWebSocket socket, AudioEncoder encoder, byte[] block, byte[] encoded,
        CancellationTokenSource timeout)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(encoded, _sequence++);
        encoder.Encode(block.AsSpan(HeaderBytes)).CopyTo(encoded.AsSpan(HeaderBytes));
        Traffic.Add(encoded.Length + TrafficMeter.TcpOverhead);
        timeout.CancelAfter(_sendLimit);
        await socket.SendAsync(encoded, WebSocketMessageType.Binary, true, timeout.Token).ConfigureAwait(false);
    }
}
