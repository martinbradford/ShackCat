using System.Diagnostics;
using System.Globalization;
using System.Net;

namespace ScuLan101.Server;

/// <summary>
/// One transmission, or a refusal, which has no <paramref name="Seconds"/>. <paramref name="Watts"/>
/// is the radio's power setting, and <paramref name="Highest"/> its highest meter readings.
/// </summary>
internal sealed record TransmitRecord(DateTimeOffset At, IPAddress? From, string Outcome, double? Seconds, long Hertz,
    int Watts, double AudioPercent, TransmitMeters Highest, int Count);

/// <summary>
/// The only way to key the radio. Every check here must pass before it transmits, and a
/// separate watchdog stops it when any of them fails afterwards.
/// </summary>
/// <remarks>
/// The rules: the master lock must be off; live transmit audio must be arriving from the
/// same computer that asks to key; the radio must take its audio from the Pi in the mode it is in, and
/// be at or below the power limit; and one transmission can't outlast the time limit. Once stopped by a rule, the
/// program must release its transmit request before it can try again.
/// </remarks>
internal sealed class TransmitControl : BackgroundService
{
    private static readonly TimeSpan _tick = TimeSpan.FromMilliseconds(10);
    private static readonly TimeSpan _radioCheckInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan _audioNeededToKey = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan _audioLost = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan _longestTail = TimeSpan.FromMilliseconds(700);

    private const int HistoryLength = 50;

    private readonly CatLink _cat;
    private readonly ClientList _clients;
    private readonly ILogger<TransmitControl> _logger;
    private readonly TimeSpan _timeLimit;
    private readonly TimeSpan _longTimeLimit;
    private readonly int _maximumWatts;
    private readonly Lock _lock = new();

    private readonly List<TransmitRecord> _history = [];
    private volatile bool _enabled;
    private volatile bool _keyed;
    private IPAddress? _keyedFor;
    private string _keyedRoute = "";
    private volatile bool _longAllowed;
    private DateTimeOffset _keyedTime;
    private long _keyedHertz;
    private int _keyedWatts;
    private bool _mustUnkey;
    private bool _unconfirmed;
    private Guid _owner;
    private Guid _mustRelease;
    private float _audioPeak;
    private TransmitMeters _highest = new(0, 0, 0);
    private long _keyedAt;
    private long _releaseAt;
    private long _radioCheckedAt;
    private IPAddress? _audioFrom;
    private long _audioAt;
    private bool _stoppedByHand;
    private string _lastEvent = "never keyed";

    public TransmitControl(ServerSettings settings, CatLink cat, ClientList clients, ILogger<TransmitControl> logger)
    {
        _cat = cat;
        _clients = clients;
        _logger = logger;
        _enabled = settings.TransmitEnabled;
        _maximumWatts = settings.TransmitMaximumWatts;
        _timeLimit = TimeSpan.FromSeconds(settings.TransmitMaximumSeconds);
        _longTimeLimit = TimeSpan.FromSeconds(Math.Max(settings.TransmitLongSeconds, settings.TransmitMaximumSeconds));
    }

    /// <summary>The master lock. Every restart puts it back to the setting.</summary>
    public bool Enabled => _enabled;

    public int MaximumWatts => _maximumWatts;

    /// <summary>How much audio is still waiting to be played, so a release can let it finish.</summary>
    public Func<TimeSpan>? AudioWaiting { get; set; }

    /// <summary>
    /// Read without the lock: the audio thread needs this every 5 ms, and the lock is held
    /// while the radio answers, which can take longer than the sound device's buffer lasts.
    /// </summary>
    public bool Keyed => _keyed;

    /// <summary>False from the moment a program releases, although the last audio may still be playing.</summary>
    public bool Requested
    {
        get
        {
            lock (_lock)
            {
                return _keyed && _releaseAt == 0;
            }
        }
    }

    /// <summary>Waits for the last audio of a released transmission, so that retuning can't move it.</summary>
    public void WaitForTail()
    {
        long start = Stopwatch.GetTimestamp();
        while (Keyed && !Requested && Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(1))
        {
            Thread.Sleep(_tick);
        }
    }

    public object Describe()
    {
        lock (_lock)
        {
            return new
            {
                enabled = _enabled,
                keyed = _keyed,
                keyedFor = _keyed ? _clients.NameOf(_keyedFor) : null,
                stoppedByHand = _stoppedByHand,
                audioLive = AudioIsLive(_audioNeededToKey),
                maximumWatts = _maximumWatts,
                maximumSeconds = (int)TimeLimit.TotalSeconds,
                longAllowed = _longAllowed,
                normalSeconds = (int)_timeLimit.TotalSeconds,
                longSeconds = (int)_longTimeLimit.TotalSeconds,
                lastEvent = _lastEvent,
            };
        }
    }

    /// <summary>The loudest sample in each block played to the radio, for the log. Audio thread only.</summary>
    public void AudioPlayed(float peak)
    {
        if (_keyed && peak > _audioPeak)
        {
            _audioPeak = peak;
        }
    }

    public void AudioStarted(IPAddress? from)
    {
        lock (_lock)
        {
            _audioFrom = from;
            _stoppedByHand = false;
        }
    }

    public void AudioArrived()
    {
        Volatile.Write(ref _audioAt, Stopwatch.GetTimestamp());
    }

    public void AudioEnded()
    {
        lock (_lock)
        {
            _audioFrom = null;
            Stop("the transmit audio disconnected");
        }
    }

    /// <summary>Keys for a program. <paramref name="route"/> names how the request came, for the log.</summary>
    public bool TryKey(Guid client, IPAddress? from, string route)
    {
        lock (_lock)
        {
            if (_keyed && _owner == client)
            {
                // Asked again, perhaps while the last of the audio was playing out.
                _releaseAt = 0;
                return true;
            }

            string? problem = WhyNotKey(client, from) ?? _cat.TryKey(_maximumWatts);
            if (problem is not null)
            {
                Note(LogLevel.Warning, $"refused: {problem} ({from} via {route})");
                RecordRefusal(from, problem);
                return false;
            }

            _audioPeak = 0;
            _highest = new TransmitMeters(0, 0, 0);
            _keyed = true;
            _owner = client;
            _keyedFor = from;
            _keyedRoute = route;
            _keyedTime = DateTimeOffset.Now;
            _keyedHertz = _cat.Status.VfoA;
            _keyedWatts = 0;
            _keyedAt = _radioCheckedAt = Stopwatch.GetTimestamp();
            _releaseAt = 0;
            Note(LogLevel.Information,
                $"transmitting for {from} via {route}, at most {_maximumWatts} W for {TimeLimit.TotalSeconds:F0} s");
            return true;
        }
    }

    /// <summary>
    /// The normal end of a transmission: lets audio already received finish playing. Any
    /// connection from the computer that keyed may release, not only the one that keyed: a
    /// program whose link broke and came back sends its release on a new connection, and
    /// ignoring it left the radio transmitting.
    /// </summary>
    public void Release(Guid client, IPAddress? from, string route)
    {
        lock (_lock)
        {
            if (_mustRelease == client)
            {
                _mustRelease = Guid.Empty;
            }

            if (!_keyed || _releaseAt != 0)
            {
                return;
            }

            if (_owner != client && !(from is not null && from.Equals(_keyedFor)))
            {
                Note(LogLevel.Warning, $"release from {from} via {route} ignored: {_keyedFor} keyed it");
                return;
            }

            Note(LogLevel.Information, _owner == client
                ? $"release from {from} via {route}"
                : $"release from {from} via {route}, on another connection than the one that keyed ({_keyedRoute})");
            TimeSpan tail = AudioWaiting?.Invoke() ?? TimeSpan.Zero;
            tail = tail > _longestTail ? _longestTail : tail;
            _releaseAt = Stopwatch.GetTimestamp() + (long)(tail.TotalSeconds * Stopwatch.Frequency) + 1;
        }
    }

    public void ReleaseNow(Guid client, string reason)
    {
        lock (_lock)
        {
            if (_owner == client)
            {
                Stop(reason);
            }
        }
    }

    /// <summary>Stops, and stays stopped until the transmit audio is connected afresh.</summary>
    public void StopByHand()
    {
        lock (_lock)
        {
            _stoppedByHand = true;
            Stop("stopped by hand");
        }
    }

    /// <summary>Stops any transmission and refuses new ones until <see cref="Unlock"/>.</summary>
    public void Lock(string by)
    {
        lock (_lock)
        {
            _longAllowed = false;
            if (_enabled)
            {
                _enabled = false;
                Stop("transmit was locked");
                Note(LogLevel.Information, $"locked by {by}");
            }
        }
    }

    public void Unlock(string by)
    {
        lock (_lock)
        {
            if (!_enabled)
            {
                _enabled = true;
                Note(LogLevel.Information, $"unlocked by {by}");
            }
        }
    }

    /// <summary>The time limit now: the long one only while it is allowed, as for WSPR.</summary>
    private TimeSpan TimeLimit => _longAllowed ? _longTimeLimit : _timeLimit;

    /// <summary>Allows the long time limit, or goes back to the normal one. Locking or a restart goes back too.</summary>
    public void AllowLong(bool allowed, string by)
    {
        lock (_lock)
        {
            if (_longAllowed != allowed)
            {
                _longAllowed = allowed;
                Note(LogLevel.Information, allowed
                    ? $"long transmissions, up to {_longTimeLimit.TotalSeconds:F0} s, allowed by {by}"
                    : $"back to transmissions of up to {_timeLimit.TotalSeconds:F0} s, by {by}");
            }
        }
    }

    /// <summary>Locks for something that ends the server. Returns false while the radio transmits.</summary>
    public bool TryLockWhileIdle(string reason)
    {
        lock (_lock)
        {
            if (_keyed || _mustUnkey)
            {
                return false;
            }

            Lock(reason);
            return true;
        }
    }

    /// <summary>
    /// Does something that mustn't happen during a transmission. Returns false, without doing
    /// it, while the radio is keyed from here, and nothing can key it meanwhile.
    /// </summary>
    public bool TryWhileIdle(Action action)
    {
        lock (_lock)
        {
            if (_keyed || _mustUnkey)
            {
                return false;
            }

            action();
            return true;
        }
    }

    /// <summary>Stops a transmission if this computer asked for it.</summary>
    public void StopFor(IPAddress address, string reason)
    {
        lock (_lock)
        {
            if (address.Equals(_keyedFor))
            {
                Stop(reason);
            }
        }
    }

    /// <summary>The latest transmissions and refusals, newest first.</summary>
    public TransmitRecord[] History()
    {
        lock (_lock)
        {
            return [.. _history];
        }
    }

    /// <summary>Returns null when the radio is off, or the reason it isn't.</summary>
    public string? TrySwitchRadioOff()
    {
        lock (_lock)
        {
            return _keyed || _mustUnkey ? "the radio is transmitting" : _cat.TrySwitchOff();
        }
    }

    /// <summary>
    /// Locks transmit, then switches the radio off even while it transmits or hasn't confirmed a
    /// release. Returns null once it is off, or the reason the Pi can't be sure.
    /// </summary>
    public string? ForceRadioOff(string by)
    {
        lock (_lock)
        {
            _longAllowed = false;
            if (_enabled)
            {
                _enabled = false;
                Note(LogLevel.Information, $"locked by {by}");
            }

            Stop($"the radio was forced off by {by}");
            string? problem = _cat.ForceSwitchOff();
            if (problem is null)
            {
                // It stopped answering right after the command, so it isn't transmitting.
                _mustUnkey = false;
                _unconfirmed = false;
                Note(LogLevel.Warning, $"radio forced off by {by}");
            }
            else
            {
                Note(LogLevel.Error, $"forcing the radio off for {by} failed: {problem}");
            }

            return problem;
        }
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        return Task.Factory.StartNew(() => Watch(stoppingToken), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private void Watch(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            lock (_lock)
            {
                if (_mustUnkey)
                {
                    Unkey();
                }
                else if (_keyed)
                {
                    CheckTransmission();
                }
            }

            stop.WaitHandle.WaitOne(_tick);
        }

        lock (_lock)
        {
            Stop("the server is stopping");
        }
    }

    private void CheckTransmission()
    {
        RadioStatus radio = _cat.Status;
        if (radio.Meters is TransmitMeters meters)
        {
            _keyedWatts = radio.PowerWatts;
            _highest = new TransmitMeters(Math.Max(_highest.Power, meters.Power), Math.Max(_highest.Alc, meters.Alc),
                Math.Max(_highest.Swr, meters.Swr));
        }

        long now = Stopwatch.GetTimestamp();
        if (_releaseAt != 0 && now >= _releaseAt)
        {
            Finish($"finished after {Stopwatch.GetElapsedTime(_keyedAt, now).TotalSeconds:F1} s");
        }
        else if (Stopwatch.GetElapsedTime(_keyedAt, now) > TimeLimit)
        {
            Stop($"time limit of {TimeLimit.TotalSeconds:F0} s reached");
        }
        else if (!AudioIsLive(_audioLost))
        {
            Stop("the transmit audio stopped arriving");
        }
        else if (Stopwatch.GetElapsedTime(_radioCheckedAt, now) > _radioCheckInterval)
        {
            _radioCheckedAt = now;
            if (!_cat.IsTransmittingSafely(_maximumWatts))
            {
                Stop("the radio stopped answering, or its power, mode or transmit state changed");
            }
        }
    }

    private string? WhyNotKey(Guid client, IPAddress? from)
    {
        return !_enabled ? "transmit is locked on the Pi"
            : _clients.LevelOf(from) != AccessLevel.Full ? "this computer may only receive"
            : _mustUnkey ? "the radio hasn't confirmed the last release"
            : _keyed ? "another program is transmitting"
            : _stoppedByHand ? "stopped by hand"
            : _mustRelease == client ? "the last request hasn't been released"
            : _audioFrom is null || !AudioIsLive(_audioNeededToKey) ? "no transmit audio is arriving"
            : !_audioFrom.Equals(from) ? "the transmit audio is coming from a different computer"
            : null;
    }

    private bool AudioIsLive(TimeSpan limit)
    {
        long at = Volatile.Read(ref _audioAt);
        return _audioFrom is not null && at != 0 && Stopwatch.GetElapsedTime(at) < limit;
    }

    private void Stop(string reason)
    {
        if (_keyed)
        {
            _mustRelease = _owner;
            Finish($"stopped: {reason}");
        }
    }

    private void Finish(string outcome)
    {
        _keyed = false;
        _releaseAt = 0;
        _mustUnkey = true;
        Record(new TransmitRecord(_keyedTime, _keyedFor, outcome, Stopwatch.GetElapsedTime(_keyedAt).TotalSeconds,
            _keyedHertz, _keyedWatts, _audioPeak * 100, _highest, 1));
        Note(LogLevel.Information, string.Create(CultureInfo.InvariantCulture,
            $"{outcome}; highest audio {_audioPeak * 100:F1}%, power {_highest.Power}, ALC {_highest.Alc}, SWR {_highest.Swr}"));
        Unkey();
    }

    /// <summary>A program that keeps asking gets one entry with a count.</summary>
    private void RecordRefusal(IPAddress? from, string problem)
    {
        int count = 1;
        if (_history.Count > 0 && _history[0] is { Seconds: null } last && last.Outcome == problem && Equals(last.From, from))
        {
            count = last.Count + 1;
            _history.RemoveAt(0);
        }

        Record(new TransmitRecord(DateTimeOffset.Now, from, problem, null, 0, 0, 0, new TransmitMeters(0, 0, 0), count));
    }

    private void Record(TransmitRecord record)
    {
        _history.Insert(0, record);
        if (_history.Count > HistoryLength)
        {
            _history.RemoveAt(HistoryLength);
        }
    }

    private void Unkey()
    {
        // If the radio doesn't confirm, the watchdog keeps trying, every tick. Saying so once is
        // enough: when the radio has lost its power, that goes on until it is back.
        if (_cat.TryUnkey())
        {
            _mustUnkey = false;
            if (_unconfirmed)
            {
                _unconfirmed = false;
                Note(LogLevel.Information, "the radio has confirmed that it stopped transmitting");
            }
        }
        else if (!_unconfirmed)
        {
            _unconfirmed = true;
            Note(LogLevel.Error, "THE RADIO HAS NOT CONFIRMED THAT IT STOPPED TRANSMITTING");
        }
    }

    private void Note(LogLevel level, string text)
    {
        _lastEvent = $"{DateTime.Now:HH:mm:ss} {text}";
        _logger.Log(level, "Transmit {Event}", text);
    }
}
