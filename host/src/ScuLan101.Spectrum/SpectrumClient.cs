// Copyright (c) 2026, Martin Bradford
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE in this folder)

using System.Buffers.Binary;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text.Json;

namespace ScuLan101.Spectrum;

/// <summary>The receivers to ask for. One of them takes half the traffic of both.</summary>
public enum SpectrumReceivers
{
    Main,
    Sub,
    Both,
}

/// <summary>What the server says once a second about its own link to the radio.</summary>
/// <param name="PicoConnected">False if the Pico isn't connected to the Pi.</param>
/// <param name="Message">Why there is no spectrum, or "receiving".</param>
/// <param name="FramesPerSecond">Rows a second from the radio, normally 25.</param>
/// <param name="PacketsMissed">Rows lost between the Pico and the Pi.</param>
/// <param name="Firmware">The version of the Pico's firmware.</param>
/// <param name="NotSent">Rows that the Pico couldn't pass on.</param>
public sealed record SpectrumStatus(bool PicoConnected, string Message, int FramesPerSecond, long PacketsMissed,
    string? Firmware, long? NotSent);

/// <summary>
/// Reads the radio's spectrum from an SCU-LAN101 server, and connects again whenever the link
/// drops. To change what it asks for, dispose of it and make another.
/// </summary>
/// <remarks>
/// The events come on a background thread, one at a time. A program with a window must pass
/// them to its own thread, and shouldn't hold them up.
/// </remarks>
public sealed class SpectrumClient : IAsyncDisposable
{
    /// <summary>The radio's rate, with <c>every</c> at 1.</summary>
    public const int RowsPerSecond = 25;

    public const int MaximumEvery = 25;

    // The server sends its status every second even when the radio is off.
    private static readonly TimeSpan _silenceLimit = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _retryInterval = TimeSpan.FromSeconds(1);
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    private const int LargestMessage = 128 * 1024;

    private readonly Uri _address;
    private readonly int _every;
    private readonly CancellationTokenSource _stop = new();
    private Task? _running;
    private volatile string _state = "Not started";
    private volatile bool _isConnected;
    private long _bytesReceived;
    private long _rowsSkipped;
    private uint? _lastMain;
    private uint? _lastSub;

    /// <param name="server">The Pi's address and web port, such as <c>192.168.1.50:8080</c>.</param>
    /// <param name="receivers">Main, Sub or both.</param>
    /// <param name="every">1 for all 25 rows a second, 2 for every other one, and so on up to 25.</param>
    /// <param name="audio">Also ask for the audio spectrum, about a quarter more traffic.</param>
    /// <param name="oscilloscope">Also ask for the oscilloscope trace, about half as much again as the spectrum.</param>
    public SpectrumClient(string server, SpectrumReceivers receivers = SpectrumReceivers.Both, int every = 1,
        bool audio = false, bool oscilloscope = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(server);
        ArgumentOutOfRangeException.ThrowIfLessThan(every, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(every, MaximumEvery);
        string receiver = receivers switch
        {
            SpectrumReceivers.Main => "main",
            SpectrumReceivers.Sub => "sub",
            _ => "both",
        };
        _address = new Uri($"ws://{server}/spectrum-data?receiver={receiver}&every={every}&ack=1{(audio ? "&audio=1" : "")}{(oscilloscope ? "&oscilloscope=1" : "")}");
        _every = every;
    }

    /// <summary>One row of one receiver. Main and Sub of the same moment share a sequence number.</summary>
    public event Action<SpectrumRow>? RowReceived;

    /// <summary>One receiver's audio spectrum, if asked for. An older server never sends it.</summary>
    public event Action<AudioSpectrumRow>? AudioReceived;

    /// <summary>One receiver's oscilloscope trace, if asked for.</summary>
    public event Action<OscilloscopeRow>? OscilloscopeReceived;

    /// <summary>Once a second, and at once after connecting.</summary>
    public event Action<SpectrumStatus>? StatusReceived;

    /// <summary><see cref="State"/> or <see cref="IsConnected"/> has changed.</summary>
    public event Action? StateChanged;

    /// <summary>The connection to the server, in words.</summary>
    public string State => _state;

    public bool IsConnected => _isConnected;

    /// <summary>Everything received since the start, without the network's own headers.</summary>
    public long BytesReceived => Interlocked.Read(ref _bytesReceived);

    /// <summary>Moments that were left out because the network couldn't keep up.</summary>
    public long RowsSkipped => Interlocked.Read(ref _rowsSkipped);

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_stop.IsCancellationRequested, this);
        _running ??= Task.Run(() => RunAsync(_stop.Token));
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        if (_running is not null)
        {
            await _running.ConfigureAwait(false);
        }
    }

    private async Task RunAsync(CancellationToken stop)
    {
        SetState("Connecting", false);
        while (!stop.IsCancellationRequested)
        {
            string problem;
            try
            {
                await ReceiveUntilClosedAsync(stop).ConfigureAwait(false);
                problem = "Disconnected by the Pi, retrying";
            }
            catch (Exception ex) when (ex is OperationCanceledException)
            {
                problem = "Nothing from the Pi, retrying";
            }
            catch (Exception ex) when (ex is WebSocketException or SocketException or IOException or InvalidDataException or JsonException)
            {
                problem = $"{ex.Message} Retrying";
            }

            if (!stop.IsCancellationRequested)
            {
                SetState(problem, false);
                await Task.Delay(_retryInterval, stop).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }

        SetState("Stopped", false);
    }

    private async Task ReceiveUntilClosedAsync(CancellationToken stop)
    {
        using ClientWebSocket socket = new();
        socket.Options.Proxy = null;
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(_silenceLimit);
        await socket.ConnectAsync(_address, timeout.Token).ConfigureAwait(false);
        SetState("Connected", true);
        _lastMain = null;
        _lastSub = null;
        uint rows = 0;
        byte[] acknowledgement = new byte[sizeof(uint)];
        byte[] message = new byte[4096];
        while (true)
        {
            int length = 0;
            ValueWebSocketReceiveResult result;
            do
            {
                if (length == message.Length)
                {
                    if (length >= LargestMessage)
                    {
                        throw new InvalidDataException("The Pi sent something that isn't a spectrum.");
                    }

                    Array.Resize(ref message, length * 2);
                }

                timeout.CancelAfter(_silenceLimit);
                result = await socket.ReceiveAsync(message.AsMemory(length), timeout.Token).ConfigureAwait(false);
                length += result.Count;
            }
            while (!result.EndOfMessage);

            Interlocked.Add(ref _bytesReceived, length);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return;
            }

            if (result.MessageType == WebSocketMessageType.Text)
            {
                if (JsonSerializer.Deserialize<SpectrumStatus>(message.AsSpan(0, length), _json) is SpectrumStatus status)
                {
                    StatusReceived?.Invoke(status);
                }

                continue;
            }

            // Every row counts, even one that can't be read, because the server counts them too.
            if (unchecked(++rows) % SpectrumFlow.AcknowledgeEvery == 0)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(acknowledgement, rows);
                await socket.SendAsync(acknowledgement.AsMemory(), WebSocketMessageType.Binary, true, timeout.Token).ConfigureAwait(false);
            }

            if (SpectrumRow.TryDecode(message.AsSpan(0, length), out SpectrumRow? row))
            {
                CountSkipped(row);
                RowReceived?.Invoke(row);
            }
            else if (AudioSpectrumRow.TryDecode(message.AsSpan(0, length), out AudioSpectrumRow? audio))
            {
                AudioReceived?.Invoke(audio);
            }
            else if (OscilloscopeRow.TryDecode(message.AsSpan(0, length), out OscilloscopeRow? trace))
            {
                OscilloscopeReceived?.Invoke(trace);
            }
        }
    }

    private void CountSkipped(SpectrumRow row)
    {
        ref uint? last = ref row.IsSub ? ref _lastSub : ref _lastMain;
        if (last is uint before && (!row.IsSub || _lastMain is null))
        {
            // After the Pi's software restarts, the count starts again.
            uint moved = unchecked(row.Sequence - before);
            if (moved is > 0 and < int.MaxValue)
            {
                Interlocked.Add(ref _rowsSkipped, Math.Max(0, (moved / _every) - 1));
            }
        }

        last = row.Sequence;
    }

    private void SetState(string state, bool isConnected)
    {
        if (_state != state || _isConnected != isConnected)
        {
            _state = state;
            _isConnected = isConnected;
            StateChanged?.Invoke();
        }
    }
}
