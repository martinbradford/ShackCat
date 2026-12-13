using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.Wave;
using ScuLan101.Protocol;

namespace ScuLan101.Client;

internal enum ChannelChoice
{
    Left,
    Right,
    Both,
}

/// <summary>Feeds the sound card from the buffer, on the sound card's own thread.</summary>
internal sealed partial class PlaybackSource : IWaveProvider
{
    private readonly JitterBuffer _buffer;
    private readonly PauseLog _pauses;
    private bool _threadRaised;
    private long _lastRead;

    public PlaybackSource(JitterBuffer buffer, PauseLog pauses)
    {
        _buffer = buffer;
        _pauses = pauses;
    }

    public volatile ChannelChoice Channel;

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(JitterBuffer.SampleRate, 2);

    public int Read(byte[] buffer, int offset, int count)
    {
        if (!_threadRaised)
        {
            // Ask Windows to schedule this thread as professional audio, ahead of ordinary programs.
            uint taskIndex = 0;
            _ = AvSetMmThreadCharacteristics("Pro Audio", ref taskIndex);
            _threadRaised = true;
        }

        long now = Stopwatch.GetTimestamp();
        if (_lastRead != 0)
        {
            _pauses.Add(PauseSource.SoundCard, Stopwatch.GetElapsedTime(_lastRead, now));
        }

        _lastRead = now;
        Span<float> samples = MemoryMarshal.Cast<byte, float>(buffer.AsSpan(offset, count));
        _buffer.Read(samples);
        ChannelChoice channel = Channel;
        if (channel != ChannelChoice.Both)
        {
            int source = channel == ChannelChoice.Left ? 0 : 1;
            for (int i = 0; i < samples.Length; i += 2)
            {
                samples[i] = samples[i + source];
                samples[i + 1] = samples[i];
            }
        }

        return count;
    }

    [LibraryImport("avrt.dll", EntryPoint = "AvSetMmThreadCharacteristicsW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint AvSetMmThreadCharacteristics(string taskName, ref uint taskIndex);
}
