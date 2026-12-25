using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using ShackCat.Client;

namespace ShackCat.Server.Tests;

/// <summary>Tuning, bands and modes from the client's spectrum window, against a stand-in for the Pi's raw CAT port.</summary>
public sealed class RadioTunerTests
{
    private const long Start = 14_074_000;

    [Fact]
    public async Task AClickTunesTheReceiverThatWasClicked()
    {
        await using FakePi pi = new();
        await using RadioTuner tuner = new("127.0.0.1", pi.Port, NoMemory(), true, true);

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
        await using RadioTuner tuner = new("127.0.0.1", pi.Port, NoMemory(), true, true);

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
        await using RadioTuner tuner = new("127.0.0.1", pi.Port, NoMemory(), true, true);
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
        await using RadioTuner tuner = new("127.0.0.1", pi.Port, NoMemory(), true, true);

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
        await using RadioTuner tuner = new("127.0.0.1", pi.Port, NoMemory(), true, true);

        tuner.Tune(false, 14_200_000);

        await WaitUntil(() => tuner.Problem is not null);
        Assert.Contains("didn't accept", tuner.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConnectsAgainAfterABreak()
    {
        await using FakePi pi = new();
        await using RadioTuner tuner = new("127.0.0.1", pi.Port, NoMemory(), true, true);
        tuner.Tune(false, 14_100_000);
        await WaitUntil(() => pi.Main == 14_100_000);

        await Task.Delay(100);
        pi.Drop();
        tuner.Tune(false, 14_150_000);

        await WaitUntil(() => pi.Main == 14_150_000);
        Assert.Null(tuner.Problem);
    }

    [Fact]
    public async Task EachReceiverGoesBackToWhereItWasOnABand()
    {
        await using FakePi pi = new();
        string file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            BandMemory memory = new(file);
            await using (RadioTuner tuner = new("127.0.0.1", pi.Port, memory, true, true))
            {
                tuner.Tune(false, 14_074_123);
                tuner.SelectMode(false, RadioMode.Of('C')!);
                await WaitUntil(() => !tuner.IsChanging(false) && pi.Main == 14_074_123);
                await SelectBand(tuner, false, 21_000_000);
                Assert.Equal(new ReceiverState(21_250_000, '2'), tuner.StateOf(false));
                await SelectBand(tuner, true, 14_000_000);
                Assert.Equal(new ReceiverState(14_200_000, '2'), tuner.StateOf(true));
            }

            memory.Save();

            // As after a restart of the program.
            await using RadioTuner next = new("127.0.0.1", pi.Port, new BandMemory(file), true, true);
            await SelectBand(next, false, 14_000_000);
            Assert.Equal(new ReceiverState(14_074_123, 'C'), next.StateOf(false));
            await SelectBand(next, true, 7_000_000);
            Assert.Equal(new ReceiverState(7_000_000, '2'), next.StateOf(true));
            Assert.Null(next.Problem);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task RemembersWhatOtherProgramsTuned()
    {
        await using FakePi pi = new();
        BandMemory memory = NoMemory();
        await using RadioTuner tuner = new("127.0.0.1", pi.Port, memory, true, false);

        pi.Main = 10_136_000;
        await WaitUntil(() => memory.Recall(false, RadioBand.Of(10_100_000)).Hertz == 10_136_000);

        Assert.Equal(0, pi.Settings);
    }

    [Fact]
    public async Task ARadioThatBringsBackItsOwnModeIsCorrected()
    {
        await using FakePi pi = new() { OwnModeOnNewBand = '1' };
        await using RadioTuner tuner = new("127.0.0.1", pi.Port, NoMemory(), true, false);

        await SelectBand(tuner, false, 21_000_000);

        Assert.Equal(new ReceiverState(21_250_000, '2'), tuner.StateOf(false));
        Assert.Null(tuner.Problem);
    }

    [Fact]
    public void ADamagedMemoryIsEmpty()
    {
        string file = Path.GetTempFileName();
        try
        {
            foreach (string text in (string[])["", "{", "[]", "null", """{"main":{"20 m":null,"40 m":{"hertz":14000000,"mode":"USB"},"15 m":{"hertz":21000000,"mode":"X"}}}"""])
            {
                File.WriteAllText(file, text);
                BandMemory memory = new(file);
                Assert.All(RadioBand.All, band => Assert.Equal(band.Start, memory.Recall(false, band)));
            }
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void EveryBandStartsInsideItself()
    {
        Assert.All(RadioBand.All, band =>
        {
            Assert.Equal(band, RadioBand.Of(band.Start.Hertz));
            Assert.NotNull(RadioMode.Of(band.Start.Mode));
        });
    }

    [Fact]
    public async Task TheWheelDoesNotGoBackToTheOldBand()
    {
        await using FakePi pi = new() { AnswerMs = 20 };
        await using RadioTuner tuner = new("127.0.0.1", pi.Port, NoMemory(), true, false);

        tuner.SelectBand(false, RadioBand.Of(21_000_000));
        while (tuner.IsChanging(false))
        {
            // The picture still shows the old band.
            tuner.Step(false, 100, Start);
            await Task.Delay(5);
        }

        tuner.Step(false, 100, Start);
        await WaitUntil(() => pi.Main == 21_250_100);
        await Task.Delay(200);
        Assert.Equal(21_250_100, pi.Main);
    }

    [Fact]
    public async Task ChangesTheMode()
    {
        await using FakePi pi = new();
        await using RadioTuner tuner = new("127.0.0.1", pi.Port, NoMemory(), true, true);

        tuner.SelectMode(true, RadioMode.All.Single(mode => mode.Name == "DATA-U"));
        await WaitUntil(() => !tuner.IsChanging(true));

        Assert.Null(tuner.Problem);
        Assert.Equal('C', tuner.StateOf(true)?.Mode);
        Assert.Equal('2', tuner.StateOf(false)?.Mode);
    }

    [Fact]
    public async Task ChangesNoBandOrModeWhileTransmitting()
    {
        await using FakePi pi = new() { Transmitting = "2" };
        await using RadioTuner tuner = new("127.0.0.1", pi.Port, NoMemory(), true, false);

        tuner.SelectBand(false, RadioBand.Of(21_000_000));
        tuner.SelectMode(false, RadioMode.All[0]);
        await WaitUntil(() => !tuner.IsChanging(false));
        Assert.Contains("transmitting", tuner.Problem, StringComparison.Ordinal);
        pi.Transmitting = "0";
        await Task.Delay(700);

        Assert.Equal(0, pi.Settings);
        Assert.Equal(new ReceiverState(Start, '2'), tuner.StateOf(false));
    }

    [Fact]
    public async Task NoticesWhatOthersChangeAndARadioThatIsOff()
    {
        await using FakePi pi = new();
        await using RadioTuner tuner = new("127.0.0.1", pi.Port, NoMemory(), true, false);
        await WaitUntil(() => tuner.StateOf(false) == new ReceiverState(Start, '2'));

        pi.Main = 50_313_000;
        await WaitUntil(() => tuner.StateOf(false)?.Hertz == 50_313_000);
        pi.Off = true;
        await WaitUntil(() => tuner.StateOf(false) is null);
        tuner.Tune(false, Start);
        await WaitUntil(() => tuner.Problem is not null);
        Assert.Contains("didn't answer", tuner.Problem, StringComparison.Ordinal);
        pi.Off = false;
        await WaitUntil(() => tuner.StateOf(false)?.Hertz == 50_313_000);
    }

    [Fact]
    public async Task SaysWhenTheRadioLacksABand()
    {
        await using FakePi pi = new() { Refuses = true };
        await using RadioTuner tuner = new("127.0.0.1", pi.Port, NoMemory(), true, false);

        tuner.SelectBand(false, RadioBand.Of(70_200_000));
        await WaitUntil(() => !tuner.IsChanging(false));

        Assert.Contains("didn't change to 4 m", tuner.Problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(14_074_000, "20 m")]
    [InlineData(1_800_000, "160 m")]
    [InlineData(1_799_999, "MW")]
    [InlineData(10_000_000, "General")]
    [InlineData(54_000_001, "General")]
    [InlineData(30_000, "General")]
    public void KnowsWhichBandAFrequencyIsIn(long hertz, string band)
    {
        Assert.Equal(band, RadioBand.Of(hertz).Name);
    }

    [Fact]
    public async Task StaysInsideTheRadiosRange()
    {
        await using FakePi pi = new();
        await using RadioTuner tuner = new("127.0.0.1", pi.Port, NoMemory(), true, true);

        tuner.Step(false, -100_000, 40_000);

        await WaitUntil(() => pi.Main == RadioTuner.MinimumHertz);
    }

    /// <summary>In a file that doesn't exist, and isn't made unless it is saved.</summary>
    private static BandMemory NoMemory()
    {
        return new BandMemory(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()));
    }

    private static async Task SelectBand(RadioTuner tuner, bool sub, long hertz)
    {
        tuner.SelectBand(sub, RadioBand.Of(hertz));
        await WaitUntil(() => !tuner.IsChanging(sub));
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
        public bool Off { get; set; }
        public char? OwnModeOnNewBand { get; set; }
        private readonly char[] _modes = ['2', '2'];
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
                    if (command is not ("TX" or "AI"))
                    {
                        await Task.Delay(AnswerMs);
                    }

                    await stream.WriteAsync(Encoding.ASCII.GetBytes(Answer(command)));
                }
            }
        }

        private string Answer(string command)
        {
            if (command == "AI")
            {
                return "AI0;";
            }

            if (Off)
            {
                return "";
            }

            if (command is "MD0" or "MD1")
            {
                return command + _modes[command[2] - '0'] + ";";
            }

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

            if (command.StartsWith("MD", StringComparison.Ordinal))
            {
                _modes[command[2] - '0'] = command[3];
                return "";
            }

            long hertz = long.Parse(command.AsSpan(2), CultureInfo.InvariantCulture);
            if (command.StartsWith("FA", StringComparison.Ordinal))
            {
                if (OwnModeOnNewBand is char mode)
                {
                    _modes[0] = mode;
                    OwnModeOnNewBand = null;
                }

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
