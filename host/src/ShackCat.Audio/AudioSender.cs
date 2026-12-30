using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace ShackCat.Audio;

/// <summary>
/// Sends transmit audio to the Pi. The Pi decides whether any of it reaches the radio, and
/// drops the radio back to receive if this stream stops. Some virtual cables deliver nothing
/// until a program plays into them, so silence fills in: otherwise the Pi would refuse to
/// transmit for want of audio, and the program would wait for the transmitter before playing.
/// </summary>
public sealed class AudioSender
{
    private const int HeaderBytes = 4;

    // 5 ms of 48 kHz, 16-bit stereo, the same as the receive audio.
    private const int AudioBytes = 240 * 4;

    private static readonly TimeSpan _sendLimit = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan _refusedDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan _blockLength = TimeSpan.FromMilliseconds(5);
    private static readonly TimeSpan _idleAfter = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan _idleStep = TimeSpan.FromMilliseconds(20);

    // Virtual cables aren't always perfectly silent. This is 80 dB below the loudest sound.
    private const int SilentLevel = 3;

    // 200 ms, so that pauses between words or symbols are sent as they are.
    private const int QuietBlocksBeforeSilence = 40;

    // Silent blocks are reported two at a time, every 10 ms. Sound is never held back. More at a
    // time would make the Pi's buffer look shorter, and so change its speed slightly.
    private const int BlocksPerSilence = 2;

    private readonly string _server;
    private readonly Uri _address;
    private readonly AudioLink _link;
    private readonly AudioFormat _format;
    private readonly bool _skipSilence;

    // Late transmit audio is useless, so at most half a second waits for the network.
    private readonly Channel<byte[]> _blocks = Channel.CreateBounded<byte[]>(
        new BoundedChannelOptions(100) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true });

    private byte[] _block = new byte[AudioBytes];
    private int _filled;
    private int _peak;
    private uint _sequence;
    private int _quietBlocks;
    private int _unsentBlocks;
    private volatile string _state = "Connecting";
    private volatile SendRefusal? _refusal;

    public AudioSender(string server, int bufferMs, bool automatic, AudioLink link, AudioFormat format, bool skipSilence)
    {
        _server = server;
        _skipSilence = skipSilence;
        _link = link;
        _format = format;
        _address = new Uri($"ws://{server}/transmit-audio?bufferMs={bufferMs}&automatic={automatic}&channels={PacketChannels.Mixed}&format={format}{(link == AudioLink.Udp ? "&link=udp" : "")}");
    }

    public string State => _refusal?.Message ?? _state;

    /// <summary>Why the ShackCat won't take the audio, or null. It is asked again every 2 seconds.</summary>
    public SendRefusal? Refusal => _refusal;

    /// <summary>Fires on a background thread when <see cref="Refusal"/> changes.</summary>
    public event Action? RefusalChanged;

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
            audio[..count].CopyTo(_block.AsSpan(_filled));
            audio = audio[count..];
            _filled += count;
            if (_filled == AudioBytes)
            {
                _blocks.Writer.TryWrite(_block);
                _block = new byte[AudioBytes];
                _filled = 0;
            }
        }
    }

    public async Task RunAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            SetRefusal(await SendRefusal.AskAsync(_server, stop).ConfigureAwait(false));
            if (_refusal is not null)
            {
                await Task.Delay(_refusedDelay, stop).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                continue;
            }

            using ClientWebSocket socket = new();
            PacketLink.OfferVersions(socket);
            socket.Options.CollectHttpResponseDetails = true;
            try
            {
                await SendUntilErrorAsync(socket, stop).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is WebSocketException or SocketException or IOException or OperationCanceledException or InvalidDataException)
            {
                // It may have changed its mind since it was asked, or not have said.
                SetRefusal(socket.HttpStatusCode switch
                {
                    HttpStatusCode.Locked => SendRefusal.Locked,
                    HttpStatusCode.Forbidden => SendRefusal.ReceiveOnly,
                    HttpStatusCode.Conflict => SendRefusal.OccupiedBy(null),
                    _ => null,
                });
                _state = ex is OperationCanceledException ? "The Pi isn't accepting audio, retrying" : $"{ex.Message} Retrying";
            }

            await Task.Delay(1000, stop).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        SetRefusal(null);
        _state = "Off";
    }

    private void SetRefusal(SendRefusal? refusal)
    {
        if (_refusal != refusal)
        {
            _refusal = refusal;
            RefusalChanged?.Invoke();
        }
    }

    private async Task SendUntilErrorAsync(ClientWebSocket socket, CancellationToken stop)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(_sendLimit);
        await socket.ConnectAsync(_address, timeout.Token).ConfigureAwait(false);
        PacketLink.CheckVersion(socket);
        _quietBlocks = 0;
        _unsentBlocks = 0;
        bool skipSilence = _skipSilence && socket.SubProtocol == AudioFormats.SilenceSubProtocol;

        // One channel halves the traffic. Programs such as WSJT-X play the same on both.
        if (_link == AudioLink.Tcp)
        {
            AudioEncoder encoder = new(_format, PacketChannels.Mixed);
            byte[] encoded = new byte[HeaderBytes + _format.BlockBytes(1)];
            byte[] silence = new byte[HeaderBytes + 1];
            await SendBlocksAsync(block =>
            {
                encoder.Encode(block).CopyTo(encoded.AsSpan(HeaderBytes));
                return SendOrSkipAsync(block, skipSilence, number => SendMessageAsync(socket, encoded, number, timeout),
                    (number, count) =>
                    {
                        silence[HeaderBytes] = (byte)count;
                        return SendMessageAsync(socket, silence, number, timeout);
                    });
            }, Task.Delay(Timeout.Infinite, stop), stop).ConfigureAwait(false);
            return;
        }

        (Socket udp, ulong token) = await PacketLink.OpenAsync(socket, _address.Host, timeout.Token).ConfigureAwait(false);
        using Socket owned = udp;
        timeout.CancelAfter(Timeout.InfiniteTimeSpan);

        PacketBuilder builder = new(token, _format, PacketChannels.Mixed);
        byte[] packet = new byte[AudioPacket.MaximumBytes];
        byte[] silentPacket = new byte[AudioPacket.HeaderBytes];
        Task closed = PacketLink.WaitForCloseAsync(socket, timeout.Token);
        await SendBlocksAsync(block =>
        {
            // Built even if it isn't sent, because later packets repeat it.
            int length = builder.Build(_sequence, 0, PacketLink.Microseconds, block, packet);
            return SendOrSkipAsync(block, skipSilence, _ => SendPacketAsync(udp, packet.AsMemory(0, length), timeout.Token),
                (number, count) =>
                {
                    _ = AudioPacket.WriteSilence(silentPacket, token, _format, number, count, PacketLink.Microseconds);
                    return SendPacketAsync(udp, silentPacket, timeout.Token);
                });
        }, closed, stop).ConfigureAwait(false);
        _state = "Disconnected by the Pi, retrying";
    }

    /// <summary>
    /// Sends the next block at once if there is sound in it, or was lately. Silence costs
    /// almost nothing: the Pi is told only how many silent blocks to put in, which keeps its
    /// buffer full and shows it that the link is alive.
    /// </summary>
    private async Task SendOrSkipAsync(byte[] block, bool skipSilence, Func<uint, Task> sendSound, Func<uint, int, Task> sendSilence)
    {
        uint number = _sequence++;
        _quietBlocks = IsSilent(block) ? _quietBlocks + 1 : 0;
        bool skip = skipSilence && _quietBlocks > QuietBlocksBeforeSilence;
        _unsentBlocks += skip ? 1 : 0;
        if (_unsentBlocks > 0 && (!skip || _unsentBlocks == BlocksPerSilence))
        {
            int count = _unsentBlocks;
            _unsentBlocks = 0;
            await sendSilence(unchecked(number - (uint)count + (skip ? 1u : 0u)), count).ConfigureAwait(false);
        }

        if (!skip)
        {
            await sendSound(number).ConfigureAwait(false);
        }
    }

    private static bool IsSilent(byte[] block)
    {
        foreach (short sample in MemoryMarshal.Cast<byte, short>(block))
        {
            if (sample is > SilentLevel or < -SilentLevel)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Sends what comes from the cable, or silence when it's idle, until the link closes.</summary>
    private async Task SendBlocksAsync(Func<byte[], Task> send, Task closed, CancellationToken stop)
    {
        while (_blocks.Reader.TryRead(out byte[]? _))
        {
            // Left over from before the link came up.
        }

        byte[] silence = new byte[AudioBytes];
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
                _state = _unsentBlocks > 0 || _quietBlocks > QuietBlocksBeforeSilence ? "Ready, the cable is silent" : "Receiving from the cable";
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

    private async Task SendMessageAsync(ClientWebSocket socket, byte[] message, uint number, CancellationTokenSource timeout)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(message, number);
        Traffic.Add(message.Length + TrafficMeter.TcpOverhead);
        timeout.CancelAfter(_sendLimit);
        await socket.SendAsync(message, WebSocketMessageType.Binary, true, timeout.Token).ConfigureAwait(false);
    }

    private async Task SendPacketAsync(Socket udp, ReadOnlyMemory<byte> packet, CancellationToken stop)
    {
        Traffic.Add(packet.Length + TrafficMeter.UdpOverhead);
        await udp.SendAsync(packet, SocketFlags.None, stop).ConfigureAwait(false);
    }
}
