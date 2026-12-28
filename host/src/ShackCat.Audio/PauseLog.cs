using System.Globalization;

namespace ShackCat.Audio;

public enum PauseSource
{
    Network,
    SoundCard,

    /// <summary>This program wasn't given the processor when it asked for it.</summary>
    Program,
}

/// <summary>
/// Remembers long waits for audio from the network, and long waits between the sound
/// card's requests, with the time of each. Shows which side is causing gaps. If the program
/// itself was held up at the same moment, the network isn't to blame.
/// </summary>
public sealed class PauseLog
{
    private const double MinimumMs = 40;

    // Audio that stays away this long is a lost connection, and a program that stands still this
    // long was asleep with its computer. Neither says anything about gaps.
    private const double MaximumMs = 10_000;
    private const int Remembered = 50;

    private readonly Lock _lock = new();
    private readonly Queue<(DateTime At, PauseSource Source, double Ms)> _recent = new();
    private readonly double[] _longestMs = new double[3];

    public void Add(PauseSource source, TimeSpan length)
    {
        double milliseconds = length.TotalMilliseconds;
        if (milliseconds >= MaximumMs)
        {
            return;
        }

        lock (_lock)
        {
            _longestMs[(int)source] = Math.Max(_longestMs[(int)source], milliseconds);
            if (milliseconds >= MinimumMs)
            {
                _recent.Enqueue((DateTime.Now, source, milliseconds));
                if (_recent.Count > Remembered)
                {
                    _recent.Dequeue();
                }
            }
        }
    }

    public double LongestMs(PauseSource source)
    {
        lock (_lock)
        {
            return _longestMs[(int)source];
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _recent.Clear();
            Array.Clear(_longestMs);
        }
    }

    private static string NameOf(PauseSource source)
    {
        return source switch
        {
            PauseSource.Network => "network",
            PauseSource.SoundCard => "sound card",
            _ => "this program",
        };
    }

    /// <summary>The latest pauses, oldest first, such as "14:23:05 network 146 ms".</summary>
    public string Describe(int count)
    {
        lock (_lock)
        {
            return _recent.Count == 0
                ? "none"
                : string.Join("; ", _recent.TakeLast(count).Select(pause => string.Create(CultureInfo.InvariantCulture,
                    $"{pause.At:HH:mm:ss} {NameOf(pause.Source)} {pause.Ms:F0} ms")));
        }
    }
}
