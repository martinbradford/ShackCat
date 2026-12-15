using System.Net;
using System.Net.Sockets;
using System.Text;
using ScuLan101.Protocol;

namespace ScuLan101.Server;

/// <summary>
/// The radio's own CAT language over TCP, as if each program had the radio's COM port to
/// itself. Every command is checked by <see cref="CatCommand"/>, each answer goes only to the
/// program that asked, and <see cref="TransmitControl"/> decides on requests to transmit.
/// </summary>
internal sealed class RawCatServer : BackgroundService
{
    private readonly int _listenPort;
    private readonly CatLink _cat;
    private readonly TransmitControl _transmit;
    private readonly ClientList _clients;
    private readonly ILogger<RawCatServer> _logger;

    public RawCatServer(ServerSettings settings, CatLink cat, TransmitControl transmit, ClientList clients,
        ILogger<RawCatServer> logger)
    {
        _listenPort = settings.RawCatPort;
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
            _ = ServeAsync(client, stoppingToken);
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken stop)
    {
        using TcpClient owned = client;
        IPEndPoint? remote = client.Client.RemoteEndPoint as IPEndPoint;
        using ClientList.Connection? connection = _clients.Open(remote?.Address, ClientList.Connection.RawCat, stop);
        if (connection is null)
        {
            return;
        }

        _logger.LogInformation("Raw CAT client connected: {Remote}", remote);
        HashSet<string> refusals = [];
        try
        {
            client.NoDelay = true;
            using NetworkStream stream = client.GetStream();
            byte[] data = new byte[1024];
            StringBuilder pending = new();
            int length;
            while ((length = await stream.ReadAsync(data, connection.Stopping)) > 0)
            {
                foreach (char c in Encoding.Latin1.GetString(data, 0, length))
                {
                    if (c != ';')
                    {
                        pending.Append(c);
                        continue;
                    }

                    connection.Stopping.ThrowIfCancellationRequested();
                    string command = CatCommand.Normalise(pending.ToString());
                    pending.Clear();

                    // A web page can make a browser post to this port, so hang up on anything like HTTP.
                    if (command.Contains("HTTP/", StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }

                    string reply = Answer(command, connection.Id, remote?.Address);
                    if (reply == CatCommand.Rejected && refusals.Count < 20 && refusals.Add(command))
                    {
                        _logger.LogInformation("Raw CAT {Remote}: {Command} refused", remote,
                            string.Concat(command.Take(CatCommand.MaximumLength).Select(x => char.IsControl(x) ? ' ' : x)));
                    }

                    if (reply.Length > 0)
                    {
                        await stream.WriteAsync(Encoding.Latin1.GetBytes(reply), connection.Stopping);
                    }
                }

                if (pending.Length > CatCommand.MaximumLength * 2)
                {
                    return;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
        {
            // The client went away, or must go.
        }
        finally
        {
            _transmit.ReleaseNow(connection.Id, "the program that keyed it disconnected");
            _logger.LogInformation("Raw CAT client disconnected: {Remote}", remote);
        }
    }

    /// <summary>
    /// Returns the answer with its semicolon. It is empty after a setting, as on the radio's
    /// own port, and when the radio is off.
    /// </summary>
    private string Answer(string command, Guid client, IPAddress? remote)
    {
        switch (CatCommand.Classify(command))
        {
            case CatAction.Read:
                return _cat.Exchange(command);
            case CatAction.SetAnytime:
                return _transmit.Keyed && command.StartsWith("PC", StringComparison.Ordinal)
                    && (!int.TryParse(command.AsSpan(2), out int watts) || watts > _transmit.MaximumWatts)
                    ? CatCommand.Rejected
                    : _cat.Exchange(command);
            case CatAction.SetWhileIdle:
                _transmit.WaitForTail();
                return _transmit.WhileIdle(() => _cat.Exchange(command)) ?? CatCommand.Rejected;
            case CatAction.Key:
                return _transmit.TryKey(client, remote) ? "" : CatCommand.Rejected;
            case CatAction.Unkey:
                _transmit.Release(client);
                return "";
            case CatAction.ReadTransmit:
                RadioStatus status = _cat.Status;
                return !status.RadioOn ? ""
                    : _transmit.Requested ? "TX1;"
                    : status.Transmitting && !_transmit.Keyed ? "TX2;"
                    : "TX0;";
            case CatAction.SwitchOn:
                // Programs send this twice, as the manual says. The first one does it all here.
                return MayUsePower(remote) && (_cat.Status.RadioOn || _cat.TrySwitchOn() is null) ? "" : CatCommand.Rejected;
            case CatAction.SwitchOff:
                return MayUsePower(remote) && _transmit.TrySwitchRadioOff() is null ? "" : CatCommand.Rejected;
            case CatAction.AutomaticReportsOff:
                return "";
            case CatAction.ReadAutomaticReports:
                return "AI0;";
            default:
                return CatCommand.Rejected;
        }
    }

    private bool MayUsePower(IPAddress? remote)
    {
        return _clients.LevelOf(remote) == AccessLevel.Full;
    }
}
