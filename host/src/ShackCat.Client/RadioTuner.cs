using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;

namespace ShackCat.Client;

/// <summary>What the radio last said about one receiver.</summary>
internal sealed record ReceiverState(long Hertz, char Mode);

/// <summary>
/// Sets the frequency, band and mode of the radio's Main (VFO A) or Sub (VFO B) receiver through
/// the Pi's raw CAT port, and asks twice a second what they are, whoever set them.
/// </summary>
/// <remarks>
/// It does one thing at a time and waits for the radio to confirm it. Frequencies asked for
/// meanwhile replace each other, so a fast mouse wheel never fills the radio's CAT port. It asks
/// before each change whether the radio is transmitting.
/// </remarks>
internal sealed class RadioTuner : IAsyncDisposable
{
    // FTdx101D receive range.
    public const long MinimumHertz = 30_000;
    public const long MaximumHertz = 75_000_000;

    private const string Transmitting = "the radio is transmitting";
    private const string NoAnswer = "the radio didn't answer";

    private static readonly TimeSpan _connectLimit = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan _answerLimit = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan _askInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan _retryInterval = TimeSpan.FromSeconds(5);

    // Leaves the radio time for other programs' questions.
    private static readonly TimeSpan _betweenSettings = TimeSpan.FromMilliseconds(40);

    // How long the spectrum may take to show a new frequency. Until then, steps count from the
    // frequency last asked for. After that the radio's own counts, whoever set it.
    private static readonly TimeSpan _settleTime = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan _problemTime = TimeSpan.FromSeconds(5);

    private readonly BandMemory _memory;
    private readonly string _host;
    private readonly int _port;
    private readonly Lock _lock = new();
    private readonly Receiver _main = new(false, "FA", "MD0");
    private readonly Receiver _sub = new(true, "FB", "MD1");
    private readonly Receiver[] _watched;
    private readonly SemaphoreSlim _wake = new(0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _running;
    private volatile string? _problem;
    private long _problemAt;
    private Link? _link;

    /// <param name="host">The Pi.</param>
    /// <param name="port">Its raw CAT port.</param>
    /// <param name="memory">Where each receiver was on each band.</param>
    /// <param name="main">Ask about the Main receiver.</param>
    /// <param name="sub">Ask about the Sub receiver.</param>
    public RadioTuner(string host, int port, BandMemory memory, bool main, bool sub)
    {
        _memory = memory;
        _host = host;
        _port = port;
        _watched = [.. main ? [_main] : (Receiver[])[], .. sub ? [_sub] : (Receiver[])[]];
        _running = Task.Run(RunAsync);
    }

    /// <summary>Why a request in the last few seconds wasn't carried out, or null.</summary>
    public string? Problem => Stopwatch.GetElapsedTime(Volatile.Read(ref _problemAt)) < _problemTime ? _problem : null;

    /// <summary>What the radio last said, or null if it doesn't answer.</summary>
    public ReceiverState? StateOf(bool sub)
    {
        return Of(sub).State;
    }

    /// <summary>Whether a change of band or mode is on its way, so that <see cref="StateOf"/> is out of date.</summary>
    public bool IsChanging(bool sub)
    {
        lock (_lock)
        {
            return Of(sub).Changing;
        }
    }

    public void Tune(bool sub, long hertz)
    {
        lock (_lock)
        {
            Ask(Of(sub), hertz);
        }
    }

    /// <summary>
    /// Tunes up or down from the frequency last asked for, or from <paramref name="shown"/>, the
    /// radio's own, if nothing was asked for lately.
    /// </summary>
    public void Step(bool sub, long change, long shown)
    {
        lock (_lock)
        {
            Receiver receiver = Of(sub);
            bool settled = !receiver.Busy && receiver.Wanted is null && Stopwatch.GetElapsedTime(receiver.Finished) > _settleTime;
            Ask(receiver, (settled ? shown : receiver.Asked ?? shown) + change);
        }
    }

    /// <summary>Goes to a band, at the frequency and mode where this receiver last was on it.</summary>
    public void SelectBand(bool sub, RadioBand band)
    {
        lock (_lock)
        {
            Receiver receiver = Of(sub);
            receiver.WantedBand = band;
            receiver.ChangingBand = true;
            receiver.WantedMode = null;
            receiver.Wanted = null;
            receiver.Changing = true;
            _wake.Release();
        }
    }

    public void SelectMode(bool sub, RadioMode mode)
    {
        lock (_lock)
        {
            Receiver receiver = Of(sub);
            receiver.WantedMode = mode;
            receiver.Changing = true;
            _wake.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        await _running.ConfigureAwait(false);
        _stop.Dispose();
        _wake.Dispose();
    }

    private Receiver Of(bool sub)
    {
        return sub ? _sub : _main;
    }

    private void Ask(Receiver receiver, long hertz)
    {
        // The picture still shows the old band, so a frequency taken from it would go back there.
        if (!receiver.ChangingBand)
        {
            receiver.Wanted = receiver.Asked = Math.Clamp(hertz, MinimumHertz, MaximumHertz);
            _wake.Release();
        }
    }

    private async Task RunAsync()
    {
        try
        {
            await LookAsync().ConfigureAwait(false);
            while (true)
            {
                if (await _wake.WaitAsync(_link is null ? _retryInterval : _askInterval, _stop.Token).ConfigureAwait(false))
                {
                    while (await ServeAsync(_main).ConfigureAwait(false) | await ServeAsync(_sub).ConfigureAwait(false))
                    {
                        // Each receiver in turn, until neither has anything waiting.
                    }
                }
                else
                {
                    await LookAsync().ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Not needed any more.
        }
        finally
        {
            _link?.Dispose();
        }
    }

    /// <summary>Carries out what was last asked for on one receiver. Returns false if nothing was.</summary>
    private async Task<bool> ServeAsync(Receiver receiver)
    {
        RadioBand? band;
        RadioMode? mode;
        lock (_lock)
        {
            band = receiver.WantedBand;
            mode = band is null ? receiver.WantedMode : null;
            if (band is null && mode is null && receiver.Wanted is null)
            {
                return false;
            }

            receiver.WantedBand = null;
            receiver.WantedMode = band is null ? null : receiver.WantedMode;
            receiver.Busy = true;
            receiver.ChangingBand = band is not null;
        }

        string? problem;
        try
        {
            await PrepareAsync().ConfigureAwait(false);
            problem = band is not null ? await ChangeBandAsync(receiver, band).ConfigureAwait(false)
                : mode is not null ? await ChangeModeAsync(receiver, mode).ConfigureAwait(false)
                : await ChangeFrequencyAsync(receiver).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or TimeoutException)
        {
            problem = ex.Message;
        }

        _problem = problem;
        Volatile.Write(ref _problemAt, Stopwatch.GetTimestamp());
        if ((band is not null || mode is not null) && _link is not null)
        {
            await LookAsync().ConfigureAwait(false);
        }

        lock (_lock)
        {
            receiver.Busy = false;
            receiver.ChangingBand = receiver.WantedBand is not null;
            receiver.Finished = Stopwatch.GetTimestamp();
            if (problem is not null)
            {
                // What was asked for meanwhile counted from a frequency that the radio isn't on.
                receiver.WantedBand = null;
                receiver.ChangingBand = false;
                receiver.WantedMode = null;
                receiver.Wanted = null;
                receiver.Asked = null;
            }
            else if (mode is not null || band is not null)
            {
                // Both move the frequency. Steps go on from the new one.
                receiver.Asked = receiver.Wanted ?? receiver.State?.Hertz;
            }

            receiver.Changing = receiver.WantedBand is not null || receiver.WantedMode is not null;
        }

        await Task.Delay(_betweenSettings, _stop.Token).ConfigureAwait(false);
        return true;
    }

    /// <summary>Makes sure of the connection, and that the radio isn't transmitting.</summary>
    private async Task PrepareAsync()
    {
        // A connection kept from before may have died unseen, so that one gets another try.
        bool kept = _link is not null;
        List<string> answers;
        try
        {
            answers = await TalkAsync("TX;").ConfigureAwait(false);
        }
        catch (Exception ex) when (kept && ex is IOException or SocketException or TimeoutException)
        {
            answers = await TalkAsync("TX;").ConfigureAwait(false);
        }

        string transmitting = Find(answers, "TX") ?? throw new IOException(NoAnswer);
        if (transmitting != "0")
        {
            throw new IOException(Transmitting);
        }
    }

    private async Task<string?> ChangeFrequencyAsync(Receiver receiver)
    {
        long hertz;
        lock (_lock)
        {
            if (receiver.Wanted is not long wanted)
            {
                return null;
            }

            hertz = wanted;
            receiver.Wanted = null;
        }

        string name = receiver.Frequency;
        List<string> answers = await TalkAsync(string.Create(CultureInfo.InvariantCulture, $"{name}{hertz:D9};{name};")).ConfigureAwait(false);

        // Its smallest step may be 10 Hz.
        return ReadHertz(answers, name) is not long actual ? NoAnswer
            : Math.Abs(actual - hertz) >= 10 ? "the radio didn't accept the frequency"
            : null;
    }

    private async Task<string?> ChangeModeAsync(Receiver receiver, RadioMode mode)
    {
        string name = receiver.Mode;
        List<string> answers = await TalkAsync($"{name}{mode.Code};{name};").ConfigureAwait(false);
        return Find(answers, name) is not string actual ? NoAnswer
            : actual != mode.Code.ToString() ? $"the radio didn't change to {mode}"
            : null;
    }

    /// <summary>Goes to where the receiver last was on the band.</summary>
    private async Task<string?> ChangeBandAsync(Receiver receiver, RadioBand band)
    {
        // The last look may be from before the latest tuning.
        if (ReadState(await TalkAsync(receiver.StateQuestions).ConfigureAwait(false), receiver) is not ReceiverState leaving)
        {
            return NoAnswer;
        }

        _memory.Remember(receiver.IsSub, leaving);
        ReceiverState wanted = _memory.Recall(receiver.IsSub, band);
        ReceiverState? actual = null;

        // The mode goes first, because it can move the frequency. The second time is in case the
        // radio brings back a mode of its own when it reaches the band.
        for (int attempt = 0; attempt < 2 && actual != wanted; attempt++)
        {
            string commands = string.Create(CultureInfo.InvariantCulture,
                $"{receiver.Mode}{wanted.Mode};{receiver.Frequency}{wanted.Hertz:D9};{receiver.StateQuestions}");
            actual = ReadState(await TalkAsync(commands).ConfigureAwait(false), receiver);
        }

        return actual is null ? NoAnswer
            : RadioBand.Of(actual.Hertz) != band ? $"the radio didn't change to {band}"
            : actual.Mode != wanted.Mode ? $"the radio didn't change to {RadioMode.Of(wanted.Mode)}"
            : null;
    }

    /// <summary>Asks the radio for its frequencies and modes.</summary>
    private async Task LookAsync()
    {
        try
        {
            List<string> answers = await TalkAsync(string.Concat(_watched.Select(receiver => receiver.StateQuestions))).ConfigureAwait(false);
            foreach (Receiver receiver in _watched)
            {
                ReceiverState? state = ReadState(answers, receiver);

                // A program that sets the mode and then the frequency leaves a mixture in between.
                if (state is not null && state == receiver.State)
                {
                    _memory.Remember(receiver.IsSub, state);
                }

                receiver.State = state;
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or TimeoutException)
        {
            foreach (Receiver receiver in _watched)
            {
                receiver.State = null;
            }
        }
    }

    private static string? Find(List<string> answers, string name)
    {
        return answers.FindLast(answer => answer.StartsWith(name, StringComparison.Ordinal))?[name.Length..];
    }

    private static ReceiverState? ReadState(List<string> answers, Receiver receiver)
    {
        return ReadHertz(answers, receiver.Frequency) is long hertz && Find(answers, receiver.Mode) is [char mode]
            ? new ReceiverState(hertz, mode)
            : null;
    }

    private static long? ReadHertz(List<string> answers, string name)
    {
        return long.TryParse(Find(answers, name), NumberStyles.None, CultureInfo.InvariantCulture, out long hertz) ? hertz : null;
    }

    /// <summary>Sends commands and returns their answers. There are none from a radio that is off.</summary>
    private async Task<List<string>> TalkAsync(string commands)
    {
        bool answered = false;
        try
        {
            _link ??= await ConnectAsync().ConfigureAwait(false);
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            limit.CancelAfter(_answerLimit);
            List<string> answers = await _link.TalkAsync(commands, limit.Token).ConfigureAwait(false);
            answered = true;
            return answers;
        }
        catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
        {
            throw new TimeoutException("the Pi didn't answer");
        }
        finally
        {
            if (!answered)
            {
                // A late answer would be taken for the next one.
                _link?.Dispose();
                _link = null;
            }
        }
    }

    private async Task<Link> ConnectAsync()
    {
        // Closing it drops anything not yet sent, or the radio could be tuned long after a break.
        TcpClient pi = new() { NoDelay = true, LingerState = new LingerOption(true, 0) };
        try
        {
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            limit.CancelAfter(_connectLimit);
            await pi.ConnectAsync(_host, _port, limit.Token).ConfigureAwait(false);
            return new Link(pi);
        }
        catch
        {
            pi.Dispose();
            throw;
        }
    }

    private sealed class Receiver(bool isSub, string frequency, string mode)
    {
        private volatile ReceiverState? _state;

        public bool IsSub => isSub;

        /// <summary>The names of its commands.</summary>
        public string Frequency => frequency;
        public string Mode => mode;
        public string StateQuestions { get; } = $"{frequency};{mode};";

        public ReceiverState? State
        {
            get => _state;
            set => _state = value;
        }

        /// <summary>The next three are waiting to be sent, in this order.</summary>
        public RadioBand? WantedBand { get; set; }
        public RadioMode? WantedMode { get; set; }
        public long? Wanted { get; set; }

        /// <summary>The newest frequency asked for, sent or not.</summary>
        public long? Asked { get; set; }

        public bool Busy { get; set; }

        /// <summary>A band or mode is waiting or being sent.</summary>
        public bool Changing { get; set; }

        /// <summary>The same for a band only.</summary>
        public bool ChangingBand { get; set; }

        /// <summary>When the last request ended, as a <see cref="Stopwatch"/> timestamp.</summary>
        public long Finished { get; set; }
    }

    private sealed class Link(TcpClient pi) : IDisposable
    {
        // The Pi answers this itself, radio or no radio, so it marks the end of the answers.
        private const string EndQuestion = "AI;";
        private const string End = "AI";

        private readonly NetworkStream _stream = pi.GetStream();
        private readonly byte[] _data = new byte[256];
        private string _received = "";

        public async Task<List<string>> TalkAsync(string commands, CancellationToken stop)
        {
            await _stream.WriteAsync(Encoding.ASCII.GetBytes(commands + EndQuestion), stop).ConfigureAwait(false);
            List<string> answers = [];
            while (true)
            {
                int end = _received.IndexOf(';', StringComparison.Ordinal);
                if (end >= 0)
                {
                    string answer = _received[..end];
                    _received = _received[(end + 1)..];
                    if (answer.StartsWith(End, StringComparison.Ordinal))
                    {
                        return answers;
                    }

                    answers.Add(answer);
                    continue;
                }

                int length = await _stream.ReadAsync(_data, stop).ConfigureAwait(false);
                if (length == 0)
                {
                    throw new IOException("the Pi closed the connection");
                }

                _received += Encoding.ASCII.GetString(_data, 0, length);
            }
        }

        public void Dispose()
        {
            pi.Dispose();
        }
    }
}
