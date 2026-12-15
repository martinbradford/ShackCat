namespace ScuLan101.Protocol;

/// <summary>
/// A snapshot of how the buffer is doing. Times are in milliseconds. NeededMs is the smallest
/// buffer that would have avoided every gap since the counts were reset. After a gap it is only
/// a lower limit, because pauses that come while the buffer refills can't be measured.
/// </summary>
public readonly record struct BufferStats(
    double LevelMs, double LowestMs, long BlocksLost, long Gaps, long Skips, double SilenceMs, double DriftPpm, bool Playing, double NeededMs);

/// <summary>
/// Holds a little audio between the network and the sound card, so short pauses in either
/// aren't heard. Audio is 16-bit stereo in, at the rate of its format, and 48 kHz float stereo out.
/// No I/O and no clock, so it can be tested anywhere.
/// </summary>
/// <remarks>
/// The radio's sound clock and the PC's never match exactly, so the buffer would slowly
/// fill or drain. Read plays very slightly fast or slow (at most 0.05%) to hold the level.
/// When <see cref="Automatic"/> is set, the buffer also chooses its own size. It remembers how
/// deeply each pause of the last 10 minutes drained it, and leaves uncovered only as much as
/// <see cref="AcceptedSilenceMs"/> allows. It moves there by the same slight change of speed,
/// slowly enough not to upset modes such as FT8 and WSPR. After a gap, when there is silence
/// anyway, it grows at once if it needs to.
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
    private const double ShrinkRate = 250e-6;
    private const int PeriodFrames = 60 * SampleRate;
    private const int Periods = 10;

    // Long enough to see what a new link is like before making the buffer smaller.
    private const int SettlingFrames = 2 * PeriodFrames;

    private readonly Lock _lock = new();

    // Times and positions are always in 48 kHz samples. Narrow audio fills only every fourth
    // place, and the samples between are worked out as they are played.
    private readonly int _reduction;

    // How far past the one being played the samples must be known.
    private readonly int _ahead;

    // The last few worked-out samples of narrow audio, since each is wanted several times.
    private readonly long[] _filledFrames = [-1, -1, -1, -1];
    private readonly float[] _filled = new float[4 * Channels];

    // How many pauses of each length, in milliseconds, for each minute and altogether.
    private readonly int[,] _pauses = new int[Periods, (LongestPauseFrames / FramesPerMs) + 1];
    private readonly int[] _allPauses = new int[(LongestPauseFrames / FramesPerMs) + 1];
    private int _acceptedSilenceMs;
    private int _smallestFrames = SmallestFrames;
    private double _wantedFrames = SmallestFrames;
    private double _pauseDepth;
    private long _settlingFrames;
    private readonly float[] _samples = new float[Capacity * Channels];
    private long _written;
    private double _position;
    private double _targetFrames;
    private bool _automatic;
    private int _period;
    private long _periodFrames;
    private double _starvedFrames;
    private double _starvedTarget;
    private double _neededFrames;
    private double _drainedFrames;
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
    private long _silentFrames;

    public JitterBuffer(int targetMs, AudioFormat format = AudioFormat.Full)
    {
        Format = format;
        _reduction = format.Reduction();
        _ahead = format == AudioFormat.Narrow ? NarrowFilter.Half + 2 : 2;
        TargetMs = targetMs;
    }

    public AudioFormat Format { get; }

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
                ApplySmallest();
            }
        }
    }

    /// <summary>
    /// The automatic size never goes below this, from 40 to 500 ms. It suits a link that is calm
    /// for minutes and then has a run of pauses. Raising it above the present size takes effect
    /// at once, with a short silence while the buffer fills.
    /// </summary>
    public int SmallestMs
    {
        get
        {
            lock (_lock)
            {
                return _smallestFrames / FramesPerMs;
            }
        }
        set
        {
            lock (_lock)
            {
                _smallestFrames = Math.Clamp(value * FramesPerMs, SmallestFrames, LargestFrames);
                ChooseSize();
                ApplySmallest();
            }
        }
    }

    /// <summary>
    /// How much silence, in milliseconds, the automatic size may allow in 10 minutes. With 0 it
    /// covers every pause it has seen. More gives a smaller buffer. Many short gaps cost no more
    /// than one long one of the same total length.
    /// </summary>
    public int AcceptedSilenceMs
    {
        get
        {
            lock (_lock)
            {
                return _acceptedSilenceMs;
            }
        }
        set
        {
            lock (_lock)
            {
                _acceptedSilenceMs = Math.Max(0, value);
                ChooseSize();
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
            _drainedFrames = 0;
        }
    }

    public void ResetCounts()
    {
        lock (_lock)
        {
            _blocksLost = 0;
            _gaps = 0;
            _skips = 0;
            _silentFrames = 0;
            _lowestLevel = double.MaxValue;
            _neededFrames = 0;
            _drainedFrames = 0;
        }
    }

    public BufferStats GetStats()
    {
        lock (_lock)
        {
            double lowest = _lowestLevel == double.MaxValue ? 0 : _lowestLevel;
            return new BufferStats(Level / FramesPerMs, lowest / FramesPerMs, _blocksLost, _gaps, _skips,
                (double)_silentFrames / FramesPerMs, _correction * 1e6, _playing, _neededFrames / FramesPerMs);
        }
    }

    private double Level => _written - _position;

    /// <summary>Adds one block of interleaved stereo samples.</summary>
    public void Write(uint sequence, ReadOnlySpan<short> samples)
    {
        lock (_lock)
        {
            int frames = samples.Length / Channels * _reduction;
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
            StoreBlock(_written, samples);
            _written += frames;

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

            int frames = samples.Length / Channels * _reduction;
            long start = _written - (unchecked(_nextSequence - sequence) * (long)frames);

            // The sound card may be about to blend the next few samples.
            double late = _position + _ahead - start;
            if (late > 0)
            {
                // A larger buffer would have had time for it.
                NotePause(_smoothedLevel + late - HeadroomFrames);
                return false;
            }

            StoreBlock(start, samples);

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
            if (!_playing && Level >= Math.Max(_targetFrames, frames + _ahead + 2))
            {
                // Audio that arrived in a burst after a pause is old, so start from the target level.
                _position = _written - (long)Math.Max(_targetFrames, frames + _ahead + 2);
                _smoothedLevel = Level;
                _playing = true;
                _everPlayed = true;
            }

            if (!_playing)
            {
                // Silence before the first sound isn't a gap.
                _silentFrames += _everPlayed ? frames : 0;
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
            if (spare < _ahead + 2)
            {
                _playing = false;
                _lowestLevel = 0;
                if (_everPlayed)
                {
                    _gaps++;
                    _silentFrames += frames;
                    _starved = true;
                    _starvedFrames = _smoothedLevel;
                    _starvedTarget = _targetFrames - _smoothedLevel;
                }

                output.Clear();
                return;
            }

            _lowestLevel = Math.Min(_lowestLevel, spare);
            // Count a drain only once the level recovers: it may be the start of a lost connection.
            double needed = _targetFrames - spare + _ahead + 2;
            if (needed <= _drainedFrames)
            {
                NoteNeeded(_drainedFrames);
            }

            _drainedFrames = needed;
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

    private void NoteNeeded(double frames)
    {
        // Longer than this is a lost connection, which no buffer is meant to cover.
        if (frames <= LongestPauseFrames)
        {
            _neededFrames = Math.Max(_neededFrames, frames);
        }
    }

    private void ApplySmallest()
    {
        if (_automatic && _targetFrames < _smallestFrames)
        {
            _targetFrames = _smallestFrames;
            _smoothedLevel = _targetFrames;
            _starved = false;

            // Refill to the new level before playing on. This silence isn't counted as a gap.
            _playing = false;
            _everPlayed = false;
        }
    }

    private void TuneSize(int frames)
    {
        _periodFrames += frames;
        if (_periodFrames >= PeriodFrames)
        {
            _periodFrames = 0;
            _period = (_period + 1) % Periods;
            for (int i = 0; i < _allPauses.Length; i++)
            {
                _allPauses[i] -= _pauses[_period, i];
                _pauses[_period, i] = 0;
            }

            ChooseSize();
        }

        bool gapEnded = false;
        if (_starved)
        {
            _starvedFrames += frames;
            gapEnded = Level >= frames + _ahead + 2;
            if (gapEnded)
            {
                _starved = false;
                NoteNeeded(_starvedTarget + _starvedFrames - frames);
                _drainedFrames = 0;
                NotePause(_starvedFrames);
                EndPause();
            }
        }

        _settlingFrames = Math.Max(0, _settlingFrames - frames);
        if (!_automatic)
        {
            return;
        }

        double shrink = _settlingFrames > 0 ? 0 : frames * ShrinkRate;
        _targetFrames = gapEnded
            ? Math.Max(_wantedFrames, _targetFrames)
            : Math.Clamp(_wantedFrames, _targetFrames - shrink, _targetFrames + (frames * GrowthRate));
    }

    /// <summary>
    /// Follows how far the level is below its usual height, which is the buffer needed to cover
    /// the pause. A pause is over once the level has clearly recovered.
    /// </summary>
    private void NotePause(double depth)
    {
        double recovery = Math.Max(5 * FramesPerMs, 0.3 * (_pauseDepth - (20 * FramesPerMs)));
        if (depth < _pauseDepth - recovery)
        {
            EndPause();
        }

        _pauseDepth = Math.Max(_pauseDepth, depth);
    }

    private void EndPause()
    {
        // The smallest buffer covers the little ones anyway.
        if (_pauseDepth > SmallestFrames - HeadroomFrames && _pauseDepth <= LongestPauseFrames)
        {
            int milliseconds = (int)(_pauseDepth / FramesPerMs);
            _pauses[_period, milliseconds]++;
            _allPauses[milliseconds]++;
            ChooseSize();
        }

        _pauseDepth = 0;
    }

    /// <summary>The size that would have kept the silence within the accepted amount.</summary>
    private void ChooseSize()
    {
        int uncovered = 0;
        int silence = 0;
        int milliseconds = _allPauses.Length - 1;
        while (milliseconds > 0)
        {
            // One millisecond less of buffer adds one to the gap from every longer pause.
            uncovered += _allPauses[milliseconds];
            if (silence + uncovered > _acceptedSilenceMs)
            {
                break;
            }

            silence += uncovered;
            milliseconds--;
        }

        _wantedFrames = Math.Clamp(((milliseconds + 1) * FramesPerMs) + HeadroomFrames, _smallestFrames, LargestFrames);
    }

    /// <summary>Starts again from the present size, with nothing known about the link.</summary>
    private void ForgetPauses()
    {
        Array.Clear(_pauses);
        Array.Clear(_allPauses);
        _pauseDepth = 0;
        _settlingFrames = SettlingFrames;
        ChooseSize();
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
        if (frame < 0)
        {
            return 0f;
        }

        if (_reduction == 1)
        {
            return _samples[((frame % Capacity) * Channels) + channel];
        }

        int place = (int)(frame % _filledFrames.Length);
        if (_filledFrames[place] != frame)
        {
            _filledFrames[place] = frame;
            for (int i = 0; i < Channels; i++)
            {
                _filled[(place * Channels) + i] = Filter(frame, i);
            }
        }

        return _filled[(place * Channels) + channel];
    }

    /// <summary>The narrow audio's value at one 48 kHz sample, from the 12 kHz samples around it.</summary>
    private float Filter(long frame, int channel)
    {
        float[] weights = NarrowFilter.Weights;
        long first = Math.Max(0, (frame - NarrowFilter.Half + _reduction - 1) / _reduction * _reduction);
        float sum = 0;
        for (long i = first; i <= frame + NarrowFilter.Half; i += _reduction)
        {
            sum += _samples[((i % Capacity) * Channels) + channel] * weights[(int)Math.Abs(i - frame)];
        }

        return sum * _reduction;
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

    private void StoreBlock(long start, ReadOnlySpan<short> samples)
    {
        for (int i = 0; i < samples.Length / Channels; i++)
        {
            long index = ((start + (i * _reduction)) % Capacity) * Channels;
            _samples[index] = samples[2 * i] / 32768f;
            _samples[index + 1] = samples[(2 * i) + 1] / 32768f;
        }
    }

    private void AppendSilence(int frames)
    {
        for (int i = 0; i < frames; i++)
        {
            long index = ((_written + i) % Capacity) * Channels;
            _samples[index] = 0f;
            _samples[index + 1] = 0f;
        }

        _written += frames;
    }
}
