using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using ScuLan101.Server;

namespace ScuLan101.Server.Tests;

/// <summary>The PSU switching sequences, against a fake socket and a fake radio: no hardware.</summary>
public sealed class PsuPowerServiceTests
{
    private static readonly PsuTimings _noWaits = new(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero,
        TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30));

    private readonly List<string> _events = [];
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 19, 18, 0, 0, TimeSpan.Zero));
    private readonly FakeSocket _socket;
    private readonly FakeRadio _radio;

    public PsuPowerServiceTests()
    {
        _socket = new FakeSocket(_events);
        _radio = new FakeRadio(_events);
    }

    private PsuPowerService Create(IPowerSocket? socket = null, bool configured = true)
    {
        return new PsuPowerService(configured ? socket ?? _socket : null, "Radios", _radio, _noWaits, _time,
            NullLogger<PsuPowerService>.Instance);
    }

    [Fact]
    public async Task OffLocksTransmitThenSwitchesTheRadioOffThenCutsTheSocket()
    {
        PsuPowerService psu = Create();

        string? problem = await psu.SwitchOffAsync("shack PC", false, CancellationToken.None);

        Assert.Null(problem);
        Assert.Equal(["radio lock", "radio off", "socket off", "socket read"], _events);
        Assert.Equal(PsuPower.Off, psu.Power);
    }

    [Fact]
    public async Task OffWhileTransmittingIsRefusedAndTouchesNothing()
    {
        _radio.Transmitting = true;
        PsuPowerService psu = Create();

        string? problem = await psu.SwitchOffAsync("shack PC", false, CancellationToken.None);

        Assert.Contains("transmitting", problem, StringComparison.Ordinal);
        Assert.Empty(_events);
        Assert.True(_socket.On);
    }

    [Fact]
    public async Task OffIsRefusedWhenTransmitCannotBeLocked()
    {
        _radio.LockRefused = true;
        PsuPowerService psu = Create();

        string? problem = await psu.SwitchOffAsync("shack PC", false, CancellationToken.None);

        Assert.NotNull(problem);
        Assert.Equal(["radio lock"], _events);
        Assert.True(_socket.On);
    }

    [Fact]
    public async Task OffLeavesTheSocketOnWhenTheRadioWontSwitchOff()
    {
        _radio.OffProblem = "the radio didn't switch off";
        PsuPowerService psu = Create();

        string? problem = await psu.SwitchOffAsync("shack PC", false, CancellationToken.None);

        Assert.Contains("left on", problem, StringComparison.Ordinal);
        Assert.DoesNotContain("socket off", _events);
        Assert.True(_socket.On);
    }

    [Fact]
    public async Task OffSkipsCatWhenTheRadioIsAlreadySilent()
    {
        _radio.Answering = false;
        PsuPowerService psu = Create();

        string? problem = await psu.SwitchOffAsync("shack PC", false, CancellationToken.None);

        Assert.Null(problem);
        Assert.Equal(["radio lock", "socket off", "socket read"], _events);
    }

    [Fact]
    public async Task ForcedOffDropsTransmitThenCutsTheSocketEvenWhileTransmitting()
    {
        _radio.Transmitting = true;
        _radio.ForceProblem = "the radio wasn't answering, so the Pi can't tell whether it is off";
        PsuPowerService psu = Create();

        string? problem = await psu.SwitchOffAsync("shack PC", true, CancellationToken.None);

        Assert.Null(problem);
        Assert.Equal(["radio force off", "socket off", "socket read"], _events);
        Assert.False(_socket.On);
    }

    [Fact]
    public async Task OnSwitchesTheSocketThenTheRadio()
    {
        _socket.On = false;
        PsuPowerService psu = Create();

        string? problem = await psu.SwitchOnAsync("shack PC", true, CancellationToken.None);

        Assert.Null(problem);
        Assert.Equal(["socket on", "socket read", "radio on"], _events);
        Assert.Equal(PsuPower.On, psu.Power);
    }

    [Fact]
    public async Task OnWithoutTheRadioLeavesCatAlone()
    {
        _socket.On = false;
        PsuPowerService psu = Create();

        string? problem = await psu.SwitchOnAsync("shack PC", false, CancellationToken.None);

        Assert.Null(problem);
        Assert.Equal(["socket on", "socket read"], _events);
    }

    [Fact]
    public async Task OnDoesntTryTheRadioWhenTheSocketFails()
    {
        _socket.On = false;
        _socket.Fails = true;
        PsuPowerService psu = Create();

        string? problem = await psu.SwitchOnAsync("shack PC", true, CancellationToken.None);

        Assert.Contains("didn't switch on", problem, StringComparison.Ordinal);
        Assert.DoesNotContain("radio on", _events);
        Assert.Equal(PsuPower.Unreachable, psu.Power);
    }

    [Fact]
    public async Task ASocketThatDoesntChangeIsReported()
    {
        _socket.Ignores = true;
        PsuPowerService psu = Create();

        string? problem = await psu.SwitchOffAsync("shack PC", false, CancellationToken.None);

        Assert.Contains("reads On", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SwitchesNeedTenSecondsBetweenThem()
    {
        PsuPowerService psu = Create();
        Assert.Null(await psu.SwitchOffAsync("shack PC", false, CancellationToken.None));
        _events.Clear();

        _time.Advance(TimeSpan.FromSeconds(9));
        string? tooSoon = await psu.SwitchOnAsync("shack PC", true, CancellationToken.None);
        Assert.Contains("wait 1 s", tooSoon, StringComparison.Ordinal);
        Assert.Empty(_events);

        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(await psu.SwitchOnAsync("shack PC", true, CancellationToken.None));
    }

    [Fact]
    public async Task ForcingOffDoesntWaitForTheInterval()
    {
        _socket.On = false;
        PsuPowerService psu = Create();
        Assert.Null(await psu.SwitchOnAsync("shack PC", false, CancellationToken.None));

        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(await psu.SwitchOffAsync("shack PC", true, CancellationToken.None));
        Assert.False(_socket.On);
    }

    [Fact]
    public async Task OnlyOneSequenceRunsAtATime()
    {
        BlockingSocket blocking = new();
        PsuPowerService psu = Create(blocking);

        Task<string?> first = psu.SwitchOffAsync("shack PC", true, CancellationToken.None);
        await blocking.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        string? second = await psu.SwitchOnAsync("laptop", false, CancellationToken.None);
        blocking.Release.SetResult();

        Assert.Contains("already being switched", second, StringComparison.Ordinal);
        Assert.Null(await first.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, blocking.Switches);
    }

    [Fact]
    public async Task NotConfiguredRefusesEverything()
    {
        PsuPowerService psu = Create(configured: false);

        Assert.False(psu.Configured);
        Assert.Contains("not configured", await psu.SwitchOffAsync("shack PC", true, CancellationToken.None),
            StringComparison.Ordinal);
        Assert.Contains("not configured", await psu.SwitchOnAsync("shack PC", true, CancellationToken.None),
            StringComparison.Ordinal);
        Assert.Empty(_events);
    }

    [Fact]
    public async Task RefreshMarksAFailingSocketUnreachableAndRecovers()
    {
        PsuPowerService psu = Create();
        _socket.Fails = true;
        await psu.RefreshAsync(CancellationToken.None);
        Assert.Equal(PsuPower.Unreachable, psu.Power);

        _socket.Fails = false;
        await psu.RefreshAsync(CancellationToken.None);
        Assert.Equal(PsuPower.On, psu.Power);
    }

    private sealed class FakeSocket(List<string> events) : IPowerSocket
    {
        public bool On { get; set; } = true;
        public bool Fails { get; set; }
        public bool Ignores { get; set; }

        public Task<bool> IsOnAsync(CancellationToken cancel)
        {
            if (Fails)
            {
                throw new HttpRequestException("no answer from the strip");
            }

            events.Add("socket read");
            return Task.FromResult(On);
        }

        public Task SwitchAsync(bool on, CancellationToken cancel)
        {
            if (Fails)
            {
                throw new HttpRequestException("no answer from the strip");
            }

            events.Add(on ? "socket on" : "socket off");
            On = Ignores ? On : on;
            return Task.CompletedTask;
        }
    }

    private sealed class BlockingSocket : IPowerSocket
    {
        private bool _on = true;

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Switches { get; private set; }

        public Task<bool> IsOnAsync(CancellationToken cancel) => Task.FromResult(_on);

        public async Task SwitchAsync(bool on, CancellationToken cancel)
        {
            Switches++;
            Entered.SetResult();
            await Release.Task;
            _on = on;
        }
    }

    private sealed class FakeRadio(List<string> events) : IRadioPower
    {
        public bool Transmitting { get; set; }
        public bool Answering { get; set; } = true;
        public bool LockRefused { get; set; }
        public string? OffProblem { get; set; }
        public string? ForceProblem { get; set; }

        public bool TryLockWhileIdle(string reason)
        {
            events.Add("radio lock");
            return !LockRefused;
        }

        public string? SwitchOff()
        {
            events.Add("radio off");
            return OffProblem;
        }

        public string? ForceOff(string by)
        {
            events.Add("radio force off");
            return ForceProblem;
        }

        public string? SwitchOn()
        {
            events.Add("radio on");
            return null;
        }
    }
}
