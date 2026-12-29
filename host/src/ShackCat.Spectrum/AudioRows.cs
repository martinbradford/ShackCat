// Copyright (c) 2026, Martin Bradford
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE in this folder)

using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;

namespace ShackCat.Spectrum;

/// <summary>
/// One receiver's audio spectrum, as the radio works it out before the volume control. The server
/// sends it only to a viewer that asks. Numbers are little-endian.
/// <code>
///  0  kind, 2                 8  number of points (uint16)
///  1  receiver, 0 Main       10  zero (uint16)
///     or 1 Sub               12  hertz between points (uint16)
///  2  display attenuator    14  zero (uint16)
///  3  zero                   16  the points, from 0 Hz up, higher for stronger
///  4  sequence (uint32)
/// </code>
/// </summary>
public sealed record AudioSpectrumRow
{
    public const int HeaderBytes = 16;
    public const byte Kind = 2;

    public required bool IsSub { get; init; }

    /// <summary>The same as in the <see cref="SpectrumRow"/> of the same moment.</summary>
    public required uint Sequence { get; init; }

    /// <summary>
    /// The attenuator setting of the radio's audio spectrum display, 0 to 2, one for both receivers.
    /// It isn't the receiver's ATT, and the oscilloscope has its own.
    /// </summary>
    public required int Attenuator { get; init; }

    public required int StepHz { get; init; }

    /// <summary>
    /// The first two points can stand at a fixed high level whatever the audio is.
    /// <see cref="SpectrumPicture"/> leaves them out.
    /// </summary>
    public required byte[] Levels { get; init; }

    /// <summary>The audio frequency of a point, counted from 0.</summary>
    public double FrequencyOf(double point)
    {
        return point * StepHz;
    }

    /// <summary>The point at an audio frequency. It can be off the end of the row.</summary>
    public double PointOf(double hertz)
    {
        return hertz / StepHz;
    }

    /// <summary>Reads a row as sent by the server. False if it's damaged or something else.</summary>
    public static bool TryDecode(ReadOnlySpan<byte> message, [NotNullWhen(true)] out AudioSpectrumRow? row)
    {
        row = null;
        if (message.Length < HeaderBytes || message[0] != Kind)
        {
            return false;
        }

        int points = BinaryPrimitives.ReadUInt16LittleEndian(message[8..]);
        int step = BinaryPrimitives.ReadUInt16LittleEndian(message[12..]);
        if (points < 2 || step == 0 || message.Length != HeaderBytes + points)
        {
            return false;
        }

        row = new AudioSpectrumRow
        {
            IsSub = message[1] == 1,
            Attenuator = message[2],
            Sequence = BinaryPrimitives.ReadUInt32LittleEndian(message[4..]),
            StepHz = step,
            Levels = message[HeaderBytes..].ToArray(),
        };
        return true;
    }

    public byte[] Encode()
    {
        byte[] message = new byte[HeaderBytes + Levels.Length];
        message[0] = Kind;
        message[1] = IsSub ? (byte)1 : (byte)0;
        message[2] = (byte)Attenuator;
        BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(4), Sequence);
        BinaryPrimitives.WriteUInt16LittleEndian(message.AsSpan(8), (ushort)Levels.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(message.AsSpan(12), (ushort)StepHz);
        Levels.CopyTo(message, HeaderBytes);
        return message;
    }
}

/// <summary>
/// One receiver's oscilloscope trace, taken before the volume control. The server sends it only to
/// a viewer that asks. Numbers are little-endian.
/// <code>
///  0  kind, 3                 4  sequence (uint32)
///  1  receiver, 0 Main        8  number of columns (uint16)
///     or 1 Sub               10  zero (6 bytes)
///  2  display attenuator    16  the columns: highest, then lowest, a byte each
///  3  time setting, 0 to 5
/// </code>
/// </summary>
public sealed record OscilloscopeRow
{
    public const int HeaderBytes = 16;
    public const byte Kind = 3;

    /// <summary>No signal. The columns go up and down from here.</summary>
    public const int Middle = 128;

    private static readonly int[] _times = [1, 3, 10, 30, 100, 300];

    public required bool IsSub { get; init; }

    /// <summary>The same as in the <see cref="SpectrumRow"/> of the same moment.</summary>
    public required uint Sequence { get; init; }

    /// <summary>
    /// The attenuator setting of the radio's oscilloscope display, 0 to 2, one for both receivers.
    /// It isn't the receiver's ATT, and the audio spectrum has its own.
    /// </summary>
    public required int Attenuator { get; init; }

    /// <summary>The radio's setting, 0 to 5. It has one for both receivers.</summary>
    public required int TimeSetting { get; init; }

    /// <summary>For each column, the highest and then the lowest sample in its time.</summary>
    public required byte[] Extremes { get; init; }

    public int Columns => Extremes.Length / 2;

    /// <summary>The time setting as the radio names it, or 0 if it's unknown. It isn't the width of the trace.</summary>
    public int TimeMilliseconds => TimeSetting >= 0 && TimeSetting < _times.Length ? _times[TimeSetting] : 0;

    public byte HighestOf(int column)
    {
        return Extremes[2 * column];
    }

    public byte LowestOf(int column)
    {
        return Extremes[(2 * column) + 1];
    }

    /// <summary>Reads a trace as sent by the server. False if it's damaged or something else.</summary>
    public static bool TryDecode(ReadOnlySpan<byte> message, [NotNullWhen(true)] out OscilloscopeRow? row)
    {
        row = null;
        if (message.Length < HeaderBytes || message[0] != Kind)
        {
            return false;
        }

        int columns = BinaryPrimitives.ReadUInt16LittleEndian(message[8..]);
        if (columns == 0 || message.Length != HeaderBytes + (2 * columns))
        {
            return false;
        }

        row = new OscilloscopeRow
        {
            IsSub = message[1] == 1,
            Attenuator = message[2],
            TimeSetting = message[3],
            Sequence = BinaryPrimitives.ReadUInt32LittleEndian(message[4..]),
            Extremes = message[HeaderBytes..].ToArray(),
        };
        return true;
    }

    public byte[] Encode()
    {
        byte[] message = new byte[HeaderBytes + Extremes.Length];
        message[0] = Kind;
        message[1] = IsSub ? (byte)1 : (byte)0;
        message[2] = (byte)Attenuator;
        message[3] = (byte)TimeSetting;
        BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(4), Sequence);
        BinaryPrimitives.WriteUInt16LittleEndian(message.AsSpan(8), (ushort)Columns);
        Extremes.CopyTo(message, HeaderBytes);
        return message;
    }
}
