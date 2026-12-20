using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace ScuLan101.Server;

/// <summary>
/// Captures the radio's receive audio from ALSA (48 kHz, 16-bit, stereo) in 5 ms
/// blocks and hands each block to every listener. Never opens the playback side.
/// </summary>
internal sealed partial class AudioCapture : BackgroundService
{
    public const int SampleRate = 48000;
    public const int Channels = 2;
    public const int FramesPerBlock = 240;
    private const int HeaderBytes = 4;
    private const int AudioBytes = FramesPerBlock * Channels * sizeof(short);

    private readonly ConcurrentDictionary<Guid, Channel<byte[]>> _listeners = new();
    private static readonly TimeSpan _quickRetry = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan _slowRetry = TimeSpan.FromSeconds(2);

    private readonly string? _device;
    private readonly ILogger<AudioCapture> _logger;
    private long _blocks;
    private long _overruns;
    private volatile bool _running;

    public AudioCapture(ServerSettings settings, ILogger<AudioCapture> logger)
    {
        _device = settings.AudioDevice;
        _logger = logger;
    }

    public bool Running => _running;
    public long Blocks => Interlocked.Read(ref _blocks);
    public long Overruns => Interlocked.Read(ref _overruns);

    /// <summary>Each block is a little-endian uint sequence number followed by the samples.</summary>
    public ChannelReader<byte[]> Subscribe(Guid id)
    {
        // 40 blocks = 200 ms. A listener that falls further behind loses the oldest audio.
        Channel<byte[]> channel = Channel.CreateBounded<byte[]>(
            new BoundedChannelOptions(40) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
        _listeners[id] = channel;
        return channel.Reader;
    }

    public void Unsubscribe(Guid id)
    {
        _listeners.TryRemove(id, out _);
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_device is null)
        {
            _logger.LogWarning("SCULAN101_AUDIO_DEVICE is not set: no audio.");
            return Task.CompletedTask;
        }

        return Task.Factory.StartNew(() => Run(_device, stoppingToken), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private void Run(string device, CancellationToken stop)
    {
        int failures = 0;
        while (!stop.IsCancellationRequested)
        {
            long blocks = Blocks;
            try
            {
                CaptureUntilError(device, stop);
            }
            catch (Exception ex) when (ex is IOException or DllNotFoundException)
            {
                if (failures is 0 or 20)
                {
                    _logger.LogWarning("Audio capture stopped: {Message}. Retrying.", ex.Message);
                }
            }

            // The radio's USB sound can stall for a second or so. Be quick to pick it up again,
            // but don't keep trying at that rate while the radio is unplugged.
            _running = false;
            failures = Blocks > blocks ? 0 : failures + 1;
            stop.WaitHandle.WaitOne(failures < 20 ? _quickRetry : _slowRetry);
        }
    }

    private void CaptureUntilError(string device, CancellationToken stop)
    {
        Check(snd_pcm_open(out nint pcm, device, StreamCapture, 0), "open");
        try
        {
            Configure(pcm);
            Check(snd_pcm_start(pcm), "start");
            _logger.LogInformation("Audio capture started");
            short[] samples = new short[FramesPerBlock * Channels];
            int filled = 0;
            while (!stop.IsCancellationRequested)
            {
                nint read = snd_pcm_readi(pcm, ref samples[filled * Channels], (nuint)(FramesPerBlock - filled));
                if (read < 0)
                {
                    Interlocked.Increment(ref _overruns);
                    Check(snd_pcm_recover(pcm, (int)read, 1), "read");
                    Check(snd_pcm_start(pcm), "restart");
                    filled = 0;
                    continue;
                }

                filled += (int)read;
                if (filled == FramesPerBlock)
                {
                    Publish(samples);
                    filled = 0;
                }
            }
        }
        finally
        {
            _ = snd_pcm_close(pcm);
        }
    }

    /// <summary>
    /// 5 ms periods keep latency low; the deep buffer only fills if this process is
    /// held up, so it rides out pauses without adding delay in normal running.
    /// </summary>
    private static void Configure(nint pcm)
    {
        Check(snd_pcm_hw_params_malloc(out nint hardware), "allocate");
        try
        {
            nuint period = FramesPerBlock;
            nuint buffer = SampleRate / 5;
            Check(snd_pcm_hw_params_any(pcm, hardware), "query");
            Check(snd_pcm_hw_params_set_access(pcm, hardware, AccessRwInterleaved), "set access");
            Check(snd_pcm_hw_params_set_format(pcm, hardware, FormatS16Le), "set format");
            Check(snd_pcm_hw_params_set_channels(pcm, hardware, Channels), "set channels");
            Check(snd_pcm_hw_params_set_rate(pcm, hardware, SampleRate, 0), "set rate");
            Check(snd_pcm_hw_params_set_period_size_near(pcm, hardware, ref period, 0), "set period");
            Check(snd_pcm_hw_params_set_buffer_size_near(pcm, hardware, ref buffer), "set buffer");
            Check(snd_pcm_hw_params(pcm, hardware), "configure");
        }
        finally
        {
            snd_pcm_hw_params_free(hardware);
        }
    }

    private void Publish(short[] samples)
    {
        _running = true;
        long sequence = Interlocked.Increment(ref _blocks);
        if (_listeners.IsEmpty)
        {
            return;
        }

        byte[] block = new byte[HeaderBytes + AudioBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(block, (uint)sequence);
        MemoryMarshal.AsBytes(samples.AsSpan()).CopyTo(block.AsSpan(HeaderBytes));
        foreach (Channel<byte[]> listener in _listeners.Values)
        {
            listener.Writer.TryWrite(block);
        }
    }

    private static void Check(int result, string action)
    {
        if (result < 0)
        {
            throw new IOException($"ALSA {action} failed: {Marshal.PtrToStringUTF8(snd_strerror(result))}");
        }
    }

    private const int StreamCapture = 1;
    private const int FormatS16Le = 2;
    private const int AccessRwInterleaved = 3;
    private const string Alsa = "libasound.so.2";

    [LibraryImport(Alsa, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int snd_pcm_open(out nint pcm, string name, int stream, int mode);

    [LibraryImport(Alsa)]
    private static partial int snd_pcm_hw_params_malloc(out nint hardware);

    [LibraryImport(Alsa)]
    private static partial void snd_pcm_hw_params_free(nint hardware);

    [LibraryImport(Alsa)]
    private static partial int snd_pcm_hw_params_any(nint pcm, nint hardware);

    [LibraryImport(Alsa)]
    private static partial int snd_pcm_hw_params_set_access(nint pcm, nint hardware, int access);

    [LibraryImport(Alsa)]
    private static partial int snd_pcm_hw_params_set_format(nint pcm, nint hardware, int format);

    [LibraryImport(Alsa)]
    private static partial int snd_pcm_hw_params_set_channels(nint pcm, nint hardware, uint channels);

    [LibraryImport(Alsa)]
    private static partial int snd_pcm_hw_params_set_rate(nint pcm, nint hardware, uint rate, int direction);

    [LibraryImport(Alsa)]
    private static partial int snd_pcm_hw_params_set_period_size_near(nint pcm, nint hardware, ref nuint frames, nint direction);

    [LibraryImport(Alsa)]
    private static partial int snd_pcm_hw_params_set_buffer_size_near(nint pcm, nint hardware, ref nuint frames);

    [LibraryImport(Alsa)]
    private static partial int snd_pcm_hw_params(nint pcm, nint hardware);

    [LibraryImport(Alsa)]
    private static partial int snd_pcm_start(nint pcm);

    [LibraryImport(Alsa)]
    private static partial nint snd_pcm_readi(nint pcm, ref short buffer, nuint frames);

    [LibraryImport(Alsa)]
    private static partial int snd_pcm_recover(nint pcm, int error, int silent);

    [LibraryImport(Alsa)]
    private static partial int snd_pcm_close(nint pcm);

    [LibraryImport(Alsa)]
    private static partial nint snd_strerror(int error);
}
