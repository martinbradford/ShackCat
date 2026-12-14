namespace ScuLan101.Protocol;

/// <summary>A snapshot of how the buffer is doing. Times are in milliseconds.</summary>
public readonly record struct BufferStats(
    double LevelMs, double LowestMs, long BlocksLost, long Gaps, long Skips, double DriftPpm, bool Playing);

/// <summary>
/// Holds a little audio between the network and the sound card, so short pauses in either
/// aren't heard. Audio is 48 kHz, 16-bit stereo in, and 48 kHz float stereo out.
/// No I/O and no clock, so it can be tested anywhere.
/// </summary>
/// <remarks>
/// The radio's sound clock and the PC's never match exactly, so the buffer would slowly
/// fill or drain. Read plays very slightly fast or slow (at most 0.05%) to hold the level.
/// When <see cref="Automatic"/> is set, the buffer also chooses its own size: enough to
/// cover the longest pause of the last 15 minutes. It moves there by the same slight change
/// of speed, slowly enough not to upset modes such as FT8 and WSPR. After a gap, when there
/// is silence anyway, it grows at once.
/// </remarks>
public sealed class JitterBuffer
{
    public const int SampleRate = 48000;
    private const int Channels = 2;
    private const int Capacity = SampleRate * 2;
    private const int FramesPerMs = SampleRate / 1000;

    // Once this far above target, jump back instead of waiting for the slow correction.
    private const int SkipMarginFrames = 100 * FramesPerMs;
    private const int MaximumFillFrames = SampleRate / 5;
    private const double MaximumCorrection = 500e-6;
    private const double CorrectionPerFrame = 20e-6 / FramesPerMs;
    private const double SmoothingFrames = 3.0 * SampleRate;

    // Automatic size. Pauses longer than the limit are lost connections, not worth covering.
    private const int HeadroomFrames = 20 * FramesPerMs;
    private const int SmallestFrames = 40 * FramesPerMs;
    private const int LargestFrames = 500 * FramesPerMs;
    private const int LongestPauseFrames = 600 * FramesPerMs;
    private const double GrowthRate = 400e-6;
    private const double ShrinkRate = 80e-6;
    private const int PeriodFrames = 60 * SampleRate;

    private readonly Lock _lock = new();
    private readonly double[] _deepest = new double[15];
    private readonly float[] _samples = new float[Capacity * Channels];
    private long _written;
    private double _position;
    private double _targetFrames;
    private bool _automatic;
    private int _period;
    private long _periodFrames;
    private double _starvedFrames;
    private bool _starved;
    private double _smoothedLevel;
    private double _lowestLevel = double.MaxValue;
    private double _correction;
    private bool _playing;
    private bool _everPlayed;
    private bool _haveSequence;
    private uint _nextSequence;
    private readonly HashSet<uint> _missing = [];
    private long _blocksLost;
    private long _gaps;
    private long _skips;

    public JitterBuffer(int targetMs)
    {
        TargetMs = targetMs;
    }

    public int TargetMs
    {
        get
        {
            lock (_lock)
            {
                return (int)Math.Round(_targetFrames / FramesPerMs);
            }
        }
        set
        {
            lock (_lock)
            {
                _targetFrames = Math.Clamp(value, 10, 500) * FramesPerMs;
                _smoothedLevel = _targetFrames;
                _lowestLevel = double.MaxValue;
                _starved = false;
                ForgetPauses();

                // Refill to the new level before playing on.
                _playing = false;
                _everPlayed = false;
            }
        }
    }

    /// <summary>Lets the buffer choose its own size, starting from <see cref="TargetMs"/>.</summary>
    public bool Automatic
    {
        get
        {
            lock (_lock)
            {
                return _automatic;
            }
        }
        set
        {
            lock (_lock)
            {
                _automatic = value;
                ForgetPauses();
            }
        }
    }

    /// <summary>Forget everything held, for a new connection. Counts are kept.</summary>
    public void Restart()
    {
        lock (_lock)
        {
            _position = _written;
            _haveSequence = false;
            _missing.Clear();
            _playing = false;
            _everPlayed = false;
            _starved = false;
        }
    }

    public void ResetCounts()
    {
        lock (_lock)
        {
            _blocksLost = 0;
            _gaps = 0;
            _skips = 0;
            _lowestLevel = double.MaxValue;
        }
    }

    public BufferStats GetStats()
    {
        lock (_lock)
        {
            double lowest = _lowestLevel == double.MaxValue ? 0 : _lowestLevel;
            return new BufferStats(Level / FramesPerMs, lowest / FramesPerMs, _blocksLost, _gaps, _skips,
                _correction * 1e6, _playing);
        }
    }

    private double Level => _written - _position;

    /// <summary>Adds one block of interleaved stereo samples.</summary>
    public void Write(uint sequence, ReadOnlySpan<short> samples)
    {
        lock (_lock)
        {
            int frames = samples.Length / Channels;
            if (_haveSequence && sequence != _nextSequence)
            {
                // Silence in place of missing blocks keeps the timing right.
                uint missing = unchecked(sequence - _nextSequence);
                if (missing < int.MaxValue)
                {
                    _blocksLost += missing;
                    NoteMissing(missing, frames);
                    AppendSilence((int)Math.Min(missing * (long)frames, MaximumFillFrames));
                }
            }

            _haveSequence = true;
            _nextSequence = unchecked(sequence + 1);
            for (int i = 0; i < frames; i++)
            {
                Append(samples[2 * i] / 32768f, samples[(2 * i) + 1] / 32768f);
            }

            // Nothing is reading, or it has stalled for a long time: keep only the newest audio.
            if (Level > Capacity - SampleRate)
            {
                _position = _written - (long)_targetFrames;
                if (_playing)
                {
                    _skips++;
                }
            }
        }
    }

    /// <summary>
    /// Puts a late block in the place left for it. Returns false if it isn't missing, or if its
    /// turn to play has passed. Blocks must all be the same size.
    /// </summary>
    public bool TryFillMissing(uint sequence, ReadOnlySpan<short> samples)
    {
        lock (_lock)
        {
            if (!_missing.Remove(sequence))
            {
                return false;
            }

            int frames = samples.Length / Channels;
            long start = _written - (unchecked(_nextSequence - sequence) * (long)frames);

            // The sound card may be about to blend the next two samples.
            double late = _position + 2 - start;
            if (late > 0)
            {
                // A larger buffer would have had time for it.
                NotePause(_smoothedLevel + late - HeadroomFrames);
                return false;
            }

            for (int i = 0; i < frames; i++)
            {
                Store(start + i, samples[2 * i] / 32768f, samples[(2 * i) + 1] / 32768f);
            }

            _blocksLost--;
            return true;
        }
    }

    /// <summary>Fills the whole of <paramref name="output"/>, with silence when there's no audio.</summary>
    public void Read(Span<float> output)
    {
        lock (_lock)
        {
            int frames = output.Length / Channels;
            TuneSize(frames);
            if (!_playing && Level >= Math.Max(_targetFrames, frames + 4))
            {
                // Audio that arrived in a burst after a pause is old, so start from the target level.
                _position = _written - (long)Math.Max(_targetFrames, frames + 4);
                _smoothedLevel = Level;
                _playing = true;
                _everPlayed = true;
            }

            if (!_playing)
            {
                output.Clear();
                return;
            }

            if (Level > _targetFrames + SkipMarginFrames)
            {
                _position = _written - (long)_targetFrames;
                _smoothedLevel = Level;
                _skips++;
            }

            // What is left after this read is the margin that was to spare.
            double spare = Level - frames;
            if (spare < 4)
            {
                _playing = false;
                _lowestLevel = 0;
                if (_everPlayed)
                {
                    _gaps++;
                    _starved = true;
                    _starvedFrames = _smoothedLevel;
                }

                output.Clear();
                return;
            }

            _lowestLevel = Math.Min(_lowestLevel, spare);
            NotePause(_smoothedLevel - spare);
            _smoothedLevel += (Level - _smoothedLevel) * Math.Min(1.0, frames / SmoothingFrames);
            _correction = Math.Clamp((_smoothedLevel - _targetFrames) * CorrectionPerFrame,
                -MaximumCorrection, MaximumCorrection);
            double step = 1.0 + _correction;
            for (int i = 0; i < frames; i++)
            {
                long whole = (long)_position;
                float fraction = (float)(_position - whole);
                output[2 * i] = Interpolate(whole, fraction, 0);
                output[(2 * i) + 1] = Interpolate(whole, fraction, 1);
                _position += step;
            }
        }
    }

    private void TuneSize(int frames)
    {
        _periodFrames += frames;
        if (_periodFrames >= PeriodFrames)
        {
            _periodFrames = 0;
            _period = (_period + 1) % _deepest.Length;
            _deepest[_period] = 0;
        }

        bool gapEnded = false;
        if (_starved)
        {
            _starvedFrames += frames;
            gapEnded = Level >= frames + 4;
            if (gapEnded)
            {
                _starved = false;
                NotePause(_starvedFrames);
            }
        }

        if (!_automatic)
        {
            return;
        }

        double wanted = Math.Clamp(_deepest.Max() + HeadroomFrames, SmallestFrames, LargestFrames);
        _targetFrames = gapEnded
            ? Math.Max(wanted, _targetFrames)
            : Math.Clamp(wanted, _targetFrames - (frames * ShrinkRate), _targetFrames + (frames * GrowthRate));
    }

    /// <summary>How far the level fell below its usual height, which is the buffer needed to cover it.</summary>
    private void NotePause(double depth)
    {
        if (depth <= LongestPauseFrames)
        {
            _deepest[_period] = Math.Max(_deepest[_period], depth);
        }
    }

    /// <summary>Starts again as if the present size had just been needed.</summary>
    private void ForgetPauses()
    {
        Array.Clear(_deepest);
        _deepest[_period] = Math.Max(0, _targetFrames - HeadroomFrames);
    }

    /// <summary>Cubic interpolation between the samples either side of a position.</summary>
    private float Interpolate(long frame, float t, int channel)
    {
        float before = Sample(frame - 1, channel);
        float a = Sample(frame, channel);
        float b = Sample(frame + 1, channel);
        float after = Sample(frame + 2, channel);
        float c1 = 0.5f * (b - before);
        float c2 = before - (2.5f * a) + (2f * b) - (0.5f * after);
        float c3 = (0.5f * (after - before)) + (1.5f * (a - b));
        return (((((c3 * t) + c2) * t) + c1) * t) + a;
    }

    private float Sample(long frame, int channel)
    {
        return frame < 0 ? 0f : _samples[((frame % Capacity) * Channels) + channel];
    }

    /// <summary>Remembers which blocks the silence stands for, in case they turn up late.</summary>
    private void NoteMissing(uint missing, int frames)
    {
        if (missing * (long)frames > MaximumFillFrames)
        {
            // The silence will be shorter than the hole, so places before it can't be worked out.
            _missing.Clear();
            return;
        }

        if (_missing.Count > 1000)
        {
            _missing.Clear();
        }

        for (uint i = 0; i < missing; i++)
        {
            _missing.Add(unchecked(_nextSequence + i));
        }
    }

    private void Append(float left, float right)
    {
        Store(_written, left, right);
        _written++;
    }

    private void Store(long frame, float left, float right)
    {
        long index = (frame % Capacity) * Channels;
        _samples[index] = left;
        _samples[index + 1] = right;
    }

    private void AppendSilence(int frames)
    {
        for (int i = 0; i < frames; i++)
        {
            Append(0f, 0f);
        }
    }
}
