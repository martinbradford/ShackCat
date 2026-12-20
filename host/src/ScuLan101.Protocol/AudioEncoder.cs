using System.Runtime.InteropServices;

namespace ScuLan101.Protocol;

/// <summary>Which of the stereo channels a link carries.</summary>
public enum PacketChannels
{
    Left,
    Right,
    Both,

    /// <summary>One channel, the average of the two.</summary>
    Mixed,
}

/// <summary>
/// Turns 5 ms blocks of 48 kHz, 16-bit stereo into the channels and format that a link carries.
/// Blocks must come in order, since the narrow format's filter reaches into the one before.
/// </summary>
public sealed class AudioEncoder
{
    /// <summary>5 ms of 48 kHz, 16-bit stereo.</summary>
    public const int StereoBytes = AudioFormats.FullFrames * 2 * sizeof(short);

    private const int Earlier = 2 * NarrowFilter.Half;

    private readonly PacketChannels _channels;
    private readonly short[] _block;

    // For the narrow format: each channel's latest samples, oldest first, with the new block at the end.
    private readonly float[][] _recent;

    public AudioEncoder(AudioFormat format, PacketChannels channels)
    {
        Format = format;
        _channels = channels;
        _block = new short[format.BlockBytes(ChannelCount) / sizeof(short)];
        _recent = new float[ChannelCount][];
        for (int i = 0; i < ChannelCount; i++)
        {
            _recent[i] = new float[Earlier + AudioFormats.FullFrames];
        }
    }

    public AudioFormat Format { get; }
    public int ChannelCount => _channels == PacketChannels.Both ? 2 : 1;

    /// <summary>The result is only good until the next call.</summary>
    public ReadOnlySpan<byte> Encode(ReadOnlySpan<byte> stereo)
    {
        ReadOnlySpan<short> from = MemoryMarshal.Cast<byte, short>(stereo[..StereoBytes]);
        for (int channel = 0; channel < ChannelCount; channel++)
        {
            if (Format == AudioFormat.Full)
            {
                for (int i = 0; i < AudioFormats.FullFrames; i++)
                {
                    _block[(i * ChannelCount) + channel] = Pick(from, i, channel);
                }
            }
            else
            {
                Reduce(from, channel);
            }
        }

        return MemoryMarshal.AsBytes(_block.AsSpan());
    }

    private void Reduce(ReadOnlySpan<short> from, int channel)
    {
        float[] recent = _recent[channel];
        Array.Copy(recent, AudioFormats.FullFrames, recent, 0, Earlier);
        for (int i = 0; i < AudioFormats.FullFrames; i++)
        {
            recent[Earlier + i] = Pick(from, i, channel);
        }

        float[] weights = NarrowFilter.Weights;
        for (int i = 0; i < AudioFormats.FullFrames / NarrowFilter.Factor; i++)
        {
            int middle = NarrowFilter.Half + (i * NarrowFilter.Factor);
            float sum = recent[middle] * weights[0];
            for (int k = 1; k <= NarrowFilter.Half; k++)
            {
                sum += (recent[middle - k] + recent[middle + k]) * weights[k];
            }

            _block[(i * ChannelCount) + channel] = (short)Math.Clamp(MathF.Round(sum), short.MinValue, short.MaxValue);
        }
    }

    private short Pick(ReadOnlySpan<short> from, int frame, int channel)
    {
        return _channels switch
        {
            PacketChannels.Left => from[2 * frame],
            PacketChannels.Right => from[(2 * frame) + 1],
            PacketChannels.Both => from[(2 * frame) + channel],
            _ => (short)((from[2 * frame] + from[(2 * frame) + 1]) / 2),
        };
    }
}
