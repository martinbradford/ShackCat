namespace ScuLan101.Server;

/// <summary>What the PSU service needs from the radio. Each call blocks while the radio answers.</summary>
internal interface IRadioPower
{
    /// <summary>Keyed from here, or transmitting by itself as far as CAT last said.</summary>
    bool Transmitting { get; }

    /// <summary>Whether the radio answered CAT at the last look.</summary>
    bool Answering { get; }

    /// <summary>Locks transmit unless the radio transmits. Returns false while it does.</summary>
    bool TryLockWhileIdle(string reason);

    /// <summary>Switches the radio off by CAT. Returns null once it is off, or the reason it isn't.</summary>
    string? SwitchOff();

    /// <summary>Locks transmit, then sends TX0;PS0; whatever the radio is doing. Returns null if it then stopped answering.</summary>
    string? ForceOff(string by);

    /// <summary>Switches the radio on by CAT. Returns null once the command is sent.</summary>
    string? SwitchOn();
}

/// <summary>The radio as <see cref="TransmitControl"/> and <see cref="CatLink"/> see it.</summary>
internal sealed class RadioPower(TransmitControl transmit, CatLink cat) : IRadioPower
{
    public bool Transmitting => transmit.Keyed || cat.Status.Transmitting;

    public bool Answering => cat.Status.RadioOn;

    public bool TryLockWhileIdle(string reason) => transmit.TryLockWhileIdle(reason);

    public string? SwitchOff() => transmit.TrySwitchRadioOff();

    public string? ForceOff(string by) => transmit.ForceRadioOff(by);

    public string? SwitchOn() => cat.TrySwitchOn();
}

internal enum PsuPower
{
    Unknown,
    On,
    Off,
    Unreachable,
}

/// <summary>Waits in the switching sequences. Tests set them to zero.</summary>
internal sealed record PsuTimings(TimeSpan AfterRadioOff, TimeSpan AfterForcedOff, TimeSpan BeforeRadioOn,
    TimeSpan BetweenSwitches, TimeSpan PollInterval)
{
    public static readonly PsuTimings Normal = new(
        AfterRadioOff: TimeSpan.FromSeconds(5),
        AfterForcedOff: TimeSpan.FromMilliseconds(500),
        BeforeRadioOn: TimeSpan.FromSeconds(5),
        BetweenSwitches: TimeSpan.FromSeconds(10),
        PollInterval: TimeSpan.FromSeconds(30));
}

internal sealed record PsuSwitch(DateTimeOffset At, string By, string Action, string Outcome);

/// <summary>
/// Switches the mains socket of the radio's power supply, a Tapo smart strip, from the dashboard.
/// </summary>
/// <remarks>
/// Off: lock transmit, switch the radio off by CAT, give it a few seconds, then cut the socket. Refused while the
/// radio transmits, or if it won't switch off by CAT, unless forced: forcing sends TX0;PS0; and cuts the socket
/// straight after, for when the radio can't be seen or doesn't answer. On: switch the socket on, then, if wanted,
/// the radio by CAT a few seconds later. One sequence at a time, and at least <see cref="PsuTimings.BetweenSwitches"/>
/// between switches, except to force it off.
/// </remarks>
internal sealed class PsuPowerService : BackgroundService
{
    private readonly IPowerSocket? _socket;
    private readonly IRadioPower _radio;
    private readonly PsuTimings _timings;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly string? _socketName;
    private readonly SemaphoreSlim _sequence = new(1, 1);
    private readonly Lock _lock = new();

    private PsuPower _power = PsuPower.Unknown;
    private DateTimeOffset? _lastSeen;
    private string? _error;
    private string? _step;
    private PsuSwitch? _lastSwitch;
    private DateTimeOffset? _switchedAt;

    public PsuPowerService(IPowerSocket? socket, string? socketName, IRadioPower radio, PsuTimings timings,
        TimeProvider time, ILogger<PsuPowerService> logger)
    {
        _socket = socket;
        _socketName = socketName;
        _radio = radio;
        _timings = timings;
        _time = time;
        _logger = logger;
    }

    public bool Configured => _socket is not null;

    public PsuPower Power
    {
        get
        {
            lock (_lock)
            {
                return _power;
            }
        }
    }

    public object Describe()
    {
        lock (_lock)
        {
            return new
            {
                configured = Configured,
                socket = _socketName,
                power = _power.ToString(),
                lastSeen = _lastSeen,
                error = _error,
                busy = _step,
                lastSwitch = _lastSwitch,
            };
        }
    }

    /// <summary>Reads the socket's state now.</summary>
    public async Task RefreshAsync(CancellationToken cancel)
    {
        if (_socket is null)
        {
            return;
        }

        try
        {
            bool on = await _socket.IsOnAsync(cancel);
            Seen(on ? PsuPower.On : PsuPower.Off);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancel.IsCancellationRequested)
        {
            lock (_lock)
            {
                if (_power != PsuPower.Unreachable)
                {
                    _logger.LogWarning("PSU socket unreachable: {Problem}", ex.Message);
                }

                _power = PsuPower.Unreachable;
                _error = ex.Message;
            }
        }
    }

    /// <summary>Returns null once the socket is off, or the reason it isn't.</summary>
    public async Task<string?> SwitchOffAsync(string by, bool force, CancellationToken cancel)
    {
        return await RunAsync(by, force ? "forced off" : "off", !force, async () =>
        {
            if (force)
            {
                Step("forcing the radio off");
                string? radioProblem = await Task.Run(() => _radio.ForceOff(by), cancel);
                if (radioProblem is not null)
                {
                    _logger.LogWarning("PSU forced off by {By}, although: {Problem}", by, radioProblem);
                }

                await Task.Delay(_timings.AfterForcedOff, _time, cancel);
            }
            else
            {
                if (_radio.Transmitting || !_radio.TryLockWhileIdle($"the PSU being switched off by {by}"))
                {
                    return "the radio is transmitting. Stop it first, or force the PSU off";
                }

                if (_radio.Answering)
                {
                    Step("switching the radio off");
                    string? radioProblem = await Task.Run(_radio.SwitchOff, cancel);
                    if (radioProblem is not null)
                    {
                        return $"the radio didn't switch off ({radioProblem}), so the PSU was left on. Force it off to cut it anyway";
                    }

                    Step("waiting for the radio to settle");
                    await Task.Delay(_timings.AfterRadioOff, _time, cancel);
                }
            }

            Step("cutting the PSU socket");
            return await SwitchSocketAsync(false, cancel);
        }, cancel);
    }

    /// <summary>Returns null once the socket is on (and the radio switched on, if wanted), or what went wrong.</summary>
    public async Task<string?> SwitchOnAsync(string by, bool radioToo, CancellationToken cancel)
    {
        return await RunAsync(by, radioToo ? "on, with the radio" : "on", true, async () =>
        {
            Step("switching the PSU socket on");
            string? problem = await SwitchSocketAsync(true, cancel);
            if (problem is not null || !radioToo)
            {
                return problem;
            }

            Step("waiting for the PSU");
            await Task.Delay(_timings.BeforeRadioOn, _time, cancel);
            Step("switching the radio on");
            string? radioProblem = await Task.Run(_radio.SwitchOn, cancel);
            return radioProblem is null ? null : $"the PSU is on, but the radio wasn't switched on: {radioProblem}";
        }, cancel);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_socket is null)
        {
            _logger.LogInformation("PSU control not configured: set SCULAN101_TAPO_USER, _PASSWORD, _HOST and _SOCKET");
            return;
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                // A sequence under way reads the socket itself.
                if (_sequence.Wait(0, stoppingToken))
                {
                    try
                    {
                        await RefreshAsync(stoppingToken);
                    }
                    finally
                    {
                        _sequence.Release();
                    }
                }

                await Task.Delay(_timings.PollInterval, _time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task<string?> RunAsync(string by, string action, bool keepInterval, Func<Task<string?>> sequence,
        CancellationToken cancel)
    {
        string? problem = null;
        if (_socket is null)
        {
            problem = "PSU control is not configured";
        }
        else if (!_sequence.Wait(0, CancellationToken.None))
        {
            problem = "the PSU is already being switched";
        }

        if (problem is not null)
        {
            Note(by, action, problem);
            return problem;
        }

        try
        {
            TimeSpan wait = keepInterval ? WaitNeeded() : TimeSpan.Zero;
            problem = wait > TimeSpan.Zero
                ? $"the PSU was switched moments ago: wait {Math.Ceiling(wait.TotalSeconds)} s"
                : await sequence();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancel.IsCancellationRequested)
        {
            problem = ex.Message;
        }
        finally
        {
            Step(null);
            _sequence.Release();
        }

        Note(by, action, problem);
        return problem;
    }

    private TimeSpan WaitNeeded()
    {
        lock (_lock)
        {
            return _switchedAt is DateTimeOffset at ? at + _timings.BetweenSwitches - _time.GetUtcNow() : TimeSpan.Zero;
        }
    }

    private async Task<string?> SwitchSocketAsync(bool on, CancellationToken cancel)
    {
        lock (_lock)
        {
            _switchedAt = _time.GetUtcNow();
        }

        try
        {
            await _socket!.SwitchAsync(on, cancel);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancel.IsCancellationRequested)
        {
            await RefreshAsync(cancel);
            return $"the PSU socket didn't switch {(on ? "on" : "off")}: {ex.Message}";
        }

        await RefreshAsync(cancel);
        PsuPower now = Power;
        PsuPower wanted = on ? PsuPower.On : PsuPower.Off;
        return now == wanted ? null : $"the PSU socket was told to switch {(on ? "on" : "off")}, but reads {now}";
    }

    private void Seen(PsuPower power)
    {
        lock (_lock)
        {
            if (_power == PsuPower.Unreachable)
            {
                _logger.LogInformation("PSU socket reachable again: {Power}", power);
            }

            _power = power;
            _lastSeen = _time.GetUtcNow();
            _error = null;
        }
    }

    private void Step(string? step)
    {
        lock (_lock)
        {
            _step = step;
        }
    }

    private void Note(string by, string action, string? problem)
    {
        PsuSwitch record = new(_time.GetUtcNow(), by, action, problem ?? "done");
        lock (_lock)
        {
            _lastSwitch = record;
        }

        if (problem is null)
        {
            _logger.LogWarning("PSU {Action} by {By}", action, by);
        }
        else
        {
            _logger.LogWarning("PSU {Action} by {By} refused or failed: {Problem}", action, by, problem);
        }
    }
}
