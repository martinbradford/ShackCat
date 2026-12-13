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
/// Polls the radio over CAT with a fixed set of read-only queries. Nothing from the
/// network reaches the serial port, so this class cannot key or retune the radio.
/// </summary>
internal sealed class CatMonitor : BackgroundService
{
    private readonly ServerSettings _settings;
    private readonly ILogger<CatMonitor> _logger;
    private volatile RadioStatus _status = RadioStatus.Off;
    private double _lastReplyMs;

    public CatMonitor(ServerSettings settings, ILogger<CatMonitor> logger)
    {
        _settings = settings;
        _logger = logger;
    }

    public RadioStatus Status => _status;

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
        while (!stop.IsCancellationRequested)
        {
            try
            {
                long vfoA = ReadNumber(port, "FA");
                long vfoB = ReadNumber(port, "FB");
                string mode = ModeName(Query(port, "MD0"));
                int meter = (int)ReadNumber(port, "SM0");
                bool transmitting = Query(port, "TX") != "0";
                _status = new RadioStatus(true, vfoA, vfoB, mode, meter, transmitting, _lastReplyMs);
            }
            catch (Exception ex) when (ex is TimeoutException or FormatException)
            {
                _status = RadioStatus.Off;
            }

            stop.WaitHandle.WaitOne(100);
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
        return reply.StartsWith(command, StringComparison.Ordinal)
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
