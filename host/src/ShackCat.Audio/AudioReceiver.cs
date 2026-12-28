using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;

namespace ShackCat.Audio;

/// <summary>Receives audio blocks from the Pi into the buffer, reconnecting when the link drops.</summary>
public sealed class AudioReceiver
{
    private const int HeaderBytes = 4;
    private static readonly TimeSpan _silenceLimit = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan _reportInterval = TimeSpan.FromMinutes(1);

    // How often a raised thread checks that it still gets the processor on time.
    private static readonly TimeSpan _watchInterval = TimeSpan.FromMilliseconds(10);

    private static readonly TimeSpan _helloInterval = TimeSpan.FromSeconds(1);

    private readonly Uri _address;
    private readonly JitterBuffer _buffer;
    private readonly PauseLog _pauses;
    private readonly PacketReceiver? _packets;
    private readonly Action? _raiseThread;
    private readonly int _channels;
    private long _lastArrival;
    private long _lastReport;
    private long _gapsReported;
    private volatile string _state = "Connecting";
    private volatile int _repeatMs = AudioPacket.ShortestRepeatMs;

    public AudioReceiver(string server, JitterBuffer buffer, PauseLog pauses, AudioLink link, PacketChannels channels,
        Action? raiseThread = null)
    {
        _address = new Uri($"ws://{server}/audio?channels={channels}&format={buffer.Format}{(link == AudioLink.Udp ? "&link=udp" : "")}");
        _channels = channels == PacketChannels.Both ? 2 : 1;
        _buffer = buffer;
        _pauses = pauses;
        _raiseThread = raiseThread;
        _packets = link == AudioLink.Udp ? new PacketReceiver(buffer) : null;
    }

    public string State => _state;

    /// <summary>True while audio is arriving.</summary>
    public bool IsConnected => _state.StartsWith("Connected", StringComparison.Ordinal);

    public TrafficMeter Traffic { get; } = new();

    /// <summary>
    /// How far behind each block to ask the Pi for its repeat. It takes effect within a second,
    /// and never goes over half the buffer, so that the repeat comes in time even when late.
    /// </summary>
    public int RepeatMs
    {
        get => _repeatMs;
        set => _repeatMs = value;
    }

    /// <summary>Null when audio comes over TCP, which never loses packets but waits for them.</summary>
    public PacketStats? Packets => _packets?.GetStats();

    public void ResetCounts()
    {
        _packets?.ResetCounts();
    }

    public async Task RunAsync(CancellationToken stop)
    {
        Task watching = StartThread(() => WatchProgram(stop));
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await ReceiveUntilErrorAsync(stop).ConfigureAwait(false);
                _state = "Disconnected by the Pi, retrying";
            }
            catch (Exception ex) when (ex is WebSocketException or SocketException or IOException or OperationCanceledException or InvalidDataException)
            {
                _state = ex is OperationCanceledException
                    ? _packets is null ? "No audio from the Pi, retrying" : "No UDP audio is getting through, retrying"
                    : $"{ex.Message} Retrying";
            }

            await Task.Delay(1000, stop).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        await watching.ConfigureAwait(false);
        _state = "Stopped";
    }

    private async Task ReceiveUntilErrorAsync(CancellationToken stop)
    {
        using ClientWebSocket socket = new();
        PacketLink.OfferVersions(socket);
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(_silenceLimit);
        await socket.ConnectAsync(_address, timeout.Token).ConfigureAwait(false);
        PacketLink.CheckVersion(socket);
        _buffer.Restart();
        _lastArrival = 0;
        _lastReport = Stopwatch.GetTimestamp();
        _gapsReported = _buffer.GetStats().Gaps;
        if (_packets is not null)
        {
            await ReceivePacketsAsync(socket, _packets, timeout).ConfigureAwait(false);
            return;
        }

        byte[] block = new byte[8192];
        short[] stereo = new short[block.Length];
        int expected = HeaderBytes + _buffer.Format.BlockBytes(_channels);
        while (true)
        {
            int length = 0;
            ValueWebSocketReceiveResult result;
            do
            {
                timeout.CancelAfter(_silenceLimit);
                result = await socket.ReceiveAsync(block.AsMemory(length), timeout.Token).ConfigureAwait(false);
                length += result.Count;
                if (length == block.Length)
                {
                    throw new InvalidDataException("Unexpected audio format.");
                }
            }
            while (!result.EndOfMessage);

            if (result.MessageType == WebSocketMessageType.Close)
            {
                return;
            }

            if (result.MessageType == WebSocketMessageType.Binary)
            {
                if (length != expected)
                {
                    throw new InvalidDataException("Unexpected audio format.");
                }

                Traffic.Add(length + TrafficMeter.TcpOverhead);
                _state = "Connected";
                NoteArrival();
                _buffer.Write(BinaryPrimitives.ReadUInt32LittleEndian(block),
                    AudioFormats.AsStereo(block.AsSpan(HeaderBytes, length - HeaderBytes), _channels, stereo));

                await ReportWhenDueAsync(socket, timeout.Token).ConfigureAwait(false);
            }
        }
    }

    private async Task ReceivePacketsAsync(ClientWebSocket control, PacketReceiver packets, CancellationTokenSource timeout)
    {
        (Socket socket, ulong token) = await PacketLink.OpenAsync(control, _address.Host, timeout.Token).ConfigureAwait(false);
        using Socket owned = socket;
        using CancellationTokenSource link = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        packets.Restart();
        Task closed = EndWhenClosedAsync(control, link);
        Task hellos = SendHellosAsync(socket, token, link.Token);
        try
        {
            await StartThread(() => ReceivePackets(socket, control, packets, token, timeout, link.Token)).ConfigureAwait(false);

            // Otherwise the Pi closed the link.
            timeout.Token.ThrowIfCancellationRequested();
        }
        finally
        {
            await link.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(closed, hellos).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Has a thread to itself, so that nothing else in this program, and little else on this PC,
    /// comes before it.
    /// </summary>
    private void ReceivePackets(Socket socket, ClientWebSocket control, PacketReceiver packets, ulong token,
        CancellationTokenSource timeout, CancellationToken stop)
    {
        byte[] data = new byte[2048];
        Task reporting = Task.CompletedTask;
        socket.ReceiveTimeout = 200;
        while (!stop.IsCancellationRequested)
        {
            int length;
            try
            {
                length = socket.Receive(data);
            }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.TimedOut or SocketError.WouldBlock)
            {
                continue;
            }

            if (TryAdd(packets, data.AsSpan(0, length), token))
            {
                Traffic.Add(length + TrafficMeter.UdpOverhead);
                timeout.CancelAfter(_silenceLimit);
                _state = "Connected over UDP";
                NoteArrival();
                if (reporting.IsCompleted)
                {
                    // If it fails, so will the wait for the TCP connection to close.
                    reporting = ReportWhenDueAsync(control, stop).ContinueWith(task => task.Exception, CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
            }
        }
    }

    /// <summary>Notes each time that this PC was too busy to run even a raised thread.</summary>
    private void WatchProgram(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            long start = Stopwatch.GetTimestamp();
            Thread.Sleep(_watchInterval);
            _pauses.Add(PauseSource.Program, Stopwatch.GetElapsedTime(start) - _watchInterval);
        }
    }

    private Task StartThread(Action work)
    {
        return Task.Factory.StartNew(() =>
        {
            Thread.CurrentThread.Priority = ThreadPriority.Highest;
            _raiseThread?.Invoke();
            work();
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private static async Task EndWhenClosedAsync(ClientWebSocket control, CancellationTokenSource link)
    {
        await PacketLink.WaitForCloseAsync(control, link.Token).ConfigureAwait(false);
        await link.CancelAsync().ConfigureAwait(false);
    }

    /// <summary>Tells the Pi where to send and how far behind to repeat, and keeps this PC's firewall letting the audio in.</summary>
    private async Task SendHellosAsync(Socket socket, ulong token, CancellationToken stop)
    {
        byte[] hello = new byte[AudioPacket.HeaderBytes];
        while (!stop.IsCancellationRequested)
        {
            int repeatMs = Math.Clamp(Math.Min(_repeatMs, _buffer.TargetMs / 2), AudioPacket.ShortestRepeatMs, AudioPacket.LongestRepeatMs);
            _ = AudioPacket.WriteHello(hello, token, repeatMs);
            try
            {
                await socket.SendAsync(hello, SocketFlags.None, stop).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException)
            {
                // If the network has gone, the wait for audio will say so.
            }

            await Task.Delay(_helloInterval, stop).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private static bool TryAdd(PacketReceiver packets, ReadOnlySpan<byte> data, ulong token)
    {
        if (!AudioPacket.TryRead(data, out AudioPacket packet) || packet.Kind != PacketKind.Audio || packet.Token != token)
        {
            return false;
        }

        return packets.Add(packet, PacketLink.Microseconds);
    }

    private void NoteArrival()
    {
        long now = Stopwatch.GetTimestamp();
        if (_lastArrival != 0)
        {
            _pauses.Add(PauseSource.Network, Stopwatch.GetElapsedTime(_lastArrival, now));
        }

        _lastArrival = now;
    }

    private async Task ReportWhenDueAsync(ClientWebSocket control, CancellationToken stop)
    {
        BufferStats stats = _buffer.GetStats();
        if (stats.Gaps != _gapsReported || Stopwatch.GetElapsedTime(_lastReport) > _reportInterval)
        {
            _gapsReported = stats.Gaps;
            _lastReport = Stopwatch.GetTimestamp();
            await control.SendAsync(Encoding.ASCII.GetBytes(Report(stats)), WebSocketMessageType.Text, true, stop)
                .ConfigureAwait(false);
        }
    }

    /// <summary>A line for the Pi's log, so pauses can be studied without visiting this PC.</summary>
    private string Report(BufferStats stats)
    {
        string link = _packets is null ? "TCP" : $"UDP {_packets.GetStats()}";
        return string.Create(CultureInfo.InvariantCulture,
            $"{link}, {_buffer.Format}, buffer {_buffer.TargetMs} ms{(_buffer.Automatic ? $", at least {_buffer.SmallestMs}, accepting {_buffer.AcceptedSilenceMs} ms" : "")}, now {stats.LevelMs:F0}, lowest {stats.LowestMs:F0}, needed {stats.NeededMs:F0}, gaps {stats.Gaps} ({stats.SilenceMs:F0} ms), skips {stats.Skips}, lost {stats.BlocksLost}, longest network pause {_pauses.LongestMs(PauseSource.Network):F0} ms, longest sound card pause {_pauses.LongestMs(PauseSource.SoundCard):F0} ms, longest program pause {_pauses.LongestMs(PauseSource.Program):F0} ms, recent: {_pauses.Describe(5)}");
    }
}
