using System.Globalization;

namespace ScuLan101.Client;

internal enum PauseSource
{
    Network,
    SoundCard,
}

/// <summary>
/// Remembers long waits for audio from the network, and long waits between the sound
/// card's requests, with the time of each. Shows which side is causing gaps.
/// </summary>
internal sealed class PauseLog
{
    private const double MinimumMs = 40;
    private const int Remembered = 50;

    private readonly Lock _lock = new();
    private readonly Queue<(DateTime At, PauseSource Source, double Ms)> _recent = new();
    private readonly double[] _longestMs = new double[2];

    public void Add(PauseSource source, TimeSpan length)
    {
        double milliseconds = length.TotalMilliseconds;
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

    /// <summary>The latest pauses, oldest first, such as "14:23:05 network 146 ms".</summary>
    public string Describe(int count)
    {
        lock (_lock)
        {
            return _recent.Count == 0
                ? "none"
                : string.Join("; ", _recent.TakeLast(count).Select(pause => string.Create(CultureInfo.InvariantCulture,
                    $"{pause.At:HH:mm:ss} {(pause.Source == PauseSource.Network ? "network" : "sound card")} {pause.Ms:F0} ms")));
        }
    }
}
