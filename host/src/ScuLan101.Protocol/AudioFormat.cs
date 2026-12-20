using System.Runtime.InteropServices;

namespace ScuLan101.Protocol;

/// <summary>How audio travels over the network. Both ends always handle 48 kHz.</summary>
public enum AudioFormat
{
    /// <summary>48 kHz, 16-bit: exactly what the radio's USB sound device gives.</summary>
    Full,

    /// <summary>12 kHz, 16-bit: a quarter of the traffic, and everything up to 5 kHz.</summary>
    Narrow,
}

public static class AudioFormats
{
    /// <summary>
    /// Offered by a client as a WebSocket subprotocol and accepted by the server, so that
    /// neither can mistake one format for another when the other end is an older version.
    /// </summary>
    public const string SubProtocol = "sculan101-formats";

    /// <summary>The same, for programs that also know how to say that some blocks are silent.</summary>
    public const string SilenceSubProtocol = "sculan101-silence";

    /// <summary>Audio is always handled in 5 ms blocks. This is the size of one, per channel.</summary>
    public const int FullFrames = 240;

    /// <summary>How many 48 kHz samples each sample on the network stands for.</summary>
    public static int Reduction(this AudioFormat format)
    {
        return format == AudioFormat.Narrow ? NarrowFilter.Factor : 1;
    }

    /// <summary>The bytes in 5 ms of audio on the network.</summary>
    public static int BlockBytes(this AudioFormat format, int channels)
    {
        return FullFrames / format.Reduction() * channels * sizeof(short);
    }

    /// <summary>A block's samples as stereo. One channel is doubled into <paramref name="scratch"/>.</summary>
    public static ReadOnlySpan<short> AsStereo(ReadOnlySpan<byte> block, int channels, Span<short> scratch)
    {
        ReadOnlySpan<short> samples = MemoryMarshal.Cast<byte, short>(block);
        if (channels == 2)
        {
            return samples;
        }

        for (int i = 0; i < samples.Length; i++)
        {
            scratch[2 * i] = samples[i];
            scratch[(2 * i) + 1] = samples[i];
        }

        return scratch[..(2 * samples.Length)];
    }
}
