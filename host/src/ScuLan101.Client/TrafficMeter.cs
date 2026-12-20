using System.Diagnostics;

namespace ScuLan101.Client;

/// <summary>Measures how much of the network one audio stream uses, in one direction.</summary>
internal sealed class TrafficMeter
{
    /// <summary>The IP and UDP headers around each packet.</summary>
    public const int UdpOverhead = 28;

    /// <summary>The IP, TCP and WebSocket headers around each block, when each has its own packet.</summary>
    public const int TcpOverhead = 44;

    private static readonly TimeSpan _period = TimeSpan.FromSeconds(2);

    private long _bytes;
    private long _since = Stopwatch.GetTimestamp();

    /// <summary>The average over the last couple of seconds.</summary>
    public double MegabitsPerSecond { get; private set; }

    public void Add(int bytes)
    {
        Interlocked.Add(ref _bytes, bytes);
    }

    /// <summary>Call this now and then, from one thread, to bring the average up to date.</summary>
    public void Update()
    {
        TimeSpan elapsed = Stopwatch.GetElapsedTime(_since);
        if (elapsed >= _period)
        {
            _since = Stopwatch.GetTimestamp();
            MegabitsPerSecond = Interlocked.Exchange(ref _bytes, 0) * 8 / elapsed.TotalSeconds / 1e6;
        }
    }
}
