using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using ShackCat.Client;

namespace ShackCat.Server.Tests;

/// <summary>Tuning from the client's spectrum window, against a stand-in for the Pi's raw CAT port.</summary>
public sealed class RadioTunerTests
{
    private const long Start = 14_074_000;

    [Fact]
    public async Task AClickTunesTheReceiverThatWasClicked()
    {
        await using FakePi pi = new();
        await using RadioTuner tuner = new("127.0.0.1", pi.Port);

        tuner.Tune(true, 7_030_000);
        await WaitUntil(() => pi.Sub == 7_030_000);
        tuner.Tune(false, 14_200_000);
        await WaitUntil(() => pi.Main == 14_200_000);

        Assert.Equal(7_030_000, pi.Sub);
        Assert.Null(tuner.Problem);
    }

    [Fact]
    public async Task AFastWheelAddsUpWithoutFloodingTheRadio()
    {
        await using FakePi pi = new() { AnswerMs = 50 };
        await using RadioTuner tuner = new("127.0.0.1", pi.Port);

        // The spectrum still shows the old frequency all the while.
        for (int i = 0; i < 200; i++)
        {
            tuner.Step(false, 100, Start);
            await Task.Delay(2);
        }

        await WaitUntil(() => pi.Main == Start + 20_000);
        await Task.Delay(300);

        Assert.Equal(Start + 20_000, pi.Main);
        Assert.InRange(pi.Settings, 1, 40);
    }

    [Fact]
    public async Task FollowsTheRadioWhenSomethingElseTunesIt()
    {
        await using FakePi pi = new();
        await using RadioTuner tuner = new("127.0.0.1", pi.Port);
        tuner.Step(false, 100, Start + 37);
        await WaitUntil(() => pi.Main == Start + 137);

        pi.Main = 21_074_000;
        await Task.Delay(1300);
        tuner.Step(false, -1000, 21_074_000);

        await WaitUntil(() => pi.Main == 21_073_000);
    }

    [Fact]
    public async Task DoesNotTuneWhileTransmittingOrMakeUpForItLater()
    {
        await using FakePi pi = new() { Transmitting = "2" };
        await using RadioTuner tuner = new("127.0.0.1", pi.Port);

        tuner.Step(false, 10_000, Start);
        await WaitUntil(() => tuner.Problem is not null);
        Assert.Contains("transmitting", tuner.Problem, StringComparison.Ordinal);
        Assert.Equal(0, pi.Settings);

        pi.Transmitting = "0";
        await Task.Delay(200);
        Assert.Equal(0, pi.Settings);
        tuner.Step(false, 100, Start);
        await WaitUntil(() => pi.Main == Start + 100);
        await WaitUntil(() => tuner.Problem is null);
    }

    [Fact]
    public async Task SaysWhenTheRadioRefuses()
    {
        await using FakePi pi = new() { Refuses = true };
        await using RadioTuner tuner = new("127.0.0.1", pi.Port);

        tuner.Tune(false, 14_200_000);

        await WaitUntil(() => tuner.Problem is not null);
        Assert.Contains("didn't accept", tuner.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConnectsAgainAfterABreak()
    {
        await using FakePi pi = new();
        await using RadioTuner tuner = new("127.0.0.1", pi.Port);
        tuner.Tune(false, 14_100_000);
        await WaitUntil(() => pi.Main == 14_100_000);

        await Task.Delay(100);
        pi.Drop();
        tuner.Tune(false, 14_150_000);

        await WaitUntil(() => pi.Main == 14_150_000);
        Assert.Null(tuner.Problem);
    }

    [Fact]
    public async Task StaysInsideTheRadiosRange()
    {
        await using FakePi pi = new();
        await using RadioTuner tuner = new("127.0.0.1", pi.Port);

        tuner.Step(false, -100_000, 40_000);

        await WaitUntil(() => pi.Main == RadioTuner.MinimumHertz);
    }

    private static async Task WaitUntil(Func<bool> done)
    {
        for (int i = 0; i < 500 && !done(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(done());
    }

    /// <summary>Answers TX, FA and FB, as the Pi does for the radio.</summary>
    private sealed class FakePi : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Task _running;
        private volatile TcpClient? _client;
        private long _main = Start;
        private long _sub = 7_000_000;
        private int _settings;

        public FakePi()
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _running = RunAsync();
        }

        public int Port { get; }
        public int AnswerMs { get; init; }
        public bool Refuses { get; init; }
        public string Transmitting { get; set; } = "0";
        public int Settings => Volatile.Read(ref _settings);
        public long Sub => Volatile.Read(ref _sub);

        public long Main
        {
            get => Volatile.Read(ref _main);
            set => Volatile.Write(ref _main, value);
        }

        public void Drop()
        {
            _client?.Dispose();
        }

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            Drop();
            await _running;
        }

        private async Task RunAsync()
        {
            while (true)
            {
                try
                {
                    using TcpClient client = await _listener.AcceptTcpClientAsync();
                    _client = client;
                    await ServeAsync(client.GetStream());
                }
                catch (IOException)
                {
                    // The tuner left, or the test dropped it.
                }
                catch (Exception ex) when (ex is SocketException or InvalidOperationException)
                {
                    // The test is over.
                    return;
                }
            }
        }

        private async Task ServeAsync(NetworkStream stream)
        {
            byte[] data = new byte[1024];
            StringBuilder pending = new();
            int length;
            while ((length = await stream.ReadAsync(data)) > 0)
            {
                foreach (char c in Encoding.ASCII.GetString(data, 0, length))
                {
                    if (c != ';')
                    {
                        pending.Append(c);
                        continue;
                    }

                    string command = pending.ToString();
                    pending.Clear();
                    if (command != "TX")
                    {
                        await Task.Delay(AnswerMs);
                    }

                    await stream.WriteAsync(Encoding.ASCII.GetBytes(Answer(command)));
                }
            }
        }

        private string Answer(string command)
        {
            if (command.Length == 2)
            {
                return command + command switch
                {
                    "TX" => Transmitting,
                    "FA" => Main.ToString("D9", CultureInfo.InvariantCulture),
                    _ => Sub.ToString("D9", CultureInfo.InvariantCulture),
                } + ";";
            }

            Interlocked.Increment(ref _settings);
            if (Refuses)
            {
                return "?;";
            }

            long hertz = long.Parse(command.AsSpan(2), CultureInfo.InvariantCulture);
            if (command.StartsWith("FA", StringComparison.Ordinal))
            {
                Main = hertz;
            }
            else
            {
                Volatile.Write(ref _sub, hertz);
            }

            return "";
        }
    }
}
