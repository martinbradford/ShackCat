using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace ScuLan101.Protocol;

public enum PacketKind : byte
{
    /// <summary>A listener saying where to send audio, repeated to keep firewalls open.</summary>
    Hello = 1,
    Audio = 2,

    /// <summary>Some blocks in a row that hold only silence, so aren't sent.</summary>
    Silence = 3,
}

/// <summary>
/// One UDP audio packet: a 20-byte header, a block of audio and, usually, a repeat of an
/// earlier block. All little-endian. See docs/audio.md for the layout.
/// </summary>
/// <remarks>
/// A full block is 480 bytes: 5 ms of one channel, or 2.5 ms of two. With its repeat that stays
/// well under the size at which networks and VPNs split packets. A narrow block is 5 ms.
/// </remarks>
public readonly ref struct AudioPacket
{
    public const int HeaderBytes = 20;
    public const int BlockBytes = 480;
    public const int MaximumBytes = HeaderBytes + (2 * BlockBytes);
    public const int MaximumSilentBlocks = 40;
    public const int BlockMs = 5;
    public const int ShortestRepeatMs = 20;
    public const int LongestRepeatMs = 200;
    private const byte Version = 1;

    // Added to the channel count, so an older program refuses the packet.
    private const int NarrowFlag = 0x10;

    public PacketKind Kind { get; private init; }

    /// <summary>Issued over TCP when the link is set up, so stray packets are ignored.</summary>
    public ulong Token { get; private init; }

    public AudioFormat Format { get; private init; }
    public int Channels { get; private init; }
    public uint Sequence { get; private init; }

    /// <summary>The sender's clock in microseconds. Only differences mean anything.</summary>
    public uint SentMicroseconds { get; private init; }

    public ReadOnlySpan<byte> Block { get; private init; }

    /// <summary>How many blocks ago the repeat was first sent, or 0 when there is none.</summary>
    public int RepeatAge { get; private init; }

    public ReadOnlySpan<byte> Repeat { get; private init; }

    /// <summary>
    /// In a hello, how far behind the listener wants each repeat, or 0 if it didn't say, as
    /// older programs don't. They ignore it too.
    /// </summary>
    public int WantedRepeatMs { get; private init; }

    /// <summary>How many silent blocks a silence packet stands for, from its sequence number on.</summary>
    public int SilentBlocks { get; private init; }

    public static int WriteHello(Span<byte> packet, ulong token, int repeatMs = 0)
    {
        return WriteHeader(packet, PacketKind.Hello, 0, repeatMs / BlockMs, token, 0, 0);
    }

    public static int WriteSilence(Span<byte> packet, ulong token, AudioFormat format, uint sequence, int blocks, uint sentMicroseconds)
    {
        return WriteHeader(packet, PacketKind.Silence, 1 | (format == AudioFormat.Narrow ? NarrowFlag : 0), blocks, token,
            sequence, sentMicroseconds);
    }

    /// <summary>Returns the length. Pass an empty <paramref name="repeat"/> to leave it out.</summary>
    public static int WriteAudio(Span<byte> packet, ulong token, AudioFormat format, int channels, uint sequence,
        uint sentMicroseconds, ReadOnlySpan<byte> block, int repeatAge, ReadOnlySpan<byte> repeat)
    {
        int size = SizeOf(format, channels);
        if (block.Length != size || (repeat.Length != 0 && repeat.Length != size))
        {
            throw new ArgumentException($"Audio blocks must be {size} bytes.");
        }

        int length = WriteHeader(packet, PacketKind.Audio, channels | (format == AudioFormat.Narrow ? NarrowFlag : 0),
            repeat.IsEmpty ? 0 : repeatAge, token, sequence, sentMicroseconds);
        block.CopyTo(packet[length..]);
        length += block.Length;
        repeat.CopyTo(packet[length..]);
        return length + repeat.Length;
    }

    /// <summary>Anything malformed is refused, since anybody can send a UDP packet.</summary>
    public static bool TryRead(ReadOnlySpan<byte> data, out AudioPacket packet)
    {
        packet = default;
        if (data.Length < HeaderBytes || data[0] != Version)
        {
            return false;
        }

        PacketKind kind = (PacketKind)data[1];
        AudioFormat format = (data[2] & NarrowFlag) != 0 ? AudioFormat.Narrow : AudioFormat.Full;
        int channels = data[2] & ~NarrowFlag;
        int size = SizeOf(format, channels);
        int repeatAge = data[3];
        int expected = kind switch
        {
            PacketKind.Hello => HeaderBytes,
            PacketKind.Silence when channels == 1 && repeatAge is > 0 and <= MaximumSilentBlocks => HeaderBytes,
            PacketKind.Audio when channels is 1 or 2 => HeaderBytes + (repeatAge > 0 ? 2 * size : size),
            _ => -1,
        };
        if (data.Length != expected)
        {
            return false;
        }

        bool audio = kind == PacketKind.Audio;
        packet = new AudioPacket
        {
            Kind = kind,
            Format = format,
            Channels = channels,
            RepeatAge = audio ? repeatAge : 0,
            WantedRepeatMs = kind == PacketKind.Hello ? repeatAge * BlockMs : 0,
            SilentBlocks = kind == PacketKind.Silence ? repeatAge : 0,
            Token = BinaryPrimitives.ReadUInt64LittleEndian(data[4..]),
            Sequence = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]),
            SentMicroseconds = BinaryPrimitives.ReadUInt32LittleEndian(data[16..]),
            Block = audio ? data.Slice(HeaderBytes, size) : default,
            Repeat = audio && repeatAge > 0 ? data[(HeaderBytes + size)..] : default,
        };
        return true;
    }

    /// <summary>The size of the block in one packet. Two full channels need two packets for 5 ms.</summary>
    public static int SizeOf(AudioFormat format, int channels)
    {
        return format == AudioFormat.Full ? BlockBytes : format.BlockBytes(channels);
    }

    private static int WriteHeader(Span<byte> packet, PacketKind kind, int channels, int repeatAge, ulong token,
        uint sequence, uint sentMicroseconds)
    {
        packet[0] = Version;
        packet[1] = (byte)kind;
        packet[2] = (byte)channels;
        packet[3] = (byte)repeatAge;
        BinaryPrimitives.WriteUInt64LittleEndian(packet[4..], token);
        BinaryPrimitives.WriteUInt32LittleEndian(packet[12..], sequence);
        BinaryPrimitives.WriteUInt32LittleEndian(packet[16..], sentMicroseconds);
        return HeaderBytes;
    }
}

/// <summary>Turns 5 ms blocks of 16-bit stereo into packets, each repeating an earlier block.</summary>
/// <remarks>
/// Packets are often lost a few at a time. A repeat of the block just before would be lost
/// along with it, while one from <see cref="RepeatMs"/> before survives a run of up to that length.
/// </remarks>
public sealed class PacketBuilder
{
    private readonly ulong _token;
    private readonly AudioEncoder _encoder;
    private readonly byte[] _encoded;
    private readonly byte[][] _sent;
    private readonly uint[] _sentSequences;
    private readonly bool[] _held;
    private int _repeatMs = AudioPacket.ShortestRepeatMs;

    public PacketBuilder(ulong token, AudioFormat format, PacketChannels channels)
    {
        _token = token;
        _encoder = new AudioEncoder(format, channels);
        _encoded = new byte[format.BlockBytes(_encoder.ChannelCount)];
        int places = AudioPacket.LongestRepeatMs / AudioPacket.BlockMs * PacketsPerBlock;
        _sent = new byte[places][];
        _sentSequences = new uint[places];
        _held = new bool[places];
        for (int i = 0; i < places; i++)
        {
            _sent[i] = new byte[_encoded.Length / PacketsPerBlock];
        }
    }

    /// <summary>
    /// How long after a block its repeat is sent, from 20 to 200 ms. It may change at any time.
    /// The repeat is no use once the listener's buffer has played past it.
    /// </summary>
    public int RepeatMs
    {
        get => _repeatMs;
        set => _repeatMs = Math.Clamp(value, AudioPacket.ShortestRepeatMs, AudioPacket.LongestRepeatMs);
    }

    /// <summary>Two full channels don't fit in one packet with a repeat, so they go as two halves.</summary>
    public int PacketsPerBlock => _encoder.Format == AudioFormat.Full ? _encoder.ChannelCount : 1;

    /// <summary>
    /// Builds packet <paramref name="part"/> of a block and returns its length. Build each part
    /// once, in order. <paramref name="sequence"/> counts 5 ms blocks, and may skip any that
    /// were never captured.
    /// </summary>
    public int Build(uint sequence, int part, uint sentMicroseconds, ReadOnlySpan<byte> stereo, Span<byte> packet)
    {
        if (part == 0)
        {
            _encoder.Encode(stereo).CopyTo(_encoded);
        }

        uint number = unchecked((sequence * (uint)PacketsPerBlock) + (uint)part);
        int size = _encoded.Length / PacketsPerBlock;
        ReadOnlySpan<byte> current = _encoded.AsSpan(part * size, size);
        int age = _repeatMs / AudioPacket.BlockMs * PacketsPerBlock;
        uint repeated = unchecked(number - (uint)age);
        int from = (int)(repeated % (uint)_sent.Length);
        bool repeat = _held[from] && _sentSequences[from] == repeated;
        int length = AudioPacket.WriteAudio(packet, _token, _encoder.Format, _encoder.ChannelCount, number,
            sentMicroseconds, current, age, repeat ? _sent[from] : default);
        int to = (int)(number % (uint)_sent.Length);
        current.CopyTo(_sent[to]);
        _sentSequences[to] = number;
        _held[to] = true;
        return length;
    }
}
