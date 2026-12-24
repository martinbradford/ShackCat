namespace ScuLan101.Server;

/// <summary>
/// Leaves out the packets that the Pico made before anyone was listening. It starts well before
/// this server, keeps the first few packets and drops the rest, so the gap in the numbers only
/// shows once the port is open and the kept ones have been read.
/// </summary>
internal sealed class StartUpLosses
{
    /// <summary>The Pico sends something at least every 5 s, which shows any such gap.</summary>
    public static readonly TimeSpan Period = TimeSpan.FromSeconds(6);

    private long _before;

    /// <summary>The packets lost since then, given all those missed since the port was opened.</summary>
    public long LostSince(long missed, TimeSpan sinceOpened)
    {
        if (sinceOpened < Period)
        {
            _before = missed;
        }

        return missed - _before;
    }
}
