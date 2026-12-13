using System.Runtime.InteropServices;
using NAudio.Wave;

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
    private bool _threadRaised;

    public PlaybackSource(JitterBuffer buffer)
    {
        _buffer = buffer;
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
