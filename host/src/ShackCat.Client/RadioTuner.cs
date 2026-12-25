using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;

namespace ShackCat.Client;

/// <summary>
/// Tunes the radio's Main (VFO A) or Sub (VFO B) receiver through the Pi's raw CAT port.
/// </summary>
/// <remarks>
/// It sends one frequency at a time and waits for the radio to confirm it. Those asked for
/// meanwhile replace each other, so a fast mouse wheel never fills the radio's CAT port. It asks
/// before each one whether the radio is transmitting. The connection is made when first needed.
/// </remarks>
internal sealed class RadioTuner : IAsyncDisposable
{
    // FTdx101D receive range.
    public const long MinimumHertz = 30_000;
    public const long MaximumHertz = 75_000_000;

    private static readonly TimeSpan _connectLimit = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan _answerLimit = TimeSpan.FromSeconds(2);

    // Leaves the radio time for other programs' questions.
    private static readonly TimeSpan _betweenSettings = TimeSpan.FromMilliseconds(40);

    // How long the spectrum may take to show a new frequency. Until then, steps count from the
    // frequency last asked for. After that the radio's own counts, whoever set it.
    private static readonly TimeSpan _settleTime = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan _problemTime = TimeSpan.FromSeconds(5);

    private readonly string _host;
    private readonly int _port;
    private readonly Lock _lock = new();
    private readonly Receiver _main = new();
    private readonly Receiver _sub = new();
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _running;
    private volatile string? _problem;
    private long _problemAt;
    private Link? _link;

    public RadioTuner(string host, int port)
    {
        _host = host;
        _port = port;
        _running = Task.Run(RunAsync);
    }

    /// <summary>Why a request in the last few seconds didn't tune the radio, or null.</summary>
    public string? Problem => Stopwatch.GetElapsedTime(Volatile.Read(ref _problemAt)) < _problemTime ? _problem : null;

    public void Tune(bool sub, long hertz)
    {
        lock (_lock)
        {
            Ask(sub, hertz);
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
            Receiver receiver = sub ? _sub : _main;
            bool settled = !receiver.Busy && receiver.Wanted is null && Stopwatch.GetElapsedTime(receiver.Finished) > _settleTime;
            Ask(sub, (settled ? shown : receiver.Asked ?? shown) + change);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        await _running.ConfigureAwait(false);
        _stop.Dispose();
    }

    private void Ask(bool sub, long hertz)
    {
        Receiver receiver = sub ? _sub : _main;
        receiver.Wanted = receiver.Asked = Math.Clamp(hertz, MinimumHertz, MaximumHertz);
        _wake.Writer.TryWrite(true);
    }

    private async Task RunAsync()
    {
        try
        {
            while (await _wake.Reader.WaitToReadAsync(_stop.Token).ConfigureAwait(false))
            {
                _wake.Reader.TryRead(out _);
                while (await TuneWaitingAsync(_main, "FA").ConfigureAwait(false) | await TuneWaitingAsync(_sub, "FB").ConfigureAwait(false))
                {
                    // Each receiver in turn, until neither has anything waiting.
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

    /// <summary>Returns false if nothing was waiting for this receiver.</summary>
    private async Task<bool> TuneWaitingAsync(Receiver receiver, string command)
    {
        if (!Take(receiver, out long hertz))
        {
            return false;
        }

        long? actual = null;
        try
        {
            // A connection kept from before may have died unseen, so that one gets another try.
            bool kept = _link is not null;
            try
            {
                actual = await SetAsync(command, hertz).ConfigureAwait(false);
            }
            catch (Exception ex) when (kept && ex is IOException or SocketException or TimeoutException)
            {
                Take(receiver, out hertz);
                actual = await SetAsync(command, hertz).ConfigureAwait(false);
            }

            // Its smallest step may be 10 Hz.
            _problem = actual is null ? "the radio is transmitting"
                : Math.Abs(actual.Value - hertz) >= 10 ? "the radio didn't accept the frequency"
                : null;
        }
        catch (Exception ex) when (ex is IOException or SocketException or TimeoutException)
        {
            _problem = ex.Message;
        }

        Volatile.Write(ref _problemAt, Stopwatch.GetTimestamp());
        lock (_lock)
        {
            receiver.Busy = false;
            receiver.Finished = Stopwatch.GetTimestamp();
            if (_problem is not null)
            {
                // What was asked for meanwhile counted from a frequency that the radio isn't on.
                receiver.Wanted = null;
                receiver.Asked = null;
            }
        }

        await Task.Delay(_betweenSettings, _stop.Token).ConfigureAwait(false);
        return true;
    }

    /// <summary>Takes the newest frequency asked for. If there is none, <paramref name="hertz"/> is the last one.</summary>
    private bool Take(Receiver receiver, out long hertz)
    {
        lock (_lock)
        {
            bool waiting = receiver.Wanted is not null;
            hertz = receiver.Asked ?? 0;
            receiver.Wanted = null;
            receiver.Busy |= waiting;
            return waiting;
        }
    }

    /// <summary>Returns the frequency that the radio is then on, or null if it is transmitting and wasn't tuned.</summary>
    private async Task<long?> SetAsync(string command, long hertz)
    {
        bool answered = false;
        try
        {
            _link ??= await ConnectAsync().ConfigureAwait(false);
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            limit.CancelAfter(_answerLimit);
            try
            {
                string transmitting = await _link.AskAsync("TX;", "TX", limit.Token).ConfigureAwait(false);
                string actual = transmitting != "0" ? ""
                    : await _link.AskAsync(string.Create(CultureInfo.InvariantCulture, $"{command}{hertz:D9};{command};"), command, limit.Token)
                        .ConfigureAwait(false);
                answered = true;
                return transmitting != "0" ? null
                    : long.TryParse(actual, NumberStyles.None, CultureInfo.InvariantCulture, out long value) ? value
                    : throw new IOException("the radio's answer made no sense");
            }
            catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
            {
                throw new TimeoutException("the radio didn't answer");
            }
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
        catch (Exception ex)
        {
            pi.Dispose();
            if (ex is OperationCanceledException && !_stop.IsCancellationRequested)
            {
                throw new TimeoutException("the Pi didn't answer", ex);
            }

            throw;
        }
    }

    private sealed class Receiver
    {
        /// <summary>Waiting to be sent.</summary>
        public long? Wanted { get; set; }

        /// <summary>The newest one asked for, sent or not.</summary>
        public long? Asked { get; set; }

        public bool Busy { get; set; }

        /// <summary>When the radio last answered, as a <see cref="Stopwatch"/> timestamp.</summary>
        public long Finished { get; set; }
    }

    private sealed class Link(TcpClient pi) : IDisposable
    {
        private readonly NetworkStream _stream = pi.GetStream();
        private readonly byte[] _data = new byte[256];
        private string _received = "";

        /// <summary>Sends commands and returns the first answer that starts with <paramref name="name"/>, without its name.</summary>
        public async Task<string> AskAsync(string commands, string name, CancellationToken stop)
        {
            await _stream.WriteAsync(Encoding.ASCII.GetBytes(commands), stop).ConfigureAwait(false);
            while (true)
            {
                int end = _received.IndexOf(';', StringComparison.Ordinal);
                if (end >= 0)
                {
                    string answer = _received[..end];
                    _received = _received[(end + 1)..];
                    if (answer.StartsWith(name, StringComparison.Ordinal))
                    {
                        return answer[name.Length..];
                    }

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
