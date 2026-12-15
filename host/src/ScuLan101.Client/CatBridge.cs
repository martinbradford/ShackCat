using System.IO.Ports;
using System.Net.Sockets;

namespace ScuLan101.Client;

/// <summary>
/// Joins a COM port on this PC to the radio's CAT port through the Pi. With a pair of virtual
/// COM ports, this holds one end and a radio program opens the other, as if it were the
/// radio's own port. The Pi checks every command.
/// </summary>
internal sealed class CatBridge
{
    private static readonly TimeSpan _connectLimit = TimeSpan.FromSeconds(5);

    private readonly string _portName;
    private readonly string _host;
    private readonly int _piPort;
    private volatile string _state = "Starting";

    public CatBridge(string portName, string host, int piPort)
    {
        _portName = portName;
        _host = host;
        _piPort = piPort;
    }

    public string State => _state;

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

        // Waiting to read a serial port can't always be cancelled. Closing it ends the wait.
        Task toPi = CopyAsync(port.BaseStream, network, end.Token);
        Task toProgram = CopyAsync(network, port.BaseStream, end.Token);
        Task first = await Task.WhenAny(toPi, toProgram, Task.Delay(Timeout.Infinite, end.Token)).ConfigureAwait(false);
        await end.CancelAsync().ConfigureAwait(false);
        pi.Close();
        port.Close();
        _ = Task.WhenAll(toPi, toProgram).ContinueWith(task => task.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        await first.ConfigureAwait(false);
    }

    private static async Task CopyAsync(Stream from, Stream to, CancellationToken stop)
    {
        byte[] data = new byte[1024];
        int length;
        while ((length = await from.ReadAsync(data, stop).ConfigureAwait(false)) > 0)
        {
            try
            {
                await to.WriteAsync(data.AsMemory(0, length), stop).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // No program has the other end open, so nobody misses this answer.
            }
        }
    }
}
