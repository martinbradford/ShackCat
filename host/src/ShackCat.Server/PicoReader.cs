using System.IO.Ports;
using YaesuAccScope;

namespace ShackCat.Server;

/// <summary>Reads the Pico's packets from a port, whichever link carries them. The calls come on its own thread.</summary>
internal interface IPicoReader : IDisposable
{
    /// <summary>Packets lost on the way, from gaps in their numbers. Includes the damaged ones.</summary>
    long PacketsMissed { get; }

    /// <summary>Packets that arrived damaged and were thrown away, or null if the link checks its own data.</summary>
    long? PacketsDamaged { get; }

    AccStatus? LastStatus { get; }

    /// <summary>Opens the port. Throws if it can't.</summary>
    void Start();
}

/// <summary>What to do with what a reader finds. <see cref="Failed"/> means that it has stopped.</summary>
internal sealed record PicoEvents(Action<AccFrame> Frame, Action<AccStatus> Status, Action<Exception> Failed);

/// <summary>The Pico's USB port, read by Colin MM5AGM's library.</summary>
internal sealed class UsbPicoReader : IPicoReader
{
    private readonly AccSerialReader _reader;

    public UsbPicoReader(string port, PicoEvents events)
    {
        _reader = new AccSerialReader(port);
        _reader.FrameReceived += (_, e) => events.Frame(e.Frame);
        _reader.StatusReceived += (_, e) => events.Status(e.Status);
        _reader.Failed += (_, exception) => events.Failed(exception);
    }

    public long PacketsMissed => _reader.PacketsMissed;

    public long? PacketsDamaged => null;

    public AccStatus? LastStatus => _reader.LastStatus;

    public void Start()
    {
        _reader.Start();
    }

    public void Dispose()
    {
        _reader.Dispose();
    }
}

/// <summary>
/// The serial link on the GPIO header, at 2 Mbaud with RTS/CTS. The Pico sends only while it
/// hears from us once a second. Colin MM5AGM's library decodes what passes the check.
/// </summary>
internal sealed class SerialPicoReader(string port, PicoEvents events) : IPicoReader
{
    private const int Baud = 2_000_000;
    private const int ReadTimeoutMilliseconds = 500;
    private const int GreetingMilliseconds = 1000;
    private static readonly byte[] _weAreHere = "k"u8.ToArray();

    private readonly PicoPacketCheck _check = new();
    private readonly AccPacketReader _packets = new();
    private readonly AccRadioSettler _radio = new();
    private SerialPort? _port;
    private Thread? _thread;
    private volatile bool _stopping;

    public long PacketsMissed => _packets.PacketsMissed;

    public long? PacketsDamaged => _check.Damaged;

    public AccStatus? LastStatus { get; private set; }

    public void Start()
    {
        SerialPort opened = new(port, Baud)
        {
            Handshake = Handshake.RequestToSend,
            ReadTimeout = ReadTimeoutMilliseconds,
            WriteTimeout = ReadTimeoutMilliseconds,
        };
        try
        {
            opened.Open();
        }
        catch
        {
            opened.Dispose();
            throw;
        }

        _port = opened;
        _thread = new Thread(() => Run(opened)) { IsBackground = true, Name = "Pico serial link" };
        _thread.Start();
    }

    public void Dispose()
    {
        _stopping = true;
        _thread?.Join(2 * ReadTimeoutMilliseconds + 500);
        Close();
    }

    private void Run(SerialPort opened)
    {
        byte[] buffer = new byte[16 * 1024];
        long? greeted = null;
        try
        {
            Stream stream = opened.BaseStream;
            while (!_stopping)
            {
                long now = Environment.TickCount64;
                if (greeted is null || now - greeted >= GreetingMilliseconds)
                {
                    greeted = now;
                    // With nobody ready at the other end, the byte would stay in the queue and
                    // could hold up closing the port.
                    if (opened.CtsHolding)
                    {
                        stream.Write(_weAreHere);
                    }
                }

                int count;
                try
                {
                    count = stream.Read(buffer, 0, buffer.Length);
                }
                catch (TimeoutException)
                {
                    continue;
                }

                _check.Feed(buffer.AsSpan(0, count), packet =>
                {
                    foreach (AccPacket whole in _packets.Feed(packet))
                    {
                        Handle(whole);
                    }
                });
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException
            or OperationCanceledException or TimeoutException)
        {
            if (!_stopping)
            {
                events.Failed(ex);
            }
        }
    }

    private void Handle(AccPacket packet)
    {
        if (packet.Type == AccPacketType.Status)
        {
            if (AccStatus.Parse(packet.Text) is AccStatus status)
            {
                LastStatus = status;
                events.Status(status);
            }

            return;
        }

        // As the library's own reader does: one odd frame mustn't change the radio.
        if (AccFrame.TryParse(packet.Payload, out AccFrame? frame) && frame is not null)
        {
            AccRadio radio = _radio.Settle(frame.Radio);
            events.Frame(radio == frame.Radio ? frame : AccFrame.Parse(packet.Payload, radio));
        }
    }

    private void Close()
    {
        try
        {
            if (_port is { IsOpen: true })
            {
                _port.DiscardOutBuffer();
            }

            _port?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            // The port has gone, which is what was wanted.
        }

        _port = null;
    }
}
