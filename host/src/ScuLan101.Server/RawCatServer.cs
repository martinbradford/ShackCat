using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using ScuLan101.Protocol;

namespace ScuLan101.Server;

/// <summary>
/// The radio's own CAT language over TCP, as if each program had the radio's COM port to
/// itself. Every command is checked by <see cref="CatCommand"/>, each answer goes only to the
/// program that asked, and <see cref="TransmitControl"/> decides on requests to transmit.
/// </summary>
internal sealed class RawCatServer : BackgroundService
{
    private const string Route = "raw CAT";
    private readonly int _listenPort;
    private readonly CatLink _cat;
    private readonly TransmitControl _transmit;
    private readonly ClientList _clients;
    private readonly ILogger<RawCatServer> _logger;
    private readonly ConcurrentDictionary<Guid, Session> _sessions = new();

    public RawCatServer(ServerSettings settings, CatLink cat, TransmitControl transmit, ClientList clients,
        ILogger<RawCatServer> logger)
    {
        _listenPort = settings.RawCatPort;
        _cat = cat;
        _transmit = transmit;
        _clients = clients;
        _logger = logger;
        _cat.Reported = Report;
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

    /// <summary>Sends the radio's report to every program that asked for reports.</summary>
    private void Report(string message)
    {
        foreach (Session session in _sessions.Values)
        {
            if (session.Reports)
            {
                session.Send(message);
            }
        }
    }

    private void SetReports(Session session, bool wanted)
    {
        session.Reports = wanted;
        lock (_sessions)
        {
            _cat.ReportsWanted = _sessions.Values.Any(other => other.Reports);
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
        Session session = new(connection, remote?.Address);
        _sessions[connection.Id] = session;
        try
        {
            client.NoDelay = true;
            KeepAlive.Watch(client.Client);
            using NetworkStream stream = client.GetStream();
            Task writing = session.WriteAsync(stream);
            await ReadCommandsAsync(stream, session);
            session.Finish();
            await writing;
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
        {
            // The client went away, or must go.
        }
        finally
        {
            _transmit.ReleaseNow(connection.Id, "the program that keyed it disconnected");
            _sessions.TryRemove(connection.Id, out _);
            SetReports(session, false);
            _logger.LogInformation("Raw CAT client disconnected: {Remote}", remote);
        }
    }

    /// <summary>Returns when the client closes the connection, or sends something that isn't CAT.</summary>
    private async Task ReadCommandsAsync(NetworkStream stream, Session session)
    {
        HashSet<string> refusals = [];
        byte[] data = new byte[1024];
        StringBuilder pending = new();
        int length;
        while ((length = await stream.ReadAsync(data, session.Stopping)) > 0)
        {
            foreach (char c in Encoding.Latin1.GetString(data, 0, length))
            {
                if (c != ';')
                {
                    pending.Append(c);
                    continue;
                }

                session.Stopping.ThrowIfCancellationRequested();
                string command = CatCommand.Normalise(pending.ToString());
                pending.Clear();

                // A web page can make a browser post to this port, so hang up on anything like HTTP.
                if (command.Contains("HTTP/", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                if (!Carry(command, session))
                {
                    session.Send(CatCommand.Rejected);
                    if (refusals.Count < 20 && refusals.Add(command))
                    {
                        _logger.LogInformation("Raw CAT {Remote}: {Command} refused", session.Address,
                            string.Concat(command.Take(CatCommand.MaximumLength).Select(x => char.IsControl(x) ? ' ' : x)));
                    }
                }
            }

            if (pending.Length > CatCommand.MaximumLength * 2)
            {
                return;
            }
        }
    }

    /// <summary>
    /// Carries out a command and sends its answer, if there is one. After a setting, and while
    /// the radio is off, there is none, as on the radio's own port. Returns false to refuse.
    /// </summary>
    private bool Carry(string command, Session session)
    {
        switch (CatCommand.Classify(command))
        {
            case CatAction.Read:
                _cat.Exchange(command, true, session.Send);
                return true;
            case CatAction.SetAnytime:
                if (_transmit.Keyed && command.StartsWith("PC", StringComparison.Ordinal)
                    && (!int.TryParse(command.AsSpan(2), out int watts) || watts > _transmit.MaximumWatts))
                {
                    return false;
                }

                _cat.Exchange(command, false, session.Send);
                return true;
            case CatAction.SetWhileIdle:
                _transmit.WaitForTail();
                return _transmit.TryWhileIdle(() => _cat.Exchange(command, false, session.Send));
            case CatAction.Key:
                return _transmit.TryKey(session.Id, session.Address, Route);
            case CatAction.Unkey:
                _transmit.Release(session.Id, session.Address, Route);
                return true;
            case CatAction.ReadTransmit:
                RadioStatus status = _cat.Status;
                if (status.RadioOn)
                {
                    session.Send(_transmit.Requested ? "TX1;" : status.Transmitting && !_transmit.Keyed ? "TX2;" : "TX0;");
                }

                return true;
            case CatAction.SwitchOn:
                // Programs send this twice, as the manual says. The first one does it all here.
                return MayUsePower(session.Address) && (_cat.Status.RadioOn || _cat.TrySwitchOn() is null);
            case CatAction.SwitchOff:
                return MayUsePower(session.Address) && _transmit.TrySwitchRadioOff() is null;
            case CatAction.AutomaticReportsOn:
                SetReports(session, true);
                return true;
            case CatAction.AutomaticReportsOff:
                SetReports(session, false);
                return true;
            case CatAction.ReadAutomaticReports:
                session.Send(session.Reports ? "AI1;" : "AI0;");
                return true;
            default:
                return false;
        }
    }

    private bool MayUsePower(IPAddress? remote)
    {
        return _clients.LevelOf(remote) == AccessLevel.Full;
    }

    /// <summary>One program's connection. Answers and reports go out in the order they were sent.</summary>
    private sealed class Session
    {
        private const int QueueLength = 2000;

        private readonly ClientList.Connection _connection;
        private readonly Channel<string> _outgoing = Channel.CreateBounded<string>(QueueLength);
        private volatile bool _reports;

        public Session(ClientList.Connection connection, IPAddress? address)
        {
            _connection = connection;
            Address = address;
        }

        public Guid Id => _connection.Id;
        public IPAddress? Address { get; }
        public CancellationToken Stopping => _connection.Stopping;

        public bool Reports
        {
            get => _reports;
            set => _reports = value;
        }

        /// <summary>Never waits. A program that stops reading is cut off instead of missing something.</summary>
        public void Send(string message)
        {
            if (!_outgoing.Writer.TryWrite(message) && !_outgoing.Reader.Completion.IsCompleted)
            {
                // Elsewhere, because this may be called while the CAT port is waiting.
                _ = Task.Run(_connection.End);
            }
        }

        public void Finish()
        {
            _outgoing.Writer.TryComplete();
        }

        public async Task WriteAsync(NetworkStream stream)
        {
            try
            {
                await foreach (string message in _outgoing.Reader.ReadAllAsync(Stopping))
                {
                    await stream.WriteAsync(Encoding.Latin1.GetBytes(message), Stopping);
                }
            }
            catch (IOException)
            {
                // The program has gone, so don't carry out what it still had waiting.
                _connection.End();
                throw;
            }
        }
    }
}
