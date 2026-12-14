using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace ScuLan101.Protocol;

public enum PacketKind : byte
{
    /// <summary>A listener saying where to send audio, repeated to keep firewalls open.</summary>
    Hello = 1,
    Audio = 2,
}

/// <summary>
/// One UDP audio packet: a 20-byte header, a block of audio and, usually, a repeat of an
/// earlier block. All little-endian. See docs/audio.md for the layout.
/// </summary>
/// <remarks>
/// A block is 480 bytes: 5 ms of one channel, or 2.5 ms of two. With its repeat that stays
/// well under the size at which networks and VPNs split packets.
/// </remarks>
public readonly ref struct AudioPacket
{
    public const int HeaderBytes = 20;
    public const int BlockBytes = 480;
    public const int MaximumBytes = HeaderBytes + (2 * BlockBytes);
    private const byte Version = 1;

    public PacketKind Kind { get; private init; }

    /// <summary>Issued over TCP when the link is set up, so stray packets are ignored.</summary>
    public ulong Token { get; private init; }

    public int Channels { get; private init; }
    public uint Sequence { get; private init; }

    /// <summary>The sender's clock in microseconds. Only differences mean anything.</summary>
    public uint SentMicroseconds { get; private init; }

    public ReadOnlySpan<byte> Block { get; private init; }

    /// <summary>How many blocks ago the repeat was first sent, or 0 when there is none.</summary>
    public int RepeatAge { get; private init; }

    public ReadOnlySpan<byte> Repeat { get; private init; }

    public static int WriteHello(Span<byte> packet, ulong token)
    {
        return WriteHeader(packet, PacketKind.Hello, 0, 0, token, 0, 0);
    }

    /// <summary>Returns the length. Pass an empty <paramref name="repeat"/> to leave it out.</summary>
    public static int WriteAudio(Span<byte> packet, ulong token, int channels, uint sequence, uint sentMicroseconds,
        ReadOnlySpan<byte> block, int repeatAge, ReadOnlySpan<byte> repeat)
    {
        if (block.Length != BlockBytes || (repeat.Length != 0 && repeat.Length != BlockBytes))
        {
            throw new ArgumentException("Audio blocks must be 480 bytes.");
        }

        int length = WriteHeader(packet, PacketKind.Audio, channels, repeat.IsEmpty ? 0 : repeatAge, token, sequence, sentMicroseconds);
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
        int channels = data[2];
        int repeatAge = data[3];
        int expected = kind switch
        {
            PacketKind.Hello => HeaderBytes,
            PacketKind.Audio when channels is 1 or 2 => HeaderBytes + (repeatAge > 0 ? 2 * BlockBytes : BlockBytes),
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
            Channels = channels,
            RepeatAge = repeatAge,
            Token = BinaryPrimitives.ReadUInt64LittleEndian(data[4..]),
            Sequence = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]),
            SentMicroseconds = BinaryPrimitives.ReadUInt32LittleEndian(data[16..]),
            Block = audio ? data.Slice(HeaderBytes, BlockBytes) : default,
            Repeat = audio && repeatAge > 0 ? data[(HeaderBytes + BlockBytes)..] : default,
        };
        return true;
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

/// <summary>Which of the two channels a UDP link carries.</summary>
public enum PacketChannels
{
    Left,
    Right,
    Both,

    /// <summary>One channel, the average of the two.</summary>
    Mixed,
}

/// <summary>Turns 5 ms blocks of 16-bit stereo into packets, each repeating the block from 20 ms before.</summary>
/// <remarks>
/// Packets are often lost a few at a time. A repeat of the block just before would be lost
/// along with it, while one from 20 ms before survives a run of up to 20 ms.
/// </remarks>
public sealed class PacketBuilder
{
    /// <summary>5 ms of 48 kHz, 16-bit stereo.</summary>
    public const int StereoBytes = 960;

    private readonly ulong _token;
    private readonly PacketChannels _channels;
    private readonly byte[] _current = new byte[AudioPacket.BlockBytes];
    private readonly byte[][] _sent;
    private readonly uint[] _sentSequences;
    private int _next;
    private int _held;

    public PacketBuilder(ulong token, PacketChannels channels)
    {
        _token = token;
        _channels = channels;
        int age = 4 * PacketsPerBlock;
        _sent = new byte[age][];
        _sentSequences = new uint[age];
        for (int i = 0; i < age; i++)
        {
            _sent[i] = new byte[AudioPacket.BlockBytes];
        }
    }

    /// <summary>Two channels don't fit in one packet with a repeat, so they go as two halves.</summary>
    public int PacketsPerBlock => _channels == PacketChannels.Both ? 2 : 1;

    /// <summary>
    /// Builds packet <paramref name="part"/> of a block and returns its length.
    /// <paramref name="sequence"/> counts 5 ms blocks, and may skip any that were never captured.
    /// </summary>
    public int Build(uint sequence, int part, uint sentMicroseconds, ReadOnlySpan<byte> stereo, Span<byte> packet)
    {
        uint number = unchecked((sequence * (uint)PacketsPerBlock) + (uint)part);
        if (_channels == PacketChannels.Both)
        {
            stereo.Slice(part * AudioPacket.BlockBytes, AudioPacket.BlockBytes).CopyTo(_current);
        }
        else
        {
            ReadOnlySpan<short> from = MemoryMarshal.Cast<byte, short>(stereo[..StereoBytes]);
            Span<short> to = MemoryMarshal.Cast<byte, short>(_current.AsSpan());
            for (int i = 0; i < to.Length; i++)
            {
                to[i] = _channels switch
                {
                    PacketChannels.Left => from[2 * i],
                    PacketChannels.Right => from[(2 * i) + 1],
                    _ => (short)((from[2 * i] + from[(2 * i) + 1]) / 2),
                };
            }
        }

        int age = _sent.Length;
        bool repeat = _held == age && unchecked(number - _sentSequences[_next]) == age;
        int length = AudioPacket.WriteAudio(packet, _token, _channels == PacketChannels.Both ? 2 : 1, number,
            sentMicroseconds, _current, age, repeat ? _sent[_next] : default);
        _current.CopyTo(_sent[_next], 0);
        _sentSequences[_next] = number;
        _next = (_next + 1) % age;
        _held = Math.Min(_held + 1, age);
        return length;
    }
}
