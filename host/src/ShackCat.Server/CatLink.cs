using System.Diagnostics;
using System.Globalization;
using System.IO.Ports;
using System.Text;

namespace ShackCat.Server;

/// <summary>The radio's transmit meters, each from 0 to 255 as CAT reports them.</summary>
internal sealed record TransmitMeters(int Power, int Alc, int Swr);

/// <summary>What the radio last reported. RadioOn is false when CAT goes unanswered.</summary>
internal sealed record RadioStatus(bool RadioOn, long VfoA, long VfoB, string Mode, int Meter, bool Transmitting, double ReplyMs, int PowerWatts,
    TransmitMeters? Meters)
{
    public static readonly RadioStatus Off = new(false, 0, 0, "", 0, false, 0, 0, null);
}

/// <summary>
/// Owns the radio's CAT port. Keeps the radio's status, and offers network clients a few typed
/// operations, and raw commands that <see cref="ShackCat.Protocol.CatCommand"/> has passed.
/// Only <see cref="TransmitControl"/> may call <see cref="TryKey"/>.
/// </summary>
/// <remarks>
/// The radio may take any CAT command for somebody using it, which would keep its screen saver from
/// starting. So while nothing changes in receive, the radio isn't asked anything: it reports each
/// change by itself (Auto Information). Any change, and any transmission, brings the polling back
/// until things have settled. See "Leaving the radio alone" in docs/cat.md.
/// </remarks>
internal sealed class CatLink : BackgroundService
{
    // FTdx101D receive range.
    private const long MinimumHertz = 30_000;
    private const long MaximumHertz = 75_000_000;

    // What an FTdx101D answers to ID. The transmit checks were written for it, and tried on no
    // other radio. In another one, the same menu number can be a different setting.
    private const string TransmitRadioId = "0681";

    private static readonly TimeSpan _answerLimit = TimeSpan.FromMilliseconds(300);

    private static readonly TimeSpan _lateLimit = TimeSpan.FromMilliseconds(100);

    // For a radio that reports so much that its answer is held up.
    private static readonly TimeSpan _busyAnswerLimit = TimeSpan.FromSeconds(1);

    // How long to go on polling after a change. The radio can take about a second over one.
    private static readonly TimeSpan _settling = TimeSpan.FromSeconds(2);

    // The radio reports its S-meter several times a second. Without any report for this long, it is
    // told again to report, as 101Cats does, in case something has switched its reports off. That
    // starts the screen saver's time again, and a gap of 2 s was seen after 5 idle minutes on
    // 2026-12-27, so it waits much longer while the spectrum shows that the radio is still on.
    private static readonly TimeSpan _reportLimit = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _reportLimitWhileHeard = TimeSpan.FromMinutes(1);

    // The spectrum comes 25 times a second, so without it for this long the radio may be off.
    private static readonly TimeSpan _heardLimit = TimeSpan.FromSeconds(2);

    // How long it then has to show that it is on.
    private static readonly TimeSpan _reminderLimit = TimeSpan.FromSeconds(1);

    // If that brings no report, the wait before the next time doubles, up to one of these. The
    // longer one is for when the spectrum shows that the radio is on.
    private static readonly TimeSpan _reminderWait = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan _reminderWaitWhileHeard = TimeSpan.FromHours(1);

    /// <summary>
    /// Questions that may be answered from memory. These are the settings that the radio reports by
    /// itself, going by Yaesu's CAT manual. Left out are SS, because the radio doesn't report a new
    /// scope mode, and EX, because setting one menu item can change another without a report.
    /// </summary>
    private static readonly HashSet<string> _reported =
    [
        "AC", "AG", "AN", "AO", "AV", "BC", "BI", "BP", "CF", "CN", "CO", "CS", "CT", "FA", "FB", "FN", "FR", "FT", "GT", "ID",
        "IF", "IS", "KP", "KR", "KS", "LK", "MD", "MG", "ML", "MS", "NA", "NB", "NL", "NR", "OI", "PA", "PC", "PL", "PR", "RA",
        "RF", "RG", "RL", "RT", "SD", "SH", "SQ", "ST", "SY", "VD", "VG", "VS", "XT",
    ];

    private readonly ServerSettings _settings;
    private readonly ILogger<CatLink> _logger;
    private volatile RadioStatus _status = RadioStatus.Off;
    private readonly Lock _portLock = new();
    private SerialPort? _port;
    private readonly List<string> _inbox = [];
    private bool _listening;
    private int _lateAnswers;
    private volatile bool _reportsWanted;
    private volatile bool _reportsOn;
    private readonly Dictionary<string, string> _memory = [];  // guards the next two as well
    private int _changes;
    private long _changedAt;
    private long _heardAt;
    private long _reportAt;
    private long _longestGap;  // between two reports at rest, in stopwatch ticks
    private long _remindedAt;  // 0 while the reports come
    private long _lastReminderAt;
    private TimeSpan _nextReminder;
    private bool _askedAfterReminder;
    private volatile int _reminders;
    private volatile string? _reportedMeters;  // both S-meters, as in RM0: three digits each
    private long _askedAt;
    private volatile string _lastCommand = "";
    private volatile string _lastReport = "";
    private int _waiting;
    private double _lastReplyMs;
    private volatile bool _keyed;
    private string _keyedModes = "";

    public CatLink(ServerSettings settings, ILogger<CatLink> logger)
    {
        _settings = settings;
        _logger = logger;
    }

    public RadioStatus Status => _status;

    /// <summary>Whether the radio is being left alone, and what was last sent to it, for the dashboard.</summary>
    public object DescribeTraffic()
    {
        return new
        {
            quiet = IsSettled,
            secondsSinceCommand = (int)Stopwatch.GetElapsedTime(Volatile.Read(ref _askedAt)).TotalSeconds,
            lastCommand = _lastCommand,
            lastReport = _lastReport,
            reminders = _reminders,
            secondsSinceReminder = _reminders == 0 ? (int?)null
                : (int)Stopwatch.GetElapsedTime(Volatile.Read(ref _lastReminderAt)).TotalSeconds,
            longestReportGapMs = (int)Stopwatch.GetElapsedTime(0, Volatile.Read(ref _longestGap)).TotalMilliseconds,
        };
    }

    /// <summary>True when nothing has changed for a while, so that the radio needn't be asked anything.</summary>
    private bool IsSettled
    {
        get
        {
            RadioStatus status = _status;
            if (_settings.CatPolling || !_reportsOn || _keyed || !status.RadioOn || status.Transmitting)
            {
                return false;
            }

            lock (_memory)
            {
                return Stopwatch.GetElapsedTime(_changedAt) > _settling;
            }
        }
    }

    /// <summary>Something may have changed at the radio: nothing remembered counts any more.</summary>
    private void NoteChange()
    {
        lock (_memory)
        {
            _changes++;
            _changedAt = Stopwatch.GetTimestamp();
            _memory.Clear();
        }
    }

    private int Changes
    {
        get
        {
            lock (_memory)
            {
                return _changes;
            }
        }
    }

    /// <summary>
    /// The radio's last answer to a question, if nothing can have changed it since. The answer
    /// about an S-meter comes from the radio's latest report.
    /// </summary>
    private string? Recall(string question)
    {
        lock (_memory)
        {
            return !IsSettled ? null
                : _reportedMeters is not string meters ? _memory.GetValueOrDefault(question)
                : question switch
                {
                    "RM0" => "RM0" + meters,
                    "SM0" => "SM0" + meters[..3],
                    "SM1" => "SM1" + meters[3..],
                    _ => _memory.GetValueOrDefault(question),
                };
        }
    }

    /// <summary>The radio has shown by other means that it is on. Its CAT port needn't be asked then.</summary>
    public void RadioHeard()
    {
        Volatile.Write(ref _heardAt, Stopwatch.GetTimestamp());
    }

    /// <param name="changes">The number of changes before the question was asked.</param>
    private void Remember(string question, string answer, int changes)
    {
        lock (_memory)
        {
            if (changes == _changes && question.Length >= 2 && _reported.Contains(question[..2]) && answer.Length > question.Length
                && answer.StartsWith(question, StringComparison.Ordinal))
            {
                _memory[question] = answer;
            }
        }
    }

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

            if (asks && Recall(command) is string known)
            {
                answer(known + ";");
                return;
            }

            int changes = Changes;
            try
            {
                // CatCommand knows which menu items could make an FTdx101D transmit, but not another radio.
                if (!asks && command.StartsWith("EX", StringComparison.Ordinal) && WhyNotThisRadio(port) is not null)
                {
                    answer("?;");
                    return;
                }

                Talk(port, command, asks, reply =>
                {
                    if (asks)
                    {
                        Remember(command, reply, changes);
                    }

                    answer(reply + ";");
                }, asks ? 2 : 1);
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or InvalidOperationException)
            {
                // The program gets no answer, as from a radio that is off.
            }
            finally
            {
                if (!asks)
                {
                    // The radio doesn't report what is set by CAT.
                    NoteChange();
                }
            }
        }
    }

    /// <summary>Returns false when the radio doesn't answer.</summary>
    public bool TryGetFrequency(out long hertz)
    {
        hertz = 0;
        return TryRead("FA", out string value) && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out hertz);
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
            Write(port, string.Create(CultureInfo.InvariantCulture, $"FA{hertz:D9};"));
            actual = ReadNumber(port, "FA");
        }) && actual == hertz;
    }

    /// <summary>The mode is the radio's own one-character code, as in the MD command.</summary>
    public bool TryGetMode(out char code)
    {
        bool answered = TryRead("MD0", out string value);
        code = answered ? value[0] : '\0';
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
            Write(port, $"MD0{code};");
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
        // First, because the other checks mean nothing on another radio.
        string? problem = WhyNotThisRadio(port);
        if (problem is not null)
        {
            return problem;
        }

        string modes = ReadTransmitModes(port);
        problem = modes.Select(mode => WhyNotInMode(port, mode)).FirstOrDefault(reason => reason is not null);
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

    /// <summary>
    /// Returns null if the radio is an FTdx101D, or the reason it can't transmit. Asks the radio
    /// each time, because another one may have been connected since.
    /// </summary>
    private string? WhyNotThisRadio(SerialPort port)
    {
        string id = Query(port, "ID");
        return id == TransmitRadioId ? null
            : $"ShackCat transmits only with an FTdx101D (ID {TransmitRadioId}), and this radio's ID is {id}";
    }

    /// <summary>Sends a setting, and once more if reading it back shows that the radio lost it.</summary>
    private bool Set(SerialPort port, string command, Func<bool> accepted)
    {
        Write(port, command);
        if (accepted())
        {
            return true;
        }

        Write(port, command);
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
                Write(port, "TX0;");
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
            Write(port, "PS1;");
            Thread.Sleep(1300);
            Write(port, "PS1;");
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
            Write(port, "PS0;");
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
            Write(port, "TX0;");
            Write(port, "PS0;");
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

    private void Write(SerialPort port, string commands)
    {
        _lastCommand = commands;
        Volatile.Write(ref _askedAt, Stopwatch.GetTimestamp());
        port.Write(commands);
    }

    /// <summary>Gives what follows the command's name in the radio's answer. Returns false when it doesn't answer.</summary>
    private bool TryRead(string command, out string value)
    {
        string? answer = Recall(command);
        if (answer is null)
        {
            int changes = Changes;
            if (TryUsePort(port => answer = command + Query(port, command), false) && answer is not null)
            {
                Remember(command, answer, changes);
            }
        }

        value = answer?[command.Length..] ?? "";
        return value.Length > 0;
    }

    /// <param name="mayChange">False if the action only asks the radio something.</param>
    private bool TryUsePort(Action<SerialPort> action, bool mayChange = true)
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
            finally
            {
                if (mayChange)
                {
                    NoteChange();
                }
            }
        }
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_settings.CatPort is null)
        {
            _logger.LogWarning("SHACKCAT_CAT_PORT is not set: no CAT.");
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
        _reportedMeters = null;
        NoteChange();
        lock (_portLock)
        {
            // Left keyed by a crash or a lost port: release it before anything else.
            Write(port, "TX0;AI0;");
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

                if (IsSettled && IsStillReporting(port))
                {
                    if (_reportedMeters is string meters)
                    {
                        _status = _status with { Meter = int.Parse(meters.AsSpan(0, 3), NumberStyles.None, CultureInfo.InvariantCulture) };
                    }

                    stop.WaitHandle.WaitOne(100);
                    continue;
                }

                // Programs get their turn between these questions.
                bool wasOn = _status.RadioOn;

                // Now and then the radio is slow with one answer, which doesn't mean it's off.
                RadioStatus status = ReadStatus(port);
                _status = wasOn && !status.RadioOn ? ReadStatus(port) : status;
                if (_status.RadioOn != wasOn)
                {
                    _logger.LogInformation("CAT: the radio {Change}", wasOn ? "stopped answering" : "is answering");
                    NoteChange();
                }

                ApplyReports(port);

                // Its reports already tell programs what changes, so leave it more time for them.
                stop.WaitHandle.WaitOne(_reportsWanted ? 250 : 100);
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
                        Write(port, "AI0;");
                    }
                    catch (Exception ex) when (ex is TimeoutException or IOException or InvalidOperationException)
                    {
                        // The port is gone, and the radio's reports with it.
                    }
                }
            }
        }
    }

    /// <summary>
    /// Watches that the radio's reports keep coming, and tells the radio to report if they don't.
    /// Returns false when it has to be asked for its status, because it may have been switched off,
    /// or because changes may have gone unreported.
    /// </summary>
    private bool IsStillReporting(SerialPort port)
    {
        long reportAt = Volatile.Read(ref _reportAt);
        if (_remindedAt != 0 && reportAt > _remindedAt)
        {
            _logger.LogInformation("CAT: the radio's reports are back");
            _remindedAt = 0;
            NoteChange();
            return false;
        }

        bool isHeard = Stopwatch.GetElapsedTime(Volatile.Read(ref _heardAt)) < _heardLimit;
        TimeSpan limit = isHeard ? _reportLimitWhileHeard : _reportLimit;
        if (_remindedAt == 0)
        {
            if (Stopwatch.GetElapsedTime(reportAt) < limit)
            {
                return true;
            }

            _nextReminder = limit;
        }

        if (_remindedAt == 0 || Stopwatch.GetElapsedTime(_remindedAt) > _nextReminder)
        {
            _reminders++;
            Volatile.Write(ref _lastReminderAt, Stopwatch.GetTimestamp());
            _logger.LogInformation("CAT: no reports, so the radio is told again to report (time {Count})", _reminders);
            lock (_portLock)
            {
                Write(port, "AI1;");
            }

            TimeSpan longest = isHeard ? _reminderWaitWhileHeard : _reminderWait;
            _nextReminder = _nextReminder * 2 < longest ? _nextReminder * 2 : longest;
            _remindedAt = Stopwatch.GetTimestamp();
            _askedAfterReminder = false;
            return true;
        }

        if (isHeard || _askedAfterReminder || Stopwatch.GetElapsedTime(_remindedAt) < _reminderLimit)
        {
            return true;
        }

        _askedAfterReminder = true;
        try
        {
            _ = Query(port, "AI");
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or FormatException)
        {
            // The polling finds out whether it is off.
            NoteChange();
            return false;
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
            Write(port, command == "ID" ? "ID;" : command + ";ID;");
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
                        Report(_inbox[i]);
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
                Report(message);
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

    /// <summary>Takes note of what the radio reports by itself, and passes it on.</summary>
    private void Report(string message)
    {
        long now = Stopwatch.GetTimestamp();
        long gap = now - Volatile.Read(ref _reportAt);
        if (gap > Volatile.Read(ref _longestGap) && IsSettled)
        {
            Volatile.Write(ref _longestGap, gap);
        }

        Volatile.Write(ref _reportAt, now);

        // The S-meter goes up and down all the time, and changes nothing else.
        bool isMeter = message.StartsWith("RM", StringComparison.Ordinal);
        if (!isMeter)
        {
            _lastReport = message;
            NoteChange();
        }
        else if (message.Length == 9 && message.StartsWith("RM0", StringComparison.Ordinal) && message.Skip(3).All(char.IsAsciiDigit))
        {
            _reportedMeters = message[3..];
        }

        Reported?.Invoke(message + ";");
    }

    private void Deliver(string message)
    {
        RadioHeard();
        lock (_inbox)
        {
            if (_listening)
            {
                _inbox.Add(message);

                Monitor.Pulse(_inbox);
            }
            else if (message.Length > 2 && !message.StartsWith("ID", StringComparison.Ordinal))
            {
                Report(message);
            }
        }
    }

    /// <summary>
    /// Switches the radio's reports on, if a program wants them or if they take the place of polling.
    /// The radio forgets this when it is switched off.
    /// </summary>
    private void ApplyReports(SerialPort port)
    {
        if (!_status.RadioOn)
        {
            _reportsOn = false;
        }
        else if (_reportsOn != (_reportsWanted || !_settings.CatPolling))
        {
            bool wanted = !_reportsOn;
            try
            {
                string value = wanted ? "1" : "0";
                _reportsOn = Set(port, $"AI{value};", () => Query(port, "AI") == value) == wanted;
                Volatile.Write(ref _reportAt, Stopwatch.GetTimestamp());
                _remindedAt = 0;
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
