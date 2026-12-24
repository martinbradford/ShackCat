using System.Net.Sockets;

namespace ScuLan101.Server;

/// <summary>
/// Notices a connection that died without closing, as one over a mobile link can. Without
/// this the Pi kept such a connection open for many minutes, and with it any transmission
/// that it had keyed.
/// </summary>
internal static class KeepAlive
{
    // Quiet for 5 s, then a probe every second: 5 unanswered probes end it, about 10 s in all.
    private const int IdleSeconds = 5;
    private const int IntervalSeconds = 1;
    private const int Probes = 5;

    // Probes go only while nothing is waiting to be sent. A connection the radio's reports are
    // sent over is seldom quiet, and unanswered data is otherwise retried for about 15 minutes.
    private const int UnansweredMilliseconds = 10_000;

    // IPPROTO_TCP and TCP_USER_TIMEOUT on Linux, which .NET has no names for.
    private const int TcpLevel = 6;
    private const int UserTimeout = 18;

    public static void Watch(Socket socket)
    {
        socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
        socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, IdleSeconds);
        socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, IntervalSeconds);
        socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, Probes);
        if (OperatingSystem.IsLinux())
        {
            socket.SetRawSocketOption(TcpLevel, UserTimeout, BitConverter.GetBytes(UnansweredMilliseconds));
        }
    }
}
