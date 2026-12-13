using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Runtime.InteropServices;

namespace ScuLan101.Client;

/// <summary>Receives audio blocks from the Pi into the buffer, reconnecting when the link drops.</summary>
internal sealed class AudioReceiver
{
    private const int HeaderBytes = 4;
    private static readonly TimeSpan _silenceLimit = TimeSpan.FromSeconds(3);

    private readonly Uri _address;
    private readonly JitterBuffer _buffer;
    private volatile string _state = "Connecting";

    public AudioReceiver(string server, JitterBuffer buffer)
    {
        _address = new Uri($"ws://{server}/audio");
        _buffer = buffer;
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
                _buffer.Write(BinaryPrimitives.ReadUInt32LittleEndian(block),
                    MemoryMarshal.Cast<byte, short>(block.AsSpan(HeaderBytes, length - HeaderBytes)));
            }
        }
    }
}
