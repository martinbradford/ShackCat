namespace ShackCat.Server;

/// <summary>
/// Splits what comes over the serial link into packets and passes on only the undamaged ones.
/// Each packet there ends with a CRC-32, which this removes, so what comes out is the format
/// that the Pico sends over USB. Not thread-safe.
/// </summary>
internal sealed class PicoPacketCheck
{
    private const int HeaderLength = 8;
    private const int CrcLength = 4;
    private const int MaximumPayload = 8192;
    private const byte HasCrc = 0x80;

    private static readonly uint[] _table = MakeTable();

    private byte[] _buffer = new byte[4 * (HeaderLength + MaximumPayload + CrcLength)];
    private int _count;

    /// <summary>Packets that failed the check. A stray byte pair that looks like a header counts too.</summary>
    public long Damaged { get; private set; }

    /// <summary>Takes bytes in pieces of any size, and calls <paramref name="passOn"/> with each good packet.</summary>
    public void Feed(ReadOnlySpan<byte> data, Action<byte[]> passOn)
    {
        if (_buffer.Length - _count < data.Length)
        {
            Array.Resize(ref _buffer, Math.Max(2 * _buffer.Length, _count + data.Length));
        }

        data.CopyTo(_buffer.AsSpan(_count));
        _count += data.Length;

        int position = 0;
        while (_count - position >= HeaderLength)
        {
            ReadOnlySpan<byte> rest = _buffer.AsSpan(position, _count - position);
            int length = rest[4] | (rest[5] << 8);
            if (rest[0] != 'Y' || rest[1] != 'A' || (rest[2] != 'F' && rest[2] != 'T')
                || (rest[3] & HasCrc) == 0 || length > MaximumPayload)
            {
                position++;
                continue;
            }

            int whole = HeaderLength + length;
            if (rest.Length < whole + CrcLength)
            {
                break;
            }

            uint sent = rest[whole] | ((uint)rest[whole + 1] << 8) | ((uint)rest[whole + 2] << 16) | ((uint)rest[whole + 3] << 24);
            if (Crc(rest[..whole]) != sent)
            {
                // The length may be what was damaged, so look for the next header from here.
                Damaged++;
                position++;
                continue;
            }

            byte[] packet = rest[..whole].ToArray();
            packet[3] &= unchecked((byte)~HasCrc);
            passOn(packet);
            position += whole + CrcLength;
        }

        _buffer.AsSpan(position, _count - position).CopyTo(_buffer);
        _count -= position;
    }

    /// <summary>The usual CRC-32, as in zlib.</summary>
    internal static uint Crc(ReadOnlySpan<byte> data)
    {
        uint crc = uint.MaxValue;
        foreach (byte value in data)
        {
            crc = _table[(byte)(crc ^ value)] ^ (crc >> 8);
        }

        return ~crc;
    }

    private static uint[] MakeTable()
    {
        uint[] table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint value = i;
            for (int bit = 0; bit < 8; bit++)
            {
                value = (value & 1) != 0 ? 0xEDB88320 ^ (value >> 1) : value >> 1;
            }

            table[i] = value;
        }

        return table;
    }
}
