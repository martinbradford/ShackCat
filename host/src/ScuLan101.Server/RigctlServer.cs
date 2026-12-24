using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ScuLan101.Server;

/// <summary>
/// The part of Hamlib's rigctld network protocol that WSJT-X and similar programs need:
/// VFO A frequency and mode. <see cref="TransmitControl"/> decides on requests to transmit.
/// </summary>
internal sealed class RigctlServer : BackgroundService
{
    private const string Route = "rigctl";
    private const string Ok = "RPRT 0\n";
    private const string InvalidParameter = "RPRT -1\n";
    private const string NotImplemented = "RPRT -4\n";
    private const string RadioTimeout = "RPRT -5\n";
    private const string Rejected = "RPRT -9\n";
    private const int MaximumLineLength = 200;

    private static readonly (char Code, string Name)[] Modes =
    [
        ('1', "LSB"), ('2', "USB"), ('3', "CW"), ('4', "FM"), ('5', "AM"),
        ('6', "RTTY"), ('7', "CWR"), ('8', "PKTLSB"), ('9', "RTTYR"), ('A', "PKTFM"),
        ('B', "FMN"), ('C', "PKTUSB"), ('D', "AMN"), ('E', "PSK"), ('F', "PKTFMN"),
    ];

    // Capabilities in rigctld protocol version 1. 0x1dbf is the set of modes above. Programs read
    // this only once, so it offers transmit even while the lock is on.
    private const string DumpState =
        "1\n2\n0\n" +
        "30000.000000 75000000.000000 0x1dbf -1 -1 0x1 0x0\n0 0 0 0 0 0 0\n" +
        "1800000.000000 54000000.000000 0x1dbf 5000 100000 0x1 0x0\n" +
        "0 0 0 0 0 0 0\n" +
        "0x1dbf 1\n0 0\n" +
        "0x1dbf 3000\n0 0\n" +
        "0\n0\n0\n0\n0\n0\n0x0\n0x0\n0x0\n0x0\n0x0\n0x0\n" +
        "vfo_ops=0x0\nptt_type=0x1\ntargetable_vfo=0x0\n" +
        "has_set_vfo=1\nhas_get_vfo=1\nhas_set_freq=1\nhas_get_freq=1\ntimeout=1000\ndone\n";

    private readonly int _listenPort;
    private readonly CatLink _cat;
    private readonly TransmitControl _transmit;
    private readonly ClientList _clients;
    private readonly ILogger<RigctlServer> _logger;

    public RigctlServer(ServerSettings settings, CatLink cat, TransmitControl transmit, ClientList clients,
        ILogger<RigctlServer> logger)
    {
        _listenPort = settings.RigctlPort;
        _cat = cat;
        _transmit = transmit;
        _clients = clients;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using TcpListener listener = new(IPAddress.Any, _listenPort);
        listener.Start();
        while (!stoppingToken.IsCancellationRequested)
        {
            TcpClient client = await listener.AcceptTcpClientAsync(stoppingToken);

            // On another thread: a program that sends without a pause would hold up this one.
            _ = Task.Run(() => ServeAsync(client, stoppingToken), CancellationToken.None);
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken stop)
    {
        using TcpClient owned = client;
        IPEndPoint? remote = client.Client.RemoteEndPoint as IPEndPoint;
        using ClientList.Connection? connection = _clients.Open(remote?.Address, ClientList.Connection.Cat, stop);
        if (connection is null)
        {
            return;
        }

        Guid id = connection.Id;
        stop = connection.Stopping;
        _logger.LogInformation("CAT client connected: {Remote}", remote);
        try
        {
            client.NoDelay = true;
            KeepAlive.Watch(client.Client);
            using NetworkStream stream = client.GetStream();
            using StreamReader reader = new(stream, Encoding.ASCII);
            while (await reader.ReadLineAsync(stop) is string line)
            {
                string? reply = line.Length > MaximumLineLength ? null : Answer(line.Trim(), id, remote?.Address);
                if (reply is null)
                {
                    break;
                }

                await stream.WriteAsync(Encoding.ASCII.GetBytes(reply), stop);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
        {
            // The client went away, or the server is stopping.
        }
        finally
        {
            _transmit.ReleaseNow(id, "the program that keyed it disconnected");
        }

        _logger.LogInformation("CAT client disconnected: {Remote}", remote);
    }

    /// <summary>Returns the reply, or null to hang up.</summary>
    private string? Answer(string line, Guid client, IPAddress? remote)
    {
        // A web page can make a browser post to this port, so hang up on anything like HTTP.
        if (line.Contains("HTTP/", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return "";
        }

        string argument = parts.Length > 1 ? parts[1] : "";
        switch (parts[0])
        {
            case "f" or "\\get_freq":
                return _cat.TryGetFrequency(out long hertz) ? $"{hertz}\n" : RadioTimeout;
            case "F" or "\\set_freq":
                return SetFrequency(argument);
            case "m" or "\\get_mode":
                return _cat.TryGetMode(out char code) ? $"{ModeName(code)}\n3000\n" : RadioTimeout;
            case "M" or "\\set_mode":
                return SetMode(argument);
            case "v" or "\\get_vfo":
                return "VFOA\n";
            case "V" or "\\set_vfo":
                return argument is "VFOA" or "Main" or "MainA" or "currVFO" ? Ok : InvalidParameter;
            case "s" or "\\get_split_vfo":
                return "0\nVFOA\n";
            case "S" or "\\set_split_vfo":
                return argument == "0" ? Ok : NotImplemented;
            case "t" or "\\get_ptt":
                // The polled status is up to 100 ms old, too late for a program that has just keyed.
                return _transmit.Requested || (_cat.Status.Transmitting && !_transmit.Keyed) ? "1\n" : "0\n";
            case "T" or "\\set_ptt":
                return SetTransmit(argument, client, remote);
            case "\\chk_vfo":
                return "0\n";
            case "\\dump_state":
                return DumpState;
            case "\\get_powerstat":
                return _cat.Status.RadioOn ? "1\n" : "0\n";
            case "\\get_lock_mode":
                // Hamlib silently skips mode changes unless it is told the mode isn't locked.
                // It also waits for a second line, and stalls for 20 seconds without one.
                return "0\n" + Ok;
            case "q" or "Q" or "\\quit":
                return null;
            default:
                return NotImplemented;
        }
    }

    private string SetFrequency(string argument)
    {
        _transmit.WaitForTail();
        // Hamlib sends hertz with a decimal fraction, such as 14074000.000000.
        if (!double.TryParse(argument, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double hertz)
            || hertz > int.MaxValue)
        {
            return InvalidParameter;
        }

        return _cat.TrySetFrequency((long)Math.Round(hertz)) ? Ok : Rejected;
    }

    private string SetMode(string argument)
    {
        _transmit.WaitForTail();
        foreach ((char code, string name) in Modes)
        {
            if (name == argument)
            {
                return _cat.TrySetMode(code) ? Ok : Rejected;
            }
        }

        return InvalidParameter;
    }

    private string SetTransmit(string argument, Guid client, IPAddress? remote)
    {
        switch (argument)
        {
            case "0":
                _transmit.Release(client, remote, Route);
                return Ok;
            case "1" or "2" or "3":
                return _transmit.TryKey(client, remote, Route) ? Ok : Rejected;
            default:
                return InvalidParameter;
        }
    }

    private static string ModeName(char code)
    {
        foreach ((char candidate, string name) in Modes)
        {
            if (candidate == code)
            {
                return name;
            }
        }

        return "USB";
    }
}
