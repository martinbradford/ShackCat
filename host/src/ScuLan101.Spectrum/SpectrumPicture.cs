// Copyright (c) 2026, Martin Bradford
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE in this folder)

namespace ScuLan101.Spectrum;

/// <summary>
/// One receiver's waterfall and trace, ready to draw with any user interface. Give it each row
/// of that receiver, then draw <see cref="Pixels"/> and <see cref="Trace"/>. When the tuning
/// moves, older rows move so that a signal stays in one column.
/// </summary>
/// <remarks>Use it from one thread at a time, normally the window's.</remarks>
public sealed class SpectrumPicture
{
    /// <summary>Colin MM5AGM's measurement. The radio gives no absolute level.</summary>
    public const double DecibelsPerStep = 0.42;

    public const int SmallestRange = 20;
    public const int LargestRange = 250;
    public const int HighestFloor = 220;

    // How far the bottom of the picture is below the noise floor in automatic.
    private const int BelowNoise = 12;

    // The trace is an average over about the last 4 rows.
    private const float TraceWeight = 0.28f;
    private const double NoiseWeight = 0.05;

    // For audio, the top follows the strongest 3% of the points: up quickly, and down over a few seconds.
    private const int AudioRange = 60;
    private const double PeakRise = 0.3;
    private const double PeakFall = 0.02;

    private static readonly int[] _colours = MakeColours();

    private readonly Queue<SpectrumRow> _history = new();
    private readonly int[] _counts = new int[256];
    private float[] _mean = [];
    private readonly bool _isAudio;
    private double? _reference;
    private bool _automatic = true;
    private int _floor = 60;
    private int _range = 120;
    private int _painted;

    /// <param name="rows">Height of the waterfall: how many rows it remembers.</param>
    public SpectrumPicture(int rows = 400)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);
        Rows = rows;
    }

    private SpectrumPicture(int rows, bool isAudio)
        : this(rows)
    {
        _isAudio = isAudio;
        _range = AudioRange;
    }

    /// <summary>
    /// A picture of the audio spectrum, for <see cref="Add(AudioSpectrumRow)"/>. In
    /// <see cref="Automatic"/> it follows the strongest signals, because a receive filter leaves
    /// no steady noise floor to follow. Its frequencies are those of the audio.
    /// </summary>
    public static SpectrumPicture ForAudio(int rows = 400)
    {
        return new SpectrumPicture(rows, true);
    }

    /// <summary>
    /// The waterfall, <see cref="Width"/> by <see cref="Rows"/>, newest row first. Each pixel is
    /// 0xAARRGGBB, which is Avalonia's Bgra8888 and Windows' 32bppArgb. All are opaque.
    /// </summary>
    public int[] Pixels { get; private set; } = [];

    /// <summary>Points in a row, or 0 before the first.</summary>
    public int Width { get; private set; }

    public int Rows { get; }

    /// <summary>The newest row, which says what the frequencies are.</summary>
    public SpectrumRow? Latest { get; private set; }

    /// <summary>Average the trace over the last few rows. The waterfall always shows them as they came.</summary>
    public bool Smooth { get; set; } = true;

    /// <summary>The level of each point, 0 to 255. <see cref="HeightOf"/> places one on the screen.</summary>
    public ReadOnlySpan<float> Trace => _mean;

    /// <summary>Follow the noise floor, or the strongest signals for audio, instead of using <see cref="Floor"/>.</summary>
    public bool Automatic
    {
        get => _automatic;
        set
        {
            _automatic = value;
            Repaint();
        }
    }

    /// <summary>The level at the bottom when <see cref="Automatic"/> is off.</summary>
    public int Floor
    {
        get => _floor;
        set
        {
            _floor = Math.Clamp(value, 0, HighestFloor);
            Repaint();
        }
    }

    /// <summary>How many levels are shown above the bottom.</summary>
    public int Range
    {
        get => _range;
        set
        {
            _range = Math.Clamp(value, SmallestRange, LargestRange);
            Repaint();
        }
    }

    /// <summary>The level at the bottom now.</summary>
    public double Lowest => !_automatic ? _floor : _isAudio ? (_reference ?? 0) - _range : (_reference ?? 0) - BelowNoise;

    /// <summary>How far up the trace a level belongs: 0 at the bottom, 1 at the top.</summary>
    public double HeightOf(double level)
    {
        return Math.Clamp((level - Lowest) / _range, 0, 1);
    }

    public void Add(SpectrumRow row)
    {
        SpectrumRow? before = Latest;
        bool sameSpan = before is not null && before.SpanHz == row.SpanHz && before.SpanPoints == row.SpanPoints
            && before.Levels.Length == row.Levels.Length;
        bool same = sameSpan && before!.CentreHz == row.CentreHz && before.CentrePoint == row.CentrePoint;
        Average(row, same);
        double level = LevelAbove(row.Levels, _isAudio ? 0.97 : 0.25);
        double weight = !_isAudio ? NoiseWeight : level > _reference ? PeakRise : PeakFall;
        _reference = sameSpan && _reference is double last ? last + ((level - last) * weight) : level;
        Latest = row;
        _history.Enqueue(row);
        if (_history.Count > Rows)
        {
            _history.Dequeue();
        }

        if (!same || (int)Math.Round(Lowest) != _painted)
        {
            Repaint();
            return;
        }

        Array.Copy(Pixels, 0, Pixels, Width, Width * (Rows - 1));
        Paint(0, row);
    }

    /// <summary>Adds a row to a picture made with <see cref="ForAudio"/>.</summary>
    public void Add(AudioSpectrumRow row)
    {
        // The radio keeps the first two points, DC and 20 Hz, at fixed high levels that aren't audio.
        byte[] levels = [.. row.Levels];
        if (levels.Length > 2)
        {
            levels[0] = levels[1] = levels[2];
        }

        Add(new SpectrumRow
        {
            IsSub = row.IsSub,
            HasTuning = true,
            Placement = SpectrumPlacement.Unknown,
            Sequence = row.Sequence,
            VfoHz = 0,
            CentreHz = 0,
            SpanHz = (long)row.StepHz * levels.Length,
            PassbandHz = 0,
            SpanPoints = levels.Length,
            CentrePoint = 0,
            Levels = levels,
        });
    }

    /// <summary>Round frequencies to mark on the axis, in hertz, about <paramref name="count"/> of them.</summary>
    public IReadOnlyList<long> Marks(int count)
    {
        if (Latest is not SpectrumRow row || !row.HasTuning)
        {
            return [];
        }

        double wanted = Math.Max(1, row.SpanHz / (double)Math.Max(1, count));
        long power = (long)Math.Pow(10, Math.Floor(Math.Log10(wanted)));
        long gap = wanted <= power ? power : wanted <= 2 * power ? 2 * power : wanted <= 5 * power ? 5 * power : 10 * power;
        List<long> marks = [];
        double last = row.FrequencyOf(row.Levels.Length - 1);
        for (long mark = (long)Math.Ceiling(row.FrequencyOf(0) / gap) * gap; mark <= last; mark += gap)
        {
            marks.Add(mark);
        }

        return marks;
    }

    private void Average(SpectrumRow row, bool same)
    {
        if (_mean.Length != row.Levels.Length)
        {
            _mean = new float[row.Levels.Length];
            same = false;
        }

        for (int i = 0; i < _mean.Length; i++)
        {
            _mean[i] = same && Smooth ? _mean[i] + ((row.Levels[i] - _mean[i]) * TraceWeight) : row.Levels[i];
        }
    }

    /// <summary>The level that this share of the points are below. Signals hardly change a quarter.</summary>
    private int LevelAbove(byte[] levels, double share)
    {
        Array.Clear(_counts);
        foreach (byte level in levels)
        {
            _counts[level]++;
        }

        int below = 0;
        for (int level = 0; level < _counts.Length; level++)
        {
            below += _counts[level];
            if (below > (int)(levels.Length * share))
            {
                return level;
            }
        }

        return 0;
    }

    private void Repaint()
    {
        if (Latest is null)
        {
            return;
        }

        if (Width != Latest.Levels.Length)
        {
            Width = Latest.Levels.Length;
            Pixels = new int[Width * Rows];
            Array.Fill(Pixels, _colours[0]);
        }

        _painted = (int)Math.Round(Lowest);
        int line = _history.Count;
        foreach (SpectrumRow row in _history)
        {
            Paint(--line, row);
        }
    }

    /// <summary>Colours one row, moved to where its frequencies now belong.</summary>
    private void Paint(int line, SpectrumRow row)
    {
        SpectrumRow now = Latest!;
        Span<int> pixels = Pixels.AsSpan(line * Width, Width);
        double scale = 255.0 / _range;
        bool moved = now.HasTuning && row.HasTuning
            && (row.CentreHz != now.CentreHz || row.SpanHz != now.SpanHz || row.SpanPoints != now.SpanPoints || row.CentrePoint != now.CentrePoint);
        double ratio = moved ? now.StepHz / row.StepHz : 1;
        double start = moved ? row.PointOf(now.FrequencyOf(0)) : 0;
        for (int x = 0; x < pixels.Length; x++)
        {
            int point = moved ? (int)Math.Round(start + (x * ratio)) : x;
            double level = point >= 0 && point < row.Levels.Length ? (row.Levels[point] - _painted) * scale : 0;
            pixels[x] = _colours[(int)Math.Clamp(level, 0, 255)];
        }
    }

    /// <summary>Dark blue, blue, cyan, yellow, red-white.</summary>
    private static int[] MakeColours()
    {
        (double At, int Red, int Green, int Blue)[] stops =
            [(0, 6, 10, 24), (.25, 14, 40, 110), (.5, 20, 140, 190), (.75, 245, 215, 80), (.92, 240, 80, 40), (1, 255, 240, 230)];
        int[] colours = new int[256];
        int next = 1;
        for (int i = 0; i < colours.Length; i++)
        {
            double at = i / 255.0;
            while (at > stops[next].At)
            {
                next++;
            }

            (double At, int Red, int Green, int Blue) from = stops[next - 1];
            (double At, int Red, int Green, int Blue) to = stops[next];
            double part = (at - from.At) / (to.At - from.At);
            int red = (int)Math.Round(from.Red + (part * (to.Red - from.Red)));
            int green = (int)Math.Round(from.Green + (part * (to.Green - from.Green)));
            int blue = (int)Math.Round(from.Blue + (part * (to.Blue - from.Blue)));
            colours[i] = unchecked((int)0xFF000000) | (red << 16) | (green << 8) | blue;
        }

        return colours;
    }
}
