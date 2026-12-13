using System.Buffers.Binary;
using System.Net;
using System.Net.WebSockets;
using System.Threading.Channels;

namespace ScuLan101.Client;

/// <summary>
/// Sends transmit audio to the Pi. The Pi decides whether any of it reaches the radio, and
/// drops the radio back to receive if this stream stops.
/// </summary>
internal sealed class AudioSender
{
    private const int HeaderBytes = 4;

    // 5 ms of 48 kHz, 16-bit stereo, the same as the receive audio.
    private const int AudioBytes = 240 * 4;

    private static readonly TimeSpan _sendLimit = TimeSpan.FromSeconds(3);

    private readonly Uri _address;

    // Late transmit audio is useless, so at most half a second waits for the network.
    private readonly Channel<byte[]> _blocks = Channel.CreateBounded<byte[]>(
        new BoundedChannelOptions(100) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true });

    private byte[] _block = new byte[HeaderBytes + AudioBytes];
    private int _filled;
    private uint _sequence;
    private volatile string _state = "Connecting";

    public AudioSender(string server, int bufferMs)
    {
        _address = new Uri($"ws://{server}/transmit-audio?bufferMs={bufferMs}");
    }

    public string State => _state;

    /// <summary>Takes 48 kHz, 16-bit stereo audio in pieces of any size, from one thread.</summary>
    public void Write(ReadOnlySpan<byte> audio)
    {
        while (audio.Length > 0)
        {
            int count = Math.Min(audio.Length, AudioBytes - _filled);
            audio[..count].CopyTo(_block.AsSpan(HeaderBytes + _filled));
            audio = audio[count..];
            _filled += count;
            if (_filled == AudioBytes)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(_block, _sequence++);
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
            socket.Options.CollectHttpResponseDetails = true;
            try
            {
                await SendUntilErrorAsync(socket, stop).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException)
            {
                _state = socket.HttpStatusCode switch
                {
                    HttpStatusCode.Locked => "Transmit is locked on the Pi",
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
        while (_blocks.Reader.TryRead(out byte[]? _))
        {
            // Left over from before the link came up.
        }

        while (true)
        {
            timeout.CancelAfter(_sendLimit);
            byte[] block = await _blocks.Reader.ReadAsync(timeout.Token).ConfigureAwait(false);
            await socket.SendAsync(block, WebSocketMessageType.Binary, true, timeout.Token).ConfigureAwait(false);
            _state = "Sending";
        }
    }
}
