using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using ScuLan101.Protocol;

namespace ScuLan101.Client;

/// <summary>Receives audio blocks from the Pi into the buffer, reconnecting when the link drops.</summary>
internal sealed class AudioReceiver
{
    private const int HeaderBytes = 4;
    private static readonly TimeSpan _silenceLimit = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan _reportInterval = TimeSpan.FromMinutes(1);

    private readonly Uri _address;
    private readonly JitterBuffer _buffer;
    private readonly PauseLog _pauses;
    private volatile string _state = "Connecting";

    public AudioReceiver(string server, JitterBuffer buffer, PauseLog pauses)
    {
        _address = new Uri($"ws://{server}/audio");
        _buffer = buffer;
        _pauses = pauses;
    }

    public string State => _state;

    public async Task RunAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await ReceiveUntilErrorAsync(stop).ConfigureAwait(false);
                _state = "Disconnected by the Pi, retrying";
            }
            catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException or InvalidDataException)
            {
                _state = ex is OperationCanceledException ? "No audio from the Pi, retrying" : $"{ex.Message} Retrying";
            }

            await Task.Delay(1000, stop).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        _state = "Stopped";
    }

    private async Task ReceiveUntilErrorAsync(CancellationToken stop)
    {
        using ClientWebSocket socket = new();
        socket.Options.Proxy = null;
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(_silenceLimit);
        await socket.ConnectAsync(_address, timeout.Token).ConfigureAwait(false);
        _buffer.Restart();
        byte[] block = new byte[8192];
        long lastArrival = 0;
        long lastReport = Stopwatch.GetTimestamp();
        long gapsReported = _buffer.GetStats().Gaps;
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

            if (length > HeaderBytes)
            {
                _state = "Connected";
                long now = Stopwatch.GetTimestamp();
                if (lastArrival != 0)
                {
                    _pauses.Add(PauseSource.Network, Stopwatch.GetElapsedTime(lastArrival, now));
                }

                lastArrival = now;
                _buffer.Write(BinaryPrimitives.ReadUInt32LittleEndian(block),
                    MemoryMarshal.Cast<byte, short>(block.AsSpan(HeaderBytes, length - HeaderBytes)));

                BufferStats stats = _buffer.GetStats();
                if (stats.Gaps != gapsReported || Stopwatch.GetElapsedTime(lastReport, now) > _reportInterval)
                {
                    gapsReported = stats.Gaps;
                    lastReport = now;
                    await socket.SendAsync(Encoding.ASCII.GetBytes(Report(stats)), WebSocketMessageType.Text, true,
                        timeout.Token).ConfigureAwait(false);
                }
            }
        }
    }

    /// <summary>A line for the Pi's log, so pauses can be studied without visiting this PC.</summary>
    private string Report(BufferStats stats)
    {
        return string.Create(CultureInfo.InvariantCulture,
            $"buffer {_buffer.TargetMs} ms, now {stats.LevelMs:F0}, lowest {stats.LowestMs:F0}, gaps {stats.Gaps}, skips {stats.Skips}, lost {stats.BlocksLost}, longest network pause {_pauses.LongestMs(PauseSource.Network):F0} ms, longest sound card pause {_pauses.LongestMs(PauseSource.SoundCard):F0} ms, recent: {_pauses.Describe(5)}");
    }
}
