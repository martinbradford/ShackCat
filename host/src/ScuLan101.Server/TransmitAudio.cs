using System.Runtime.InteropServices;
using ScuLan101.Protocol;

namespace ScuLan101.Server;

/// <summary>
/// Plays transmit audio from one client into the radio's USB sound device. The radio gets
/// silence except while <see cref="TransmitControl"/> has it keyed.
/// </summary>
internal sealed partial class TransmitAudio : BackgroundService
{
    private const int Channels = 2;
    private const int FramesPerBlock = 240;

    // 40 ms: enough to ride out short pauses in this process.
    private const uint DeviceMicroseconds = 40_000;

    private readonly TransmitControl _control;
    private readonly ILogger<TransmitAudio> _logger;
    private readonly string? _device;
    private readonly ManualResetEventSlim _wanted = new(false);
    private readonly Lock _lock = new();
    private JitterBuffer? _buffer;
    private Guid _client;
    private long _underruns;
    private double _peak;

    public TransmitAudio(ServerSettings settings, TransmitControl control, ILogger<TransmitAudio> logger)
    {
        _control = control;
        _logger = logger;
        _device = settings.TransmitAudioDevice;
        _control.AudioWaiting = () => TimeSpan.FromMilliseconds(
            (_buffer?.GetStats().LevelMs ?? 0) + (DeviceMicroseconds / 1000.0));
    }

    /// <summary>The packet counts, while the client is using the UDP link.</summary>
    public Func<PacketStats>? Packets { get; set; }

    public object Describe()
    {
        BufferStats stats = _buffer?.GetStats() ?? default;
        return new
        {
            connected = _buffer is not null,
            format = _buffer?.Format.ToString(),
            bufferMs = _buffer?.TargetMs ?? 0,
            levelMs = Math.Round(stats.LevelMs),
            gaps = stats.Gaps,
            lost = stats.BlocksLost,
            underruns = Interlocked.Read(ref _underruns),
            peak = Math.Round(Volatile.Read(ref _peak), 3),
            packets = Packets?.Invoke(),
        };
    }

    /// <summary>Only one client can supply transmit audio at a time. Returns null if one already does.</summary>
    public JitterBuffer? Connect(Guid client, int bufferMs, bool automatic, AudioFormat format)
    {
        lock (_lock)
        {
            if (_buffer is not null || !_control.Enabled || _device is null)
            {
                return null;
            }

            _client = client;
            _buffer = new JitterBuffer(bufferMs, format) { Automatic = automatic };
            _wanted.Set();
            return _buffer;
        }
    }

    public void Disconnect(Guid client)
    {
        lock (_lock)
        {
            if (_client == client)
            {
                _wanted.Reset();
                _buffer = null;
            }
        }
    }

    public override void Dispose()
    {
        _wanted.Dispose();
        base.Dispose();
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        return _device is null
            ? Task.CompletedTask
            : Task.Factory.StartNew(() => Run(_device, stoppingToken), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private void Run(string device, CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                _wanted.Wait(stop);
                try
                {
                    Play(device, stop);
                }
                catch (Exception ex) when (ex is IOException or DllNotFoundException)
                {
                    _logger.LogWarning("Transmit audio output stopped: {Message}", ex.Message);
                    stop.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(250));
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The server is stopping.
        }
    }

    private void Play(string device, CancellationToken stop)
    {
        Check(snd_pcm_open(out nint pcm, device, StreamPlayback, 0), "open");
        try
        {
            Check(snd_pcm_set_params(pcm, FormatS16Le, AccessRwInterleaved, Channels, JitterBuffer.SampleRate, 0,
                DeviceMicroseconds), "configure");
            float[] audio = new float[FramesPerBlock * Channels];
            short[] samples = new short[audio.Length];
            while (!stop.IsCancellationRequested && _buffer is JitterBuffer buffer)
            {
                buffer.Read(audio);
                bool keyed = _control.Keyed;
                float peak = 0;
                for (int i = 0; i < audio.Length; i++)
                {
                    peak = Math.Max(peak, Math.Abs(audio[i]));
                    samples[i] = keyed ? (short)(Math.Clamp(audio[i], -1f, 1f) * short.MaxValue) : (short)0;
                }

                _control.AudioPlayed(peak);
                Volatile.Write(ref _peak, Math.Max(peak, _peak * 0.98));
                int written = 0;
                while (written < FramesPerBlock)
                {
                    nint result = snd_pcm_writei(pcm, ref samples[written * Channels], (nuint)(FramesPerBlock - written));
                    if (result < 0)
                    {
                        Interlocked.Increment(ref _underruns);
                        Check(snd_pcm_recover(pcm, (int)result, 1), "write");
                        continue;
                    }

                    written += (int)result;
                }
            }
        }
        finally
        {
            _ = snd_pcm_close(pcm);
        }
    }

    private static void Check(int result, string action)
    {
        if (result < 0)
        {
            throw new IOException($"ALSA {action} failed: {Marshal.PtrToStringUTF8(snd_strerror(result))}");
        }
    }

    private const int StreamPlayback = 0;
    private const int FormatS16Le = 2;
    private const int AccessRwInterleaved = 3;
    private const string Alsa = "libasound.so.2";

    [LibraryImport(Alsa, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int snd_pcm_open(out nint pcm, string name, int stream, int mode);

    [LibraryImport(Alsa)]
    private static partial int snd_pcm_set_params(nint pcm, int format, int access, uint channels, uint rate, int softResample, uint latencyMicroseconds);

    [LibraryImport(Alsa)]
    private static partial nint snd_pcm_writei(nint pcm, ref short buffer, nuint frames);

    [LibraryImport(Alsa)]
    private static partial int snd_pcm_recover(nint pcm, int error, int silent);

    [LibraryImport(Alsa)]
    private static partial int snd_pcm_close(nint pcm);

    [LibraryImport(Alsa)]
    private static partial nint snd_strerror(int error);
}
