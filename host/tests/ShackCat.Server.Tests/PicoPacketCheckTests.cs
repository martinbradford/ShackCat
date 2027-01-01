using System.Text;

namespace ShackCat.Server.Tests;

/// <summary>The check on packets from the Pico's serial link.</summary>
public sealed class PicoPacketCheckTests
{
    private static byte[] Packet(char type, ushort sequence, byte[] payload)
    {
        byte[] packet = new byte[8 + payload.Length + 4];
        packet[0] = (byte)'Y';
        packet[1] = (byte)'A';
        packet[2] = (byte)type;
        packet[3] = 0x81;
        packet[4] = (byte)payload.Length;
        packet[5] = (byte)(payload.Length >> 8);
        packet[6] = (byte)sequence;
        packet[7] = (byte)(sequence >> 8);
        payload.CopyTo(packet, 8);
        uint crc = PicoPacketCheck.Crc(packet.AsSpan(0, 8 + payload.Length));
        BitConverter.TryWriteBytes(packet.AsSpan(8 + payload.Length), crc);
        return packet;
    }

    private static byte[] Frame(int seed)
    {
        byte[] payload = new byte[4096];
        new Random(seed).NextBytes(payload);
        return payload;
    }

    [Fact]
    public void The_crc_is_the_usual_one()
    {
        Assert.Equal(0xCBF43926u, PicoPacketCheck.Crc("123456789"u8));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(4095)]
    [InlineData(100_000)]
    public void Packets_come_out_whole_and_in_the_usb_format(int piece)
    {
        byte[] stream = Enumerable.Range(0, 12).SelectMany(n => Packet('F', (ushort)n, Frame(n))).ToArray();
        PicoPacketCheck check = new();
        List<byte[]> found = [];
        for (int at = 0; at < stream.Length; at += piece)
        {
            check.Feed(stream.AsSpan(at, Math.Min(piece, stream.Length - at)), found.Add);
        }

        Assert.Equal(12, found.Count);
        Assert.Equal(0, check.Damaged);
        Assert.All(found, packet => Assert.Equal(1, packet[3]));    // the frame's own flag stays
        Assert.Equal(Frame(11), found[11][8..]);
    }

    [Fact]
    public void A_damaged_packet_is_left_out_wherever_the_damage_is()
    {
        byte[] text = Encoding.ASCII.GetBytes("ACC pipe: version 0.2.0");
        byte[] damaged = Packet('T', 1, text);
        for (int bit = 0; bit < 8 * damaged.Length; bit++)
        {
            byte[] spoilt = [.. damaged];
            spoilt[bit / 8] ^= (byte)(1 << (bit % 8));
            PicoPacketCheck check = new();
            List<byte[]> found = [];
            // Enough good packets to complete even a length that was damaged into 8 KB.
            check.Feed([.. Packet('T', 0, text), .. spoilt, .. Packet('F', 2, Frame(2)), .. Packet('F', 3, Frame(3)), .. Packet('F', 4, Frame(4))], found.Add);
            Assert.Equal([0, 2, 3, 4], found.Select(packet => (int)packet[6]));
        }
    }

    [Fact]
    public void A_packet_with_a_missing_byte_costs_only_itself()
    {
        byte[] shortened = Packet('F', 1, Frame(1));
        PicoPacketCheck check = new();
        List<byte[]> found = [];
        check.Feed([.. Packet('F', 0, Frame(0)), .. shortened[..2000], .. shortened[2001..], .. Packet('F', 2, Frame(2))], found.Add);
        Assert.Equal([0, 2], found.Select(packet => (int)packet[6]));
        Assert.Equal(1, check.Damaged);
    }
}
