using System.Diagnostics;
using System.IO.Ports;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;

namespace ScuLan101.Client;

/// <summary>
/// Joins a COM port on this PC to the radio's CAT port through the Pi. With a pair of virtual
/// COM ports, this holds one end and a radio program opens the other, as if it were the
/// radio's own port. The Pi checks every command.
/// </summary>
/// <remarks>
/// A program switches the radio's reports (Auto Information) on once, when it starts, and can't
/// see that the network or the Pi has been away. So this asks for them again after a break.
/// </remarks>
internal sealed class CatBridge
{
    private static readonly TimeSpan _connectLimit = TimeSpan.FromSeconds(5);

    private readonly string _portName;
    private readonly string _host;
    private readonly int _piPort;
    private static readonly byte[] _reportsOn = "AI1;"u8.ToArray();
    private static readonly byte[] _reportsOff = "AI0;"u8.ToArray();

    // Longer than any CAT command; a longer one is cut short, and the Pi refuses it.
    private const int MaximumCommandLength = 64;
    private static readonly TimeSpan _absentAfter = TimeSpan.FromSeconds(5);

    private volatile string _state = "Starting";
    private volatile bool _reportsWanted;
    private bool _joinedOnce;

    /// <param name="reportsWanted">True if the program asked the last bridge on this COM port for reports.</param>
    public CatBridge(string portName, string host, int piPort, bool reportsWanted)
    {
        _reportsWanted = reportsWanted;
        _portName = portName;
        _host = host;
        _piPort = piPort;
    }

    public string State => _state;
    public string PortName => _portName;
    public bool ReportsWanted => _reportsWanted;

    public bool Joins(string portName, string host, int piPort)
    {
        return portName == _portName && host == _host && piPort == _piPort;
    }

    public async Task RunAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await HoldPortAsync(stop).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException)
            {
                _state = $"{_portName} is in use by another program";
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException)
            {
                _state = $"{ex.Message} Retrying";
            }

            await Task.Delay(2000, stop).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        _state = "Off";
    }

    /// <summary>
    /// Holds the COM port open for as long as it works, and joins it to the Pi again after each
    /// break. Holding it through a break keeps what the program sends meanwhile: a release sent
    /// then was lost when the port was closed, and the radio stayed on air.
    /// </summary>
    private async Task HoldPortAsync(CancellationToken stop)
    {
        // A virtual port ignores the speed, but the raised lines tell the program that something is there.
        using SerialPort port = new(_portName, 38400, Parity.None, 8, StopBits.One)
        {
            DtrEnable = true,
            RtsEnable = true,
            WriteTimeout = 1000,
        };
        port.Open();
        port.DiscardInBuffer();
        Channel<string> commands = Channel.CreateBounded<string>(
            new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
        using CancellationTokenSource portEnd = CancellationTokenSource.CreateLinkedTokenSource(stop);
        Task reading = ReadCommandsAsync(port.BaseStream, commands.Writer, portEnd.Token);
        try
        {
            bool first = true;
            while (!stop.IsCancellationRequested && !reading.IsCompleted)
            {
                if (!first)
                {
                    await Task.WhenAny(reading, Task.Delay(2000, stop)).ConfigureAwait(false);
                }

                first = false;
                try
                {
                    await JoinAsync(port, commands.Reader, reading, _joinedOnce, stop).ConfigureAwait(false);
                    _state = "The Pi closed the connection, retrying";
                }
                catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
                {
                    _state = ex is OperationCanceledException ? "The Pi didn't answer, retrying" : $"{ex.Message} Retrying";
                }
            }
        }
        finally
        {
            // Waiting to read a serial port can't always be cancelled. Closing it ends the wait.
            await portEnd.CancelAsync().ConfigureAwait(false);
            port.Close();
            _ = reading.ContinueWith(task => task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }

        // A port that failed says why.
        await reading.ConfigureAwait(false);
    }

    private async Task JoinAsync(SerialPort port, ChannelReader<string> commands, Task reading, bool again, CancellationToken stop)
    {
        using TcpClient pi = new() { NoDelay = true };
        using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(stop))
        {
            limit.CancelAfter(_connectLimit);
            await pi.ConnectAsync(_host, _piPort, limit.Token).ConfigureAwait(false);
        }

        pi.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
        pi.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 10);
        pi.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 2);
        NetworkStream network = pi.GetStream();
        _state = $"{_portName} is connected to the Pi";
        using CancellationTokenSource end = CancellationTokenSource.CreateLinkedTokenSource(stop);

        if (_reportsWanted)
        {
            await network.WriteAsync(_reportsOn, end.Token).ConfigureAwait(false);
        }

        // What the program sent before the first join goes on, as it would have from the port's
        // buffer. After a break it is out of date, except a release: the radio may still be
        // transmitting for it. A late request to transmit is never passed on.
        _joinedOnce = true;
        foreach (string command in TakeWaiting(commands, again))
        {
            await network.WriteAsync(Encoding.ASCII.GetBytes(command), end.Token).ConfigureAwait(false);
        }

        Task toPi = CarryCommandsAsync(commands, network, end.Token);
        Task toProgram = CarryAnswersAsync(network, port, end.Token);
        Task first = await Task.WhenAny(toPi, toProgram, reading).ConfigureAwait(false);
        await end.CancelAsync().ConfigureAwait(false);
        pi.Close();
        _ = Task.WhenAll(toPi, toProgram).ContinueWith(task => task.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        if (first != reading)
        {
            await first.ConfigureAwait(false);
        }
    }

    /// <summary>Empties the commands kept while the Pi wasn't joined, and returns those still worth sending.</summary>
    private static List<string> TakeWaiting(ChannelReader<string> commands, bool afterBreak)
    {
        List<string> kept = [];
        bool release = false;
        while (commands.TryRead(out string? command))
        {
            string name = command.TrimEnd(';').Trim().ToUpperInvariant();
            release = name == "TX0" || (release && name != "TX1");
            if (!afterBreak && name is not ("TX0" or "TX1"))
            {
                kept.Add(command);
            }
        }

        if (release)
        {
            kept.Add("TX0;");
        }

        return kept;
    }

    /// <summary>Reads the program's commands for as long as the port is open, whether or not the Pi is there.</summary>
    private async Task ReadCommandsAsync(Stream program, ChannelWriter<string> commands, CancellationToken stop)
    {
        byte[] data = new byte[1024];
        StringBuilder command = new();
        int length;
        try
        {
            while ((length = await program.ReadAsync(data, stop).ConfigureAwait(false)) > 0)
            {
                foreach (byte value in data.AsSpan(0, length))
                {
                    if (value != ';')
                    {
                        // A program at the wrong speed may never send a semicolon.
                        if (command.Length < MaximumCommandLength)
                        {
                            command.Append((char)value);
                        }

                        continue;
                    }

                    string complete = command.ToString();
                    command.Clear();
                    string name = complete.Trim().ToUpperInvariant();
                    _reportsWanted = name == "AI1" || (_reportsWanted && name != "AI0");
                    commands.TryWrite(complete + ";");
                }
            }
        }
        finally
        {
            commands.TryComplete();
        }
    }

    private static async Task CarryCommandsAsync(ChannelReader<string> commands, NetworkStream pi, CancellationToken stop)
    {
        while (await commands.WaitToReadAsync(stop).ConfigureAwait(false))
        {
            while (commands.TryRead(out string? command))
            {
                await pi.WriteAsync(Encoding.ASCII.GetBytes(command), stop).ConfigureAwait(false);
            }
        }
    }

    private async Task CarryAnswersAsync(NetworkStream pi, SerialPort program, CancellationToken stop)
    {
        byte[] data = new byte[1024];
        long unreadSince = 0;
        int length;
        while ((length = await pi.ReadAsync(data, stop).ConfigureAwait(false)) > 0)
        {
            try
            {
                // Not WriteAsync, which would wait for ever when nothing reads the other end.
                await Task.Run(() => program.Write(data, 0, length), stop).ConfigureAwait(false);
                unreadSince = 0;
            }
            catch (TimeoutException)
            {
                // No program has the other end open, so nobody misses this answer. If it was
                // closed without switching its reports off, they would pile up.
                unreadSince = unreadSince == 0 ? Stopwatch.GetTimestamp() : unreadSince;
                if (_reportsWanted && Stopwatch.GetElapsedTime(unreadSince) > _absentAfter)
                {
                    _reportsWanted = false;
                    await pi.WriteAsync(_reportsOff, stop).ConfigureAwait(false);
                }
            }
        }
    }
}
