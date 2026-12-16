using System.Buffers.Binary;

namespace ScuLan101.Protocol;

/// <summary>Where the radio puts the scope window. The numbers are what goes over the network.</summary>
public enum SpectrumPlacement : byte
{
    Cursor = 0,
    Center = 1,
    Fix = 2,
    Unknown = 255,
}

/// <summary>
/// One receiver's row of the radio's scope, as sent to viewers: a header of
/// <see cref="HeaderBytes"/> and then one byte per point, low frequency first and higher for
/// stronger. Numbers are little-endian.
/// <code>
///  0  version, 1          12  centre, Hz (uint32)
///  1  receiver, 0 Main    16  span, Hz (uint32)
///     or 1 Sub            20  passband marker, Hz (uint32)
///  2  1 if the tuning     24  number of points (uint16)
///     makes sense         26  points that the span covers (uint16)
///  3  placement           28  point of the centre frequency (uint16)
///  4  sequence (uint32)   30  zero (uint16)
///  8  VFO, Hz (uint32)    32  the points
/// </code>
/// </summary>
public sealed record SpectrumRow
{
    public const int HeaderBytes = 32;
    public const byte Version = 1;

    public required bool IsSub { get; init; }

    /// <summary>False while the radio sends no sensible frequencies, for example just after it starts.</summary>
    public required bool HasTuning { get; init; }

    public required SpectrumPlacement Placement { get; init; }

    /// <summary>Counts the radio's frames. Main and Sub of one frame share a number.</summary>
    public required uint Sequence { get; init; }

    public required long VfoHz { get; init; }
    public required long CentreHz { get; init; }
    public required long SpanHz { get; init; }
    public required long PassbandHz { get; init; }
    public required int SpanPoints { get; init; }
    public required int CentrePoint { get; init; }
    public required byte[] Levels { get; init; }

    public byte[] Encode()
    {
        byte[] message = new byte[HeaderBytes + Levels.Length];
        Span<byte> header = message;
        header[0] = Version;
        header[1] = IsSub ? (byte)1 : (byte)0;
        header[2] = HasTuning ? (byte)1 : (byte)0;
        header[3] = (byte)Placement;
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], Sequence);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], Hertz(VfoHz));
        BinaryPrimitives.WriteUInt32LittleEndian(header[12..], Hertz(CentreHz));
        BinaryPrimitives.WriteUInt32LittleEndian(header[16..], Hertz(SpanHz));
        BinaryPrimitives.WriteUInt32LittleEndian(header[20..], Hertz(PassbandHz));
        BinaryPrimitives.WriteUInt16LittleEndian(header[24..], (ushort)Levels.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(header[26..], (ushort)SpanPoints);
        BinaryPrimitives.WriteUInt16LittleEndian(header[28..], (ushort)CentrePoint);
        Levels.CopyTo(message, HeaderBytes);
        return message;
    }

    private static uint Hertz(long value)
    {
        return (uint)Math.Clamp(value, 0, uint.MaxValue);
    }
}
