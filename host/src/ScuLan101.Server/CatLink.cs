using System.Diagnostics;
using System.Globalization;
using System.IO.Ports;
using System.Text;

namespace ScuLan101.Server;

/// <summary>The radio's transmit meters, each from 0 to 255 as CAT reports them.</summary>
internal sealed record TransmitMeters(int Power, int Alc, int Swr);

/// <summary>What the radio last reported. RadioOn is false when CAT goes unanswered.</summary>
internal sealed record RadioStatus(bool RadioOn, long VfoA, long VfoB, string Mode, int Meter, bool Transmitting, double ReplyMs, int PowerWatts,
    TransmitMeters? Meters)
{
    public static readonly RadioStatus Off = new(false, 0, 0, "", 0, false, 0, 0, null);
}

/// <summary>
/// Owns the radio's CAT port. Polls status, and offers network clients a few typed
/// operations, and raw commands that <see cref="ScuLan101.Protocol.CatCommand"/> has passed.
/// Only <see cref="TransmitControl"/> may call <see cref="TryKey"/>.
/// </summary>
internal sealed class CatLink : BackgroundService
{
    // FTdx101D receive range.
    private const long MinimumHertz = 30_000;
    private const long MaximumHertz = 75_000_000;
    private static readonly TimeSpan _answerLimit = TimeSpan.FromMilliseconds(300);

    private static readonly TimeSpan _lateLimit = TimeSpan.FromMilliseconds(100);

    // For a radio that reports so much that its answer is held up.
    private static readonly TimeSpan _busyAnswerLimit = TimeSpan.FromSeconds(1);

    private readonly ServerSettings _settings;
    private readonly ILogger<CatLink> _logger;
    private volatile RadioStatus _status = RadioStatus.Off;
    private readonly Lock _portLock = new();
    private SerialPort? _port;
    private readonly List<string> _inbox = [];
    private bool _listening;
    private int _lateAnswers;
    private volatile bool _reportsWanted;
    private bool _reportsOn;
    private int _waiting;
    private double _lastReplyMs;
    private bool _keyed;
    private string _keyedModes = "";

    public CatLink(ServerSettings settings, ILogger<CatLink> logger)
    {
        _settings = settings;
        _logger = logger;
    }

    public RadioStatus Status => _status;

    /// <summary>
    /// Called with each report that the radio sends by itself, in order. It must return at
    /// once and mustn't use this object.
    /// </summary>
    public Action<string>? Reported { get; set; }

    /// <summary>Whether the radio should report its changes (Auto Information). Takes effect within a poll.</summary>
    public bool ReportsWanted
    {
        get => _reportsWanted;
        set => _reportsWanted = value;
    }

    /// <summary>
    /// Passes on a command from a program, which the caller must have checked, and hands over
    /// the radio's answer, with its semicolon, in order with the reports. There is none after
    /// a setting, unless the radio refuses it, or when the radio doesn't answer.
    /// </summary>
    public void Exchange(string command, bool asks, Action<string> answer)
    {
        // A flood of these mustn't hold up the transmit checks, which use the same port.
        while (Volatile.Read(ref _waiting) > 0)
        {
            Thread.Sleep(1);
        }

        lock (_portLock)
        {
            if (_port is not SerialPort port || !_status.RadioOn)
            {
                return;
            }

            try
            {
                Talk(port, command, asks, reply => answer(reply + ";"), asks ? 2 : 1);
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or InvalidOperationException)
            {
                // The program gets no answer, as from a radio that is off.
            }
        }
    }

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

    /// <summary>
    /// Limits the power, checks that the limit was accepted, then keys the radio. Returns
    /// null when it is transmitting, or the reason it isn't. A failure always unkeys.
    /// </summary>
    public string? TryKey(int maximumWatts)
    {
        string? problem = null;
        bool answered = false;

        // The radio is sometimes slow just after a transmission. Nothing was keyed, so ask again.
        for (int attempt = 0; attempt < 2 && !answered && !_keyed; attempt++)
        {
            answered = TryUsePort(port => problem = KeyIfReady(port, maximumWatts));
        }

        if ((!answered || problem is not null) && _keyed)
        {
            TryUnkey();
        }

        return answered ? problem : "the radio didn't answer";
    }

    private string? KeyIfReady(SerialPort port, int maximumWatts)
    {
        string modes = ReadTransmitModes(port);
        string? problem = modes.Select(mode => WhyNotInMode(port, mode)).FirstOrDefault(reason => reason is not null);
        if (problem is not null)
        {
            return problem;
        }

        if (Query(port, "TX") != "0")
        {
            return "the radio is already transmitting";
        }

        if (ReadNumber(port, "PC") > maximumWatts)
        {
            string limit = string.Create(CultureInfo.InvariantCulture, $"PC{maximumWatts:D3};");
            if (!Set(port, limit, () => ReadNumber(port, "PC") <= maximumWatts))
            {
                return "the radio didn't accept the power limit";
            }
        }

        _keyed = true;
        _keyedModes = modes;
        return Set(port, "TX1;", () => Query(port, "TX") == "1") ? null : "the radio didn't start transmitting";
    }

    /// <summary>Sends a setting, and once more if reading it back shows that the radio lost it.</summary>
    private static bool Set(SerialPort port, string command, Func<bool> accepted)
    {
        port.Write(command);
        if (accepted())
        {
            return true;
        }

        port.Write(command);
        return accepted();
    }

    /// <summary>Returns true once the radio confirms that it isn't keyed over CAT.</summary>
    public bool TryUnkey()
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            bool released = false;
            TryUsePort(port =>
            {
                port.Write("TX0;");
                released = Query(port, "TX") != "1";
            });
            if (released)
            {
                _keyed = false;
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether the radio is still keyed by us, within the power limit and in a mode that was checked.</summary>
    public bool IsTransmittingSafely(int maximumWatts)
    {
        bool safe = false;
        bool answered = false;

        // One slow answer isn't worth ending a transmission for, but two are.
        for (int attempt = 0; attempt < 2 && !answered; attempt++)
        {
            answered = TryUsePort(port => safe = Query(port, "TX") == "1"
                && ReadNumber(port, "PC") <= maximumWatts
                && ReadTransmitModes(port).All(mode => _keyedModes.Contains(mode)));
        }

        return answered && safe;
    }

    /// <summary>
    /// The radio's own code for each mode it could transmit in. With split, or the transmitter on
    /// the sub band, that is both bands' modes.
    /// </summary>
    private string ReadTransmitModes(SerialPort port)
    {
        string main = Query(port, "MD0");
        return Query(port, "FT") == "0" && Query(port, "ST") == "0" ? main : main + Query(port, "MD1");
    }

    /// <summary>
    /// Each mode has its own menu setting for where its transmit audio comes from. Set to the
    /// microphone, the radio would send the sound of the room. Returns null if the mode takes it
    /// from the USB cable or has none, or the reason it can't be used.
    /// </summary>
    private string? WhyNotInMode(SerialPort port, char mode)
    {
        (string name, string source, string rear)? menu = mode switch
        {
            '1' or '2' => ("SSB", "010111", "010112"),
            '5' or 'D' => ("AM", "010211", "010213"),
            '4' or 'B' => ("FM", "010310", "010312"),
            '8' or 'A' or 'C' or 'F' => ("DATA", "010413", "010414"),

            // CW, RTTY and PSK are made by the radio itself.
            _ => null,
        };
        return menu is not (string name, string source, string rear) ? null
            : Query(port, $"EX{source}") != "1" ? $"the radio would send its microphone: set {name} MOD SOURCE to REAR in its menu"
            : Query(port, $"EX{rear}") != "1" ? $"the radio wouldn't use the Pi's audio: set REAR SELECT for {name} to USB in its menu"
            : null;
    }

    /// <summary>
    /// Switches the radio on. Returns null once the command is sent, or the reason it wasn't.
    /// The radio then takes several seconds to start answering.
    /// </summary>
    public string? TrySwitchOn()
    {
        string? problem = "the Pi has no connection to the radio's CAT port";
        TryUsePort(port =>
        {
            if (Answers(port))
            {
                problem = "the radio is already on";
                return;
            }

            // The manual asks for dummy data, then the command between one and two seconds
            // later. Holding the port keeps the status polling out of that interval.
            port.Write("PS1;");
            Thread.Sleep(1300);
            port.Write("PS1;");
            problem = null;
        });
        return problem;
    }

    /// <summary>
    /// Switches the radio off. Returns null once it stops answering, or the reason it didn't.
    /// Only <see cref="TransmitControl"/> may call this, so that it can't happen while keyed.
    /// </summary>
    public string? TrySwitchOff()
    {
        string? problem = "the radio isn't answering";
        TryUsePort(port =>
        {
            if (Query(port, "TX") != "0")
            {
                problem = "the radio is transmitting";
                return;
            }

            problem = "the radio didn't switch off";
            port.Write("PS0;");
            for (int attempt = 0; attempt < 5 && problem is not null; attempt++)
            {
                Thread.Sleep(300);
                problem = Answers(port) ? problem : null;
            }
        });
        return problem;
    }

    /// <summary>
    /// Releases and switches off the radio, whatever it is doing. Returns null once a radio that
    /// was answering stops, or the reason it can't be sure. For someone who can't see the radio.
    /// Only <see cref="TransmitControl"/> may call this.
    /// </summary>
    public string? ForceSwitchOff()
    {
        string? problem = "the Pi has no connection to the radio's CAT port, so it couldn't send the command";
        TryUsePort(port =>
        {
            bool answered = Answers(port);
            port.Write("TX0;");
            port.Write("PS0;");
            problem = answered ? "the radio is still answering, so it didn't switch off"
                : "the radio wasn't answering, so the Pi can't tell whether it is off. It sent the command anyway";
            for (int attempt = 0; attempt < 5 && answered && problem is not null; attempt++)
            {
                Thread.Sleep(300);
                problem = Answers(port) ? problem : null;
            }
        });
        if (problem is null)
        {
            _keyed = false;
        }

        return problem;
    }

    private bool Answers(SerialPort port)
    {
        try
        {
            return QueryRaw(port, "ID", out _).Length > 0;
        }
        catch (Exception ex) when (ex is TimeoutException or FormatException)
        {
            return false;
        }
    }

    private bool TryUsePort(Action<SerialPort> action)
    {
        Interlocked.Increment(ref _waiting);
        lock (_portLock)
        {
            Interlocked.Decrement(ref _waiting);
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
        string? lastProblem = null;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                PollUntilError(path, () => lastProblem = null, stop);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // While the port is missing, as after a power cut, each retry fails the same way.
                if (ex.Message != lastProblem)
                {
                    _logger.LogWarning("CAT stopped: {Message}. Retrying.", ex.Message);
                    lastProblem = ex.Message;
                }
            }

            _status = RadioStatus.Off;
            stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(2));
        }
    }

    private void PollUntilError(string path, Action opened, CancellationToken stop)
    {
        string device = File.ResolveLinkTarget(path, true)?.FullName ?? path;
        RefuseKeyingPort(device);

        // The radio's CAT RTS option makes it ignore CAT unless RTS is raised.
        SerialPort port = new(device, _settings.CatBaud, Parity.None, 8, StopBits.One)
        {
            RtsEnable = true,
            DtrEnable = true,
            ReadTimeout = 1000,
            WriteTimeout = 300,
        };
        try
        {
            port.Open();
            opened();
            PollPort(port, stop);
        }
        finally
        {
            Close(port);
        }
    }

    /// <summary>
    /// Closes the port, but gives up waiting if it hangs. Closing waits for unsent data, which
    /// never goes when the device has vanished, as the radio's USB does when its power is cut;
    /// the port then holds its thread for good, and was never opened again.
    /// </summary>
    private void Close(SerialPort port)
    {
        Thread closer = new(() =>
        {
            try
            {
                port.DiscardOutBuffer();
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                // Closing is all that's left to try.
            }

            try
            {
                port.Dispose();
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                // Already gone.
            }
        })
        { IsBackground = true, Name = "CAT closer" };
        closer.Start();
        if (!closer.Join(TimeSpan.FromSeconds(2)))
        {
            _logger.LogWarning("CAT: the old port didn't close, as happens when its device has vanished; left behind");
        }
    }

    private void PollPort(SerialPort port, CancellationToken stop)
    {
        Thread listener = new(() => Listen(port)) { IsBackground = true, Name = "CAT listener" };
        listener.Start();
        _reportsOn = false;
        lock (_portLock)
        {
            // Left keyed by a crash or a lost port: release it before anything else.
            port.Write("TX0;AI0;");
            _port = port;
        }

        try
        {
            while (!stop.IsCancellationRequested)
            {
                if (!listener.IsAlive)
                {
                    throw new IOException("the port was lost");
                }

                // Programs get their turn between these questions.
                bool wasOn = _status.RadioOn;

                // Now and then the radio is slow with one answer, which doesn't mean it's off.
                RadioStatus status = ReadStatus(port);
                _status = wasOn && !status.RadioOn ? ReadStatus(port) : status;
                if (_status.RadioOn != wasOn)
                {
                    _logger.LogInformation("CAT: the radio {Change}", wasOn ? "stopped answering" : "is answering");
                }

                ApplyReports(port);

                // Its reports already tell programs what changes, so leave it more time for them.
                stop.WaitHandle.WaitOne(_reportsOn ? 250 : 100);
            }
        }
        finally
        {
            if (_keyed)
            {
                TryUnkey();
            }

            lock (_portLock)
            {
                _port = null;
                if (_reportsOn)
                {
                    try
                    {
                        port.Write("AI0;");
                    }
                    catch (Exception ex) when (ex is TimeoutException or IOException or InvalidOperationException)
                    {
                        // The port is gone, and the radio's reports with it.
                    }
                }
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
            double replyMs = _lastReplyMs;
            int watts = (int)ReadNumber(port, "PC");
            TransmitMeters? meters = transmitting
                ? new TransmitMeters(ReadMeter(port, '5'), ReadMeter(port, '4'), ReadMeter(port, '6'))
                : null;
            return new RadioStatus(true, vfoA, vfoB, mode, meter, transmitting, replyMs, watts, meters);
        }
        catch (Exception ex) when (ex is TimeoutException or FormatException)
        {
            if (_status.RadioOn)
            {
                _logger.LogInformation("CAT: {Problem}", ex.Message);
            }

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

    /// <summary>The reply holds the reading in its first three digits, then three zeros.</summary>
    private int ReadMeter(SerialPort port, char meter)
    {
        string reply = QueryRaw(port, $"RM{meter}", out _);
        return int.Parse(reply.AsSpan(0, Math.Min(3, reply.Length)), NumberStyles.None, CultureInfo.InvariantCulture);
    }

    private long ReadNumber(SerialPort port, string command)
    {
        return long.Parse(QueryRaw(port, command, out _), NumberStyles.None, CultureInfo.InvariantCulture);
    }

    private string Query(SerialPort port, string command)
    {
        string reply = QueryRaw(port, command, out double milliseconds);
        _lastReplyMs = milliseconds;
        return reply;
    }

    private string QueryRaw(SerialPort port, string command, out double milliseconds)
    {
        string reply = "";
        long start = Stopwatch.GetTimestamp();
        Talk(port, command, true, answer => reply = answer, 2);
        milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        return reply.Length > command.Length && reply.StartsWith(command, StringComparison.Ordinal)
            ? reply[command.Length..]
            : throw new FormatException($"Unexpected reply to {command}: {reply}");
    }

    /// <summary>
    /// Sends a command and then asks for the radio's ID, which marks the end of the answer.
    /// The radio answers nothing to a setting, and may send reports of its own at any time.
    /// The last message that fits the question is its answer, and the others are reports.
    /// </summary>
    /// <remarks>
    /// While the radio sends reports, it loses part of about one question in several hundred,
    /// and answers "?" or nothing. Asking again does no harm, but repeating a setting could.
    /// </remarks>
    private void Talk(SerialPort port, string command, bool asks, Action<string> answer, int attempts = 1)
    {
        lock (_portLock)
        {
            for (; attempts > 1; attempts--)
            {
                try
                {
                    if (TalkOnce(port, command, asks, answer, true))
                    {
                        return;
                    }
                }
                catch (TimeoutException)
                {
                    // Once more.
                }
            }

            _ = TalkOnce(port, command, asks, answer, false);
        }
    }

    /// <summary>Returns false if a question got no answer. With <paramref name="mayRepeat"/>, a refusal is kept back.</summary>
    private bool TalkOnce(SerialPort port, string command, bool asks, Action<string> answer, bool mayRepeat)
    {
        bool answered = true;
        lock (_inbox)
        {
            _inbox.Clear();
            _listening = true;
        }

        int end = -1;
        long start = Stopwatch.GetTimestamp();
        try
        {
            SkipLateAnswers();
            port.Write(command == "ID" ? "ID;" : command + ";ID;");
            lock (_inbox)
            {
                // Not just the newest message: a report may follow the ID at once.
                while ((end = _inbox.FindIndex(message => message.StartsWith("ID", StringComparison.Ordinal))) < 0)
                {
                    if (!Monitor.Wait(_inbox, _answerLimit) || Stopwatch.GetElapsedTime(start) > _busyAnswerLimit)
                    {
                        _lateAnswers++;
                        if (asks && _inbox.Exists(message => message.StartsWith(command, StringComparison.Ordinal)))
                        {
                            // Only the ID was lost.
                            break;
                        }

                        throw new TimeoutException($"No answer to {command}");
                    }
                }
            }
        }
        finally
        {
            // All in one go, so that nothing newer can overtake an older message.
            lock (_inbox)
            {
                _listening = false;
                int last = command == "ID" ? end
                    : asks && _inbox.Count > 0 ? _inbox.FindLastIndex(end < 0 ? _inbox.Count - 1 : end,
                        message => message.StartsWith(command, StringComparison.Ordinal))
                    : -1;
                answered = !asks || last >= 0;
                for (int i = 0; i < _inbox.Count; i++)
                {
                    if (_inbox[i] == "?")
                    {
                        // With an answer as well, it was the ID that the radio didn't understand.
                        if (last < 0 && !mayRepeat)
                        {
                            answer(_inbox[i]);
                        }
                    }
                    else if (i == last)
                    {
                        answer(_inbox[i]);
                    }
                    else if (i != end)
                    {
                        Reported?.Invoke(_inbox[i] + ";");
                    }
                }
            }
        }

        return answered;
    }

    /// <summary>
    /// After a question went unanswered, waits a moment for its answer. Coming later, it would
    /// be taken for the answer to the next question, and so on for as long as the port is busy.
    /// </summary>
    private void SkipLateAnswers()
    {
        if (_lateAnswers == 0)
        {
            return;
        }

        long start = Stopwatch.GetTimestamp();
        lock (_inbox)
        {
            while (_inbox.Count(message => message.StartsWith("ID", StringComparison.Ordinal)) < _lateAnswers
                && Stopwatch.GetElapsedTime(start) < _lateLimit)
            {
                _ = Monitor.Wait(_inbox, _lateLimit);
            }

            _lateAnswers = 0;
            foreach (string message in _inbox.Where(message => message.Length > 2 && !message.StartsWith("ID", StringComparison.Ordinal)))
            {
                Reported?.Invoke(message + ";");
            }

            _inbox.Clear();
        }
    }

    /// <summary>Reads the port all the time, since the radio may report something at any moment.</summary>
    private void Listen(SerialPort port)
    {
        byte[] data = new byte[256];
        StringBuilder message = new();
        while (port.IsOpen)
        {
            try
            {
                int length = port.BaseStream.Read(data, 0, data.Length);
                if (length == 0)
                {
                    return;
                }

                for (int i = 0; i < length; i++)
                {
                    if (data[i] != ';')
                    {
                        message.Append((char)data[i]);
                        continue;
                    }

                    Deliver(message.ToString());
                    message.Clear();
                }
            }
            catch (TimeoutException)
            {
                // Half a message isn't going to be finished now.
                message.Clear();
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException or UnauthorizedAccessException)
            {
                return;
            }
        }
    }

    private void Deliver(string message)
    {
        lock (_inbox)
        {
            if (_listening)
            {
                _inbox.Add(message);

                Monitor.Pulse(_inbox);
            }
            else if (message.Length > 2 && !message.StartsWith("ID", StringComparison.Ordinal))
            {
                Reported?.Invoke(message + ";");
            }
        }
    }

    /// <summary>Switches the radio's reports on while a program wants them. The radio forgets this when it is switched off.</summary>
    private void ApplyReports(SerialPort port)
    {
        if (!_status.RadioOn)
        {
            _reportsOn = false;
        }
        else if (_reportsOn != _reportsWanted)
        {
            bool wanted = _reportsWanted;
            try
            {
                string value = wanted ? "1" : "0";
                _reportsOn = Set(port, $"AI{value};", () => Query(port, "AI") == value) == wanted;
            }
            catch (Exception ex) when (ex is TimeoutException or FormatException)
            {
                // Tried again after the next poll.
            }
        }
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
