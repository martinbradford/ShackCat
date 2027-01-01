using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using ShackCat.Spectrum;
using YaesuAccScope;

namespace ShackCat.Server;

/// <summary>Something for a viewer: one scope frame as encoded rows, or a status text.</summary>
internal sealed record SpectrumUpdate(byte[]? Main, byte[]? Sub, byte[]? Status)
{
    // Only for viewers that ask.
    public byte[]? MainAudio { get; init; }
    public byte[]? SubAudio { get; init; }
    public byte[]? MainOscilloscope { get; init; }
    public byte[]? SubOscilloscope { get; init; }
}

/// <summary>
/// Reads the radio's scope frames from the Pico, over USB or the serial link, and hands them to whoever is
/// viewing. Colin MM5AGM's YaesuAccScope library does the reading and decoding. The port is
/// opened again whenever the Pico goes away or falls silent.
/// </summary>
internal sealed partial class SpectrumLink(ServerSettings settings, ILogger<SpectrumLink> logger) : BackgroundService
{
    private static readonly TimeSpan _retryInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan _checkInterval = TimeSpan.FromSeconds(1);

    // The Pico sends a status text every 5 s, radio or no radio.
    private static readonly TimeSpan _silenceLimit = TimeSpan.FromSeconds(12);

    // A viewer that can't keep up loses the oldest frames rather than falling behind.
    private const int QueuedFrames = 4;

    private readonly ConcurrentDictionary<Guid, Channel<SpectrumUpdate>> _viewers = new();
    private readonly Lock _gate = new();
    private Snapshot _now = new(false, settings.PicoPort is null ? "no port is set for the Pico (SHACKCAT_PICO_PORT)" : "starting",
        0, 0, null, null);
    private long _heardAt;
    private int _framesSinceCheck;
    private uint _sequence;
    private long? _heartbeats;
    private bool _heartbeatsRising;

    /// <summary>Called with each frame, which shows that the radio is on.</summary>
    public Action? RadioHeard { get; set; }

    /// <summary>What the viewers and the dashboard are told.</summary>
    internal sealed record Snapshot(bool PicoConnected, string Message, int FramesPerSecond, long PacketsMissed,
        string? Firmware, long? NotSent)
    {
        /// <summary>Of those missed, the ones that arrived damaged. Null over USB, which checks its own data.</summary>
        public long? PacketsDamaged { get; init; }
    }

    public Snapshot Now
    {
        get
        {
            lock (_gate)
            {
                return _now;
            }
        }
    }

    public ChannelReader<SpectrumUpdate> Subscribe(Guid id)
    {
        Channel<SpectrumUpdate> channel = Channel.CreateBounded<SpectrumUpdate>(
            new BoundedChannelOptions(QueuedFrames) { FullMode = BoundedChannelFullMode.DropOldest });
        _viewers[id] = channel;
        channel.Writer.TryWrite(StatusUpdate());
        return channel.Reader;
    }

    public void Unsubscribe(Guid id)
    {
        _viewers.TryRemove(id, out _);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (settings.PicoPort is not string port)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            string problem = await ReadAsync(port, stoppingToken);
            if (stoppingToken.IsCancellationRequested)
            {
                return;
            }

            Publish(new Snapshot(false, $"the Pico isn't connected: {problem}", 0, 0, null, null));
            await Task.Delay(_retryInterval, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>Reads until the port fails or falls silent. Returns the reason.</summary>
    private async Task<string> ReadAsync(string port, CancellationToken stoppingToken)
    {
        TaskCompletionSource<string> failed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        PicoEvents events = new(OnFrame, OnStatus, exception => failed.TrySetResult(exception.Message));
        using IPicoReader reader = settings.PicoSerialLink ? new SerialPicoReader(port, events) : new UsbPicoReader(port, events);
        _heartbeats = null;
        _heartbeatsRising = false;
        Interlocked.Exchange(ref _framesSinceCheck, 0);
        Volatile.Write(ref _heardAt, Environment.TickCount64);
        try
        {
            reader.Start();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            // For a missing port, .NET says that access is denied.
            return File.Exists(port) ? ex.Message : $"there is no {port}";
        }

        bool heard = false;
        long opened = Stopwatch.GetTimestamp();
        StartUpLosses losses = new();
        long damagedBefore = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.WhenAny(failed.Task, Task.Delay(_checkInterval, stoppingToken));
            if (failed.Task.IsCompleted)
            {
                return await failed.Task;
            }

            if (Environment.TickCount64 - Volatile.Read(ref _heardAt) > _silenceLimit.TotalMilliseconds)
            {
                return "it has stopped sending";
            }

            int frames = Interlocked.Exchange(ref _framesSinceCheck, 0);
            AccStatus? status = reader.LastStatus;
            heard |= frames > 0 || status is not null;
            long lost = losses.LostSince(reader.PacketsMissed, Stopwatch.GetElapsedTime(opened));
            Publish(new Snapshot(heard, Explain(heard, frames), frames, lost, status?.FirmwareVersion, status?.NotSent)
            {
                PacketsDamaged = reader.PacketsDamaged,
            });
            if (reader.PacketsDamaged is long damaged && damaged > damagedBefore)
            {
                logger.LogWarning("Spectrum: {Count} damaged on the serial link from the Pico, {Total} since it was opened",
                    damaged - damagedBefore, damaged);
                damagedBefore = damaged;
            }
        }

        return "the server is stopping";
    }

    private string Explain(bool heard, int frames)
    {
        return !heard ? "waiting for the Pico"
            : frames > 0 ? "receiving"
            : _heartbeats is null ? "the radio isn't sending its spectrum"
            : _heartbeatsRising ? "the radio is on but isn't sending its spectrum: check ACC pins 4, 5, 6 and 11"
            : "nothing heard from the radio: it's off, or ACC pin 12 isn't connected to the Pico";
    }

    private void OnFrame(AccFrame frame)
    {
        Volatile.Write(ref _heardAt, Environment.TickCount64);
        Interlocked.Increment(ref _framesSinceCheck);
        RadioHeard?.Invoke();
        uint sequence = unchecked(++_sequence);
        if (_viewers.IsEmpty)
        {
            return;
        }

        Send(Update(frame, sequence));
    }

    internal static SpectrumUpdate Update(AccFrame frame, uint sequence)
    {
        return new SpectrumUpdate(Row(frame.Main, false, sequence).Encode(),
            frame.HasSub ? Row(frame.Sub, true, sequence).Encode() : null, null)
        {
            MainAudio = Audio(frame.MainAudio, false, sequence),
            SubAudio = frame.HasSub ? Audio(frame.SubAudio, true, sequence) : null,
            MainOscilloscope = Oscilloscope(frame.MainAudio, false, sequence),
            SubOscilloscope = frame.HasSub ? Oscilloscope(frame.SubAudio, true, sequence) : null,
        };
    }

    private static byte[] Audio(AudioScope scope, bool isSub, uint sequence)
    {
        return new AudioSpectrumRow
        {
            IsSub = isSub,
            Sequence = sequence,
            Attenuator = scope.FftAttenuator,
            StepHz = (int)AudioScope.HzPerPoint,
            Levels = scope.Fft,
        }.Encode();
    }

    private static byte[] Oscilloscope(AudioScope scope, bool isSub, uint sequence)
    {
        byte[] extremes = new byte[2 * AudioScope.OscColumns];
        for (int column = 0; column < AudioScope.OscColumns; column++)
        {
            extremes[2 * column] = scope.OscMax(column);
            extremes[(2 * column) + 1] = scope.OscMin(column);
        }

        return new OscilloscopeRow
        {
            IsSub = isSub,
            Sequence = sequence,
            Attenuator = scope.OscAttenuator,
            TimeSetting = scope.OscTime,
            Extremes = extremes,
        }.Encode();
    }

    private void OnStatus(AccStatus status)
    {
        Volatile.Write(ref _heardAt, Environment.TickCount64);
        Match match = HeartbeatText().Match(status.Text);
        if (match.Success && long.TryParse(match.Groups[1].Value, CultureInfo.InvariantCulture, out long count))
        {
            _heartbeatsRising = count > (_heartbeats ?? 0);
            _heartbeats = count;
        }
    }

    private static SpectrumRow Row(ReceiverScope scope, bool isSub, uint sequence)
    {
        return new SpectrumRow
        {
            IsSub = isSub,
            HasTuning = scope.IsValid,
            Placement = scope.Placement switch
            {
                ScopePlacement.Cursor => SpectrumPlacement.Cursor,
                ScopePlacement.Center => SpectrumPlacement.Center,
                ScopePlacement.Fix => SpectrumPlacement.Fix,
                _ => SpectrumPlacement.Unknown,
            },
            Sequence = sequence,
            VfoHz = scope.VfoHz,
            CentreHz = scope.CentreHz,
            SpanHz = scope.SpanHz,
            PassbandHz = scope.PassbandMarkerHz,
            SpanPoints = ReceiverScope.SpanPoints,
            CentrePoint = ReceiverScope.CentrePoint,
            Levels = scope.Levels,
        };
    }

    private void Publish(Snapshot snapshot)
    {
        string before;
        lock (_gate)
        {
            before = _now.Message;
            _now = snapshot;
        }

        if (snapshot.Message != before)
        {
            logger.LogInformation("Spectrum: {Message}", snapshot.Message);
        }

        Send(StatusUpdate());
    }

    private SpectrumUpdate StatusUpdate()
    {
        return new SpectrumUpdate(null, null, JsonSerializer.SerializeToUtf8Bytes(Now, JsonSerializerOptions.Web));
    }

    internal void Send(SpectrumUpdate update)
    {
        foreach (Channel<SpectrumUpdate> viewer in _viewers.Values)
        {
            viewer.Writer.TryWrite(update);
        }
    }

    [GeneratedRegex(@"\bheartbeats (\d+)")]
    private static partial Regex HeartbeatText();
}
