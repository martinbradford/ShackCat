using System.Diagnostics;
using System.Globalization;
using System.IO.Ports;

namespace ScuLan101.Server;

/// <summary>What the radio last reported. RadioOn is false when CAT goes unanswered.</summary>
internal sealed record RadioStatus(bool RadioOn, long VfoA, long VfoB, string Mode, int Meter, bool Transmitting, double ReplyMs)
{
    public static readonly RadioStatus Off = new(false, 0, 0, "", 0, false, 0);
}

/// <summary>
/// Owns the radio's CAT port. Polls status, and offers network clients a few typed
/// operations: read or set VFO A and the mode. No raw client text reaches the radio,
/// and nothing here sends a command that transmits.
/// </summary>
internal sealed class CatLink : BackgroundService
{
    // FTdx101D receive range.
    private const long MinimumHertz = 30_000;
    private const long MaximumHertz = 75_000_000;

    private readonly ServerSettings _settings;
    private readonly ILogger<CatLink> _logger;
    private volatile RadioStatus _status = RadioStatus.Off;
    private readonly Lock _portLock = new();
    private SerialPort? _port;
    private double _lastReplyMs;

    public CatLink(ServerSettings settings, ILogger<CatLink> logger)
    {
        _settings = settings;
        _logger = logger;
    }

    public RadioStatus Status => _status;

    /// <summary>Returns false when the radio doesn't answer.</summary>
    public bool TryGetFrequency(out long hertz)
    {
        long value = 0;
        bool answered = TryUsePort(port => value = ReadNumber(port, "FA"));
        hertz = value;
        return answered;
    }

    /// <summary>Sets VFO A, then reads it back: the radio sends no reply to a set command.</summary>
    public bool TrySetFrequency(long hertz)
    {
        if (hertz is < MinimumHertz or > MaximumHertz)
        {
            return false;
        }

        long actual = 0;
        return TryUsePort(port =>
        {
            port.Write(string.Create(CultureInfo.InvariantCulture, $"FA{hertz:D9};"));
            actual = ReadNumber(port, "FA");
        }) && actual == hertz;
    }

    /// <summary>The mode is the radio's own one-character code, as in the MD command.</summary>
    public bool TryGetMode(out char code)
    {
        char value = '\0';
        bool answered = TryUsePort(port => value = Query(port, "MD0")[0]);
        code = value;
        return answered;
    }

    public bool TrySetMode(char code)
    {
        if (!"123456789ABCDEF".Contains(code))
        {
            return false;
        }

        char actual = '\0';
        return TryUsePort(port =>
        {
            port.Write($"MD0{code};");
            actual = Query(port, "MD0")[0];
        }) && actual == code;
    }

    private bool TryUsePort(Action<SerialPort> action)
    {
        lock (_portLock)
        {
            if (_port is null)
            {
                return false;
            }

            try
            {
                action(_port);
                return true;
            }
            catch (Exception ex) when (ex is TimeoutException or FormatException or IOException or InvalidOperationException)
            {
                return false;
            }
        }
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_settings.CatPort is null)
        {
            _logger.LogWarning("SCULAN101_CAT_PORT is not set: no CAT.");
            return Task.CompletedTask;
        }

        return Task.Factory.StartNew(() => Run(_settings.CatPort, stoppingToken), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private void Run(string path, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                PollUntilError(path, stop);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                _logger.LogWarning("CAT stopped: {Message}. Retrying.", ex.Message);
            }

            _status = RadioStatus.Off;
            stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(2));
        }
    }

    private void PollUntilError(string path, CancellationToken stop)
    {
        string device = File.ResolveLinkTarget(path, true)?.FullName ?? path;
        RefuseKeyingPort(device);

        // The radio's CAT RTS option makes it ignore CAT unless RTS is raised.
        using SerialPort port = new(device, _settings.CatBaud, Parity.None, 8, StopBits.One)
        {
            RtsEnable = true,
            DtrEnable = true,
            ReadTimeout = 300,
            WriteTimeout = 300,
            NewLine = ";",
        };
        port.Open();
        lock (_portLock)
        {
            _port = port;
        }

        try
        {
            while (!stop.IsCancellationRequested)
            {
                lock (_portLock)
                {
                    _status = ReadStatus(port);
                }

                stop.WaitHandle.WaitOne(100);
            }
        }
        finally
        {
            lock (_portLock)
            {
                _port = null;
            }
        }
    }

    private RadioStatus ReadStatus(SerialPort port)
    {
        try
        {
            long vfoA = ReadNumber(port, "FA");
            long vfoB = ReadNumber(port, "FB");
            string mode = ModeName(Query(port, "MD0"));
            int meter = (int)ReadNumber(port, "SM0");
            bool transmitting = Query(port, "TX") != "0";
            return new RadioStatus(true, vfoA, vfoB, mode, meter, transmitting, _lastReplyMs);
        }
        catch (Exception ex) when (ex is TimeoutException or FormatException)
        {
            return RadioStatus.Off;
        }
    }

    /// <summary>Opening a port raises RTS and DTR, which on the Standard port can key the radio.</summary>
    private static void RefuseKeyingPort(string device)
    {
        string description = $"/sys/class/tty/{Path.GetFileName(device)}/device/../interface";
        if (File.Exists(description) && File.ReadAllText(description).Contains("Standard", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"{device} is the Standard (PTT/keying) port, not the Enhanced (CAT) port");
        }
    }

    private static long ReadNumber(SerialPort port, string command)
    {
        return long.Parse(QueryRaw(port, command, out _), NumberStyles.None, CultureInfo.InvariantCulture);
    }

    private string Query(SerialPort port, string command)
    {
        string reply = QueryRaw(port, command, out double milliseconds);
        _lastReplyMs = milliseconds;
        return reply;
    }

    private static string QueryRaw(SerialPort port, string command, out double milliseconds)
    {
        port.DiscardInBuffer();
        long start = Stopwatch.GetTimestamp();
        port.Write(command + ";");
        string reply = port.ReadLine();
        milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        return reply.Length > command.Length && reply.StartsWith(command, StringComparison.Ordinal)
            ? reply[command.Length..]
            : throw new FormatException($"Unexpected reply to {command}: {reply}");
    }

    private static string ModeName(string code)
    {
        return code switch
        {
            "1" => "LSB",
            "2" => "USB",
            "3" => "CW-U",
            "4" => "FM",
            "5" => "AM",
            "6" => "RTTY-L",
            "7" => "CW-L",
            "8" => "DATA-L",
            "9" => "RTTY-U",
            "A" => "DATA-FM",
            "B" => "FM-N",
            "C" => "DATA-U",
            "D" => "AM-N",
            "E" => "PSK",
            "F" => "DATA-FM-N",
            _ => $"mode {code}",
        };
    }
}
