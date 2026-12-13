namespace ScuLan101.Client;

/// <summary>A snapshot of how the buffer is doing. Times are in milliseconds.</summary>
internal readonly record struct BufferStats(
    double LevelMs, double LowestMs, long BlocksLost, long Gaps, long Skips, double DriftPpm, bool Playing);

/// <summary>
/// Holds a little audio between the network and the sound card, so short pauses in either
/// aren't heard. Audio is 48 kHz, 16-bit stereo in, and 48 kHz float stereo out.
/// No I/O and no clock, so it can be tested anywhere.
/// </summary>
/// <remarks>
/// The radio's sound clock and the PC's never match exactly, so the buffer would slowly
/// fill or drain. Read plays very slightly fast or slow (at most 0.05%) to hold the level.
/// </remarks>
internal sealed class JitterBuffer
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

    private readonly Lock _lock = new();
    private readonly float[] _samples = new float[Capacity * Channels];
    private long _written;
    private double _position;
    private int _targetFrames;
    private double _smoothedLevel;
    private double _lowestLevel = double.MaxValue;
    private double _correction;
    private bool _playing;
    private bool _everPlayed;
    private bool _haveSequence;
    private uint _nextSequence;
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
                return _targetFrames / FramesPerMs;
            }
        }
        set
        {
            lock (_lock)
            {
                _targetFrames = Math.Clamp(value, 10, 500) * FramesPerMs;
                _smoothedLevel = _targetFrames;
                _lowestLevel = double.MaxValue;

                // Refill to the new level before playing on.
                _playing = false;
                _everPlayed = false;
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
            _playing = false;
            _everPlayed = false;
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
                _position = _written - _targetFrames;
                if (_playing)
                {
                    _skips++;
                }
            }
        }
    }

    /// <summary>Fills the whole of <paramref name="output"/>, with silence when there's no audio.</summary>
    public void Read(Span<float> output)
    {
        lock (_lock)
        {
            int frames = output.Length / Channels;
            if (!_playing && Level >= Math.Max(_targetFrames, frames + 4))
            {
                // Audio that arrived in a burst after a pause is old, so start from the target level.
                _position = _written - Math.Max(_targetFrames, frames + 4);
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
                _position = _written - _targetFrames;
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
                }

                output.Clear();
                return;
            }

            _lowestLevel = Math.Min(_lowestLevel, spare);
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

    private void Append(float left, float right)
    {
        long index = (_written % Capacity) * Channels;
        _samples[index] = left;
        _samples[index + 1] = right;
        _written++;
    }

    private void AppendSilence(int frames)
    {
        for (int i = 0; i < frames; i++)
        {
            Append(0f, 0f);
        }
    }
}
