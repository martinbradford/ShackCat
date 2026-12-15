namespace ScuLan101.Protocol;

/// <summary>
/// How a UDP link is doing. <paramref name="Lost"/> packets never arrived. Most are
/// <paramref name="Repaired"/> from the repeat in a later packet, so nothing is heard:
/// the buffer's own count of lost blocks says what was missing from the sound.
/// <paramref name="RepeatMs"/> is how far behind the repeats are, or 0 before the first.
/// </summary>
public readonly record struct PacketStats(long Received, long Lost, long Repaired, double LongestDelayMs, int RepeatMs)
{
    public override string ToString()
    {
        return string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"packets {Received}, lost {Lost}, repaired {Repaired}, repeats {RepeatMs} ms behind, longest delay {LongestDelayMs:F0} ms");
    }
}

/// <summary>Puts the audio from UDP packets into the buffer, in order and without duplicates. No I/O.</summary>
public sealed class PacketReceiver
{
    // Further off than this, in blocks, means a new numbering rather than lost packets.
    private const int LargestJump = 12000;
    private const uint DelayPeriodMicroseconds = 60_000_000;

    private readonly JitterBuffer _buffer;
    private readonly Lock _lock = new();
    private readonly short[] _stereo;
    private readonly byte[] _silence;
    private bool _started;
    private int _channels;
    private uint _highest;
    private long _expected;
    private long _received;
    private long _repaired;
    private int _repeatMs;
    private uint _quickest;
    private uint _quickestNext;
    private uint _delayPeriodFrom;
    private double _longestDelayMs;

    public PacketReceiver(JitterBuffer buffer)
    {
        _buffer = buffer;
        _stereo = new short[AudioPacket.SizeOf(buffer.Format, 1)];
        _silence = new byte[AudioPacket.SizeOf(buffer.Format, 1)];
    }

    public PacketStats GetStats()
    {
        lock (_lock)
        {
            // A duplicated packet can hide a lost one. That is rare, and never made negative.
            return new PacketStats(_received, Math.Max(0, _expected - _received), _repaired, _longestDelayMs, _repeatMs);
        }
    }

    /// <summary>The next packet starts a new connection. Counts are kept.</summary>
    public void Restart()
    {
        lock (_lock)
        {
            _started = false;
        }
    }

    public void ResetCounts()
    {
        lock (_lock)
        {
            _expected = 0;
            _received = 0;
            _repaired = 0;
            _longestDelayMs = 0;
        }
    }

    /// <summary>
    /// Takes one audio packet, with the receiver's clock in microseconds. Returns false if it
    /// isn't in the buffer's format.
    /// </summary>
    public bool Add(AudioPacket packet, uint nowMicroseconds)
    {
        if (packet.Format != _buffer.Format)
        {
            return false;
        }

        lock (_lock)
        {
            int ahead = _started ? unchecked((int)(packet.Sequence - _highest)) : 0;
            if (!_started || packet.Channels != _channels || Math.Abs((long)ahead) > LargestJump)
            {
                _buffer.Restart();
                _channels = packet.Channels;
                _started = true;
                _highest = packet.Sequence;
                _expected++;
                _received++;
                StartDelays(packet, nowMicroseconds);
                if (packet.Kind == PacketKind.Silence)
                {
                    // Nothing has been counted before the first silent block.
                    _expected--;
                    _highest--;
                    OfferSilence(packet);
                    return true;
                }

                Offer(packet.Sequence, packet.Block, true);
                return true;
            }

            _received++;
            NoteDelay(packet, nowMicroseconds);
            if (packet.Kind == PacketKind.Silence)
            {
                OfferSilence(packet);
                return true;
            }

            if (packet.RepeatAge > 0)
            {
                int perBlock = packet.Format == AudioFormat.Full ? packet.Channels : 1;
                _repeatMs = packet.RepeatAge * AudioPacket.BlockMs / perBlock;
                uint repeated = unchecked(packet.Sequence - (uint)packet.RepeatAge);
                if (Offer(repeated, packet.Repeat, unchecked((int)(repeated - _highest)) > 0))
                {
                    _repaired++;
                }
            }

            _ = Offer(packet.Sequence, packet.Block, unchecked((int)(packet.Sequence - _highest)) > 0);
            return true;
        }
    }

    private void OfferSilence(AudioPacket packet)
    {
        // Each stands for a packet that would otherwise have arrived.
        _received += packet.SilentBlocks - 1;
        for (uint i = 0; i < packet.SilentBlocks; i++)
        {
            uint sequence = unchecked(packet.Sequence + i);
            _ = Offer(sequence, _silence, unchecked((int)(sequence - _highest)) > 0);
        }
    }

    /// <summary>Returns true if the block was wanted.</summary>
    private bool Offer(uint sequence, ReadOnlySpan<byte> block, bool isNew)
    {
        ReadOnlySpan<short> samples = AudioFormats.AsStereo(block, _channels, _stereo);
        if (!isNew)
        {
            return _buffer.TryFillMissing(sequence, samples);
        }

        _expected += unchecked(sequence - _highest);
        _highest = sequence;
        _buffer.Write(sequence, samples);
        return true;
    }

    /// <summary>
    /// The two clocks have nothing in common, so delay is measured against the quickest recent
    /// packet. Clocks drift, so "recent" means the last minute or two.
    /// </summary>
    private void NoteDelay(AudioPacket packet, uint now)
    {
        uint transit = unchecked(now - packet.SentMicroseconds);
        if (unchecked((int)(transit - _quickest)) < 0)
        {
            _quickest = transit;
        }

        if (unchecked((int)(transit - _quickestNext)) < 0)
        {
            _quickestNext = transit;
        }

        if (unchecked(now - _delayPeriodFrom) > DelayPeriodMicroseconds)
        {
            _quickest = _quickestNext;
            _quickestNext = transit;
            _delayPeriodFrom = now;
        }

        _longestDelayMs = Math.Max(_longestDelayMs, unchecked((int)(transit - _quickest)) / 1000.0);
    }

    private void StartDelays(AudioPacket packet, uint now)
    {
        _quickest = unchecked(now - packet.SentMicroseconds);
        _quickestNext = _quickest;
        _delayPeriodFrom = now;
    }
}
