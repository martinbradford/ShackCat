// Copyright (c) 2026, Martin Bradford
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE in this folder)
//
// With thanks to Colin Campbell MM5AGM, who worked out the scope data on the radio's ACC socket:
// https://github.com/mm5agm/Yaesu_ACC_Spectrum. None of his code is in this library.

using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;

namespace ScuLan101.Spectrum;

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

    /// <summary>Hertz from one point to the next.</summary>
    public double StepHz => (double)SpanHz / SpanPoints;

    /// <summary>The frequency of a point, counted from 0. Only makes sense with <see cref="HasTuning"/>.</summary>
    public double FrequencyOf(double point)
    {
        return CentreHz + ((point - CentrePoint) * StepHz);
    }

    /// <summary>The point at a frequency. It can be off either end of the row.</summary>
    public double PointOf(double hertz)
    {
        return CentrePoint + ((hertz - CentreHz) / StepHz);
    }

    /// <summary>Reads a row as sent by the server. False if it's damaged or of another version.</summary>
    public static bool TryDecode(ReadOnlySpan<byte> message, [NotNullWhen(true)] out SpectrumRow? row)
    {
        row = null;
        if (message.Length < HeaderBytes || message[0] != Version)
        {
            return false;
        }

        int points = BinaryPrimitives.ReadUInt16LittleEndian(message[24..]);
        int spanPoints = BinaryPrimitives.ReadUInt16LittleEndian(message[26..]);
        if (points == 0 || spanPoints == 0 || message.Length != HeaderBytes + points)
        {
            return false;
        }

        uint span = BinaryPrimitives.ReadUInt32LittleEndian(message[16..]);
        SpectrumPlacement placement = (SpectrumPlacement)message[3];
        row = new SpectrumRow
        {
            IsSub = message[1] == 1,
            HasTuning = message[2] == 1 && span > 0,
            Placement = Enum.IsDefined(placement) ? placement : SpectrumPlacement.Unknown,
            Sequence = BinaryPrimitives.ReadUInt32LittleEndian(message[4..]),
            VfoHz = BinaryPrimitives.ReadUInt32LittleEndian(message[8..]),
            CentreHz = BinaryPrimitives.ReadUInt32LittleEndian(message[12..]),
            SpanHz = span,
            PassbandHz = BinaryPrimitives.ReadUInt32LittleEndian(message[20..]),
            SpanPoints = spanPoints,
            CentrePoint = BinaryPrimitives.ReadUInt16LittleEndian(message[28..]),
            Levels = message[HeaderBytes..].ToArray(),
        };
        return true;
    }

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
