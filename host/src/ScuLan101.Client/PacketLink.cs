using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using ScuLan101.Protocol;

namespace ScuLan101.Client;

/// <summary>The two ways audio can travel between the Pi and this PC.</summary>
internal enum AudioLink
{
    Tcp,
    Udp,
}

/// <summary>Opens the client's end of a UDP audio link, from the details the Pi sends over TCP.</summary>
internal static class PacketLink
{
    /// <summary>The clock for packet timestamps, which wraps every 71 minutes.</summary>
    public static uint Microseconds => unchecked((uint)(Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 1_000_000)));

    public static void OfferVersions(ClientWebSocket control)
    {
        control.Options.Proxy = null;
        control.Options.AddSubProtocol(AudioFormats.SilenceSubProtocol);
        control.Options.AddSubProtocol(AudioFormats.SubProtocol);
    }

    /// <summary>An older server would take or send full stereo whatever it was asked for.</summary>
    public static void CheckVersion(ClientWebSocket control)
    {
        if (control.SubProtocol is not (AudioFormats.SubProtocol or AudioFormats.SilenceSubProtocol))
        {
            throw new InvalidDataException("The Pi's software is older than this program: update the Pi.");
        }
    }

    public static async Task<(Socket Socket, ulong Token)> OpenAsync(ClientWebSocket control, string host, CancellationToken stop)
    {
        byte[] message = new byte[8192];
        WebSocketReceiveResult result = await control.ReceiveAsync(message, stop).ConfigureAwait(false);
        string[] offer = Encoding.ASCII.GetString(message, 0, result.Count).Split(' ');
        if (result.MessageType != WebSocketMessageType.Text || offer.Length != 3 || offer[0] != "udp"
            || !int.TryParse(offer[1], NumberStyles.None, CultureInfo.InvariantCulture, out int port)
            || !ulong.TryParse(offer[2], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong token))
        {
            throw new InvalidDataException("The Pi's software doesn't offer UDP audio.");
        }

        Socket socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            await socket.ConnectAsync(host, port, stop).ConfigureAwait(false);
            return (socket, token);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>Completes when the Pi closes the TCP connection, or it fails.</summary>
    public static async Task WaitForCloseAsync(ClientWebSocket control, CancellationToken stop)
    {
        byte[] message = new byte[1024];
        try
        {
            while ((await control.ReceiveAsync(message, stop).ConfigureAwait(false)).MessageType != WebSocketMessageType.Close)
            {
                // Nothing else is expected.
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException)
        {
            // Same outcome as a close.
        }
    }
}
