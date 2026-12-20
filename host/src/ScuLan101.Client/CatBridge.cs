using System.Diagnostics;
using System.IO.Ports;
using System.Net.Sockets;
using System.Text;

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
    private static readonly TimeSpan _absentAfter = TimeSpan.FromSeconds(5);

    private volatile string _state = "Starting";
    private volatile bool _reportsWanted;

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
                await JoinAsync(stop).ConfigureAwait(false);
                _state = "The Pi closed the connection, retrying";
            }
            catch (UnauthorizedAccessException)
            {
                _state = $"{_portName} is in use by another program";
            }
            catch (Exception ex) when (ex is IOException or SocketException or InvalidOperationException or ArgumentException or OperationCanceledException)
            {
                _state = ex is OperationCanceledException ? "The Pi didn't answer, retrying" : $"{ex.Message} Retrying";
            }

            await Task.Delay(2000, stop).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        _state = "Off";
    }

    private async Task JoinAsync(CancellationToken stop)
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

        // Waiting to read a serial port can't always be cancelled. Closing it ends the wait.
        Task toPi = CarryCommandsAsync(port.BaseStream, network, end.Token);
        Task toProgram = CarryAnswersAsync(network, port, end.Token);
        Task first = await Task.WhenAny(toPi, toProgram, Task.Delay(Timeout.Infinite, end.Token)).ConfigureAwait(false);
        await end.CancelAsync().ConfigureAwait(false);
        pi.Close();
        port.Close();
        _ = Task.WhenAll(toPi, toProgram).ContinueWith(task => task.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        await first.ConfigureAwait(false);
    }

    private async Task CarryCommandsAsync(Stream program, NetworkStream pi, CancellationToken stop)
    {
        byte[] data = new byte[1024];
        StringBuilder command = new();
        int length;
        while ((length = await program.ReadAsync(data, stop).ConfigureAwait(false)) > 0)
        {
            foreach (byte value in data.AsSpan(0, length))
            {
                if (value != ';')
                {
                    // Only the start matters, and a program at the wrong speed may never send a semicolon.
                    if (command.Length < 10)
                    {
                        command.Append((char)value);
                    }

                    continue;
                }

                string complete = command.ToString().Trim().ToUpperInvariant();
                command.Clear();
                _reportsWanted = complete == "AI1" || (_reportsWanted && complete != "AI0");
            }

            await pi.WriteAsync(data.AsMemory(0, length), stop).ConfigureAwait(false);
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
