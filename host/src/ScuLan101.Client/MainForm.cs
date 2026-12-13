using System.Globalization;
using System.Net.Http.Json;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace ScuLan101.Client;

/// <summary>Receive only: plays the radio's audio from the Pi and shows how the link is doing.</summary>
internal sealed class MainForm : Form
{
    private const string DefaultOutput = "Windows default output";
    private const int SoundCardMs = 20;

    private readonly TextBox _server = new() { PlaceholderText = "Pi address:8080" };
    private readonly ComboBox _output = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _channel = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly NumericUpDown _bufferMs = new() { Minimum = 20, Maximum = 500, Increment = 10 };
    private readonly Button _start = new() { Text = "Start", AutoSize = true, Padding = new Padding(16, 4, 16, 4) };
    private readonly Button _reset = new() { Text = "Reset counts", AutoSize = true, Padding = new Padding(8, 4, 8, 4) };
    private readonly Label _frequency = new() { Text = "--", AutoSize = true };
    private readonly Label _radio = new() { Text = "Stopped", AutoSize = true };
    private readonly Label _link = new() { Text = "--", AutoSize = true };
    private readonly Label _bufferNow = new() { Text = "--", AutoSize = true };
    private readonly Label _counts = new() { Text = "--", AutoSize = true };
    private readonly Label _pauseText = new() { Text = "--", AutoSize = true };
    private readonly PauseLog _pauses = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 250 };
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(2) };
    private readonly ClientSettings _settings = ClientSettings.Load();

    private JitterBuffer? _buffer;
    private AudioReceiver? _receiver;
    private PlaybackSource? _source;
    private WasapiOut? _player;
    private CancellationTokenSource? _stop;
    private DateTime _startedUtc;
    private bool _askingStatus;

    public MainForm()
    {
        Text = "SCU-LAN101 receive audio";
        Font = new Font("Segoe UI", 10F);
        _frequency.Font = new Font("Segoe UI", 22F);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        FlowLayoutPanel buttons = new() { AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        buttons.Controls.AddRange([_start, _reset]);

        TableLayoutPanel table = new() { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Fill };
        table.Controls.Add(_frequency, 0, 0);
        table.SetColumnSpan(_frequency, 2);
        AddRow(table, "Radio", _radio);
        AddRow(table, "Pi address", _server);
        AddRow(table, "Play through", _output);
        AddRow(table, "Channel", _channel);
        AddRow(table, "Buffer (ms)", _bufferMs);
        AddRow(table, "Link", _link);
        AddRow(table, "Buffer now", _bufferNow);
        AddRow(table, "Counts", _counts);
        AddRow(table, "Pauses", _pauseText);
        AddRow(table, "", buttons);
        Controls.Add(table);

        _server.Width = 340;
        _output.Width = 340;
        _server.Text = _settings.Server;
        _bufferMs.Value = _settings.BufferMs;
        _channel.Items.AddRange([ChannelChoice.Left, ChannelChoice.Right, ChannelChoice.Both]);
        _channel.SelectedIndex = 0;
        LoadOutputs();

        _start.Click += (_, _) => StartOrStop();
        _reset.Click += (_, _) => ResetCounts();
        _channel.SelectedIndexChanged += (_, _) => ApplyChannel();
        _bufferMs.ValueChanged += (_, _) => ApplyBuffer();
        _output.DropDown += (_, _) => LoadOutputs();
        _timer.Tick += async (_, _) => await RefreshDisplayAsync();
        FormClosing += (_, _) =>
        {
            SaveBuffer();
            StopAudio("Stopped");
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _http.Dispose();
        }

        base.Dispose(disposing);
    }

    private static void AddRow(TableLayoutPanel table, string name, Control control)
    {
        int row = Math.Max(table.RowCount, 1);
        table.RowCount = row + 1;
        table.Controls.Add(new Label { Text = name, AutoSize = true, Margin = new Padding(3, 8, 12, 3) }, 0, row);
        control.Margin = new Padding(3, control is Label ? 8 : 4, 3, 3);
        table.Controls.Add(control, 1, row);
    }

    private void LoadOutputs()
    {
        string wanted = _output.SelectedItem as string ?? _settings.OutputDevice;
        _output.Items.Clear();
        _output.Items.Add(DefaultOutput);
        using MMDeviceEnumerator devices = new();
        foreach (MMDevice device in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (device)
            {
                _output.Items.Add(device.FriendlyName);
            }
        }

        _output.SelectedIndex = Math.Max(0, _output.Items.IndexOf(wanted));
    }

    private static MMDevice FindOutput(string name)
    {
        using MMDeviceEnumerator devices = new();
        if (name != DefaultOutput)
        {
            foreach (MMDevice device in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                if (device.FriendlyName == name)
                {
                    return device;
                }

                device.Dispose();
            }
        }

        return devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
    }

    private void StartOrStop()
    {
        if (_player is not null)
        {
            SaveBuffer();
            StopAudio("Stopped");
            return;
        }

        if (!TryReadServer(_server.Text, out string server))
        {
            _radio.Text = "Enter the Pi's address first, for example 192.168.1.50:8080";
            return;
        }

        _server.Text = server;
        _settings.Server = server;
        _settings.OutputDevice = (string)_output.SelectedItem!;
        _settings.BufferMs = (int)_bufferMs.Value;
        _settings.Save();
        try
        {
            StartAudio(server);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or NotSupportedException or ArgumentException)
        {
            StopAudio($"Couldn't open the sound output: {ex.Message}");
        }
    }

    /// <summary>Accepts a bare address, one with a port, or the test page's whole link.</summary>
    private static bool TryReadServer(string text, out string server)
    {
        string entered = text.Trim();
        if (entered.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            entered = entered["http://".Length..];
        }

        entered = entered.TrimEnd('/');
        server = entered.Contains(':') ? entered : $"{entered}:8080";
        return entered.Length > 0 && Uri.TryCreate($"http://{server}/", UriKind.Absolute, out Uri? address)
            && address.Authority.Equals(server, StringComparison.OrdinalIgnoreCase);
    }

    private void StartAudio(string server)
    {
        _pauses.Reset();
        _buffer = new JitterBuffer(_settings.BufferMs);
        _source = new PlaybackSource(_buffer, _pauses) { Channel = (ChannelChoice)_channel.SelectedItem! };
        WasapiOut player = new(FindOutput(_settings.OutputDevice), AudioClientShareMode.Shared, true, SoundCardMs);
        _player = player;
        player.PlaybackStopped += (_, e) => OnPlaybackStopped(player, e);
        player.Init(_source);
        player.Play();

        _stop = new CancellationTokenSource();
        _receiver = new AudioReceiver(server, _buffer, _pauses);
        CancellationToken token = _stop.Token;
        AudioReceiver receiver = _receiver;
        _ = Task.Run(() => receiver.RunAsync(token));
        _startedUtc = DateTime.UtcNow;
        _start.Text = "Stop";
        _server.Enabled = false;
        _output.Enabled = false;
        _timer.Start();
    }

    private void OnPlaybackStopped(WasapiOut player, StoppedEventArgs e)
    {
        // Also raised by our own Stop, when there's nothing to report.
        if (player == _player)
        {
            StopAudio($"The sound output stopped: {e.Exception?.Message ?? "device unavailable"}");
        }
    }

    private void StopAudio(string reason)
    {
        _timer.Stop();
        WasapiOut? player = _player;
        _player = null;
        player?.Dispose();
        _stop?.Cancel();
        _stop = null;
        _receiver = null;
        _start.Text = "Start";
        _server.Enabled = true;
        _output.Enabled = true;
        _frequency.Text = "--";
        _link.Text = "--";
        _radio.Text = reason;
    }

    /// <summary>Keeps a buffer size that was changed while playing.</summary>
    private void SaveBuffer()
    {
        _settings.BufferMs = (int)_bufferMs.Value;
        _settings.Save();
    }

    private void ResetCounts()
    {
        _buffer?.ResetCounts();
        _pauses.Reset();
        _startedUtc = DateTime.UtcNow;
    }

    private void ApplyChannel()
    {
        if (_source is not null)
        {
            _source.Channel = (ChannelChoice)_channel.SelectedItem!;
        }
    }

    private void ApplyBuffer()
    {
        if (_buffer is not null && _player is not null)
        {
            _buffer.TargetMs = (int)_bufferMs.Value;
            ResetCounts();
        }
    }

    private async Task RefreshDisplayAsync()
    {
        if (_buffer is null || _receiver is null)
        {
            return;
        }

        BufferStats stats = _buffer.GetStats();
        TimeSpan elapsed = DateTime.UtcNow - _startedUtc;
        _link.Text = _receiver.State;
        _bufferNow.Text = $"{stats.LevelMs:F0} ms, lowest {stats.LowestMs:F0} ms, clock correction {stats.DriftPpm:F0} ppm";
        _counts.Text = $"{stats.Gaps} gaps, {stats.Skips} skips, {stats.BlocksLost} blocks lost in {elapsed:h\\:mm\\:ss}";
        _pauseText.Text = $"Longest: network {_pauses.LongestMs(PauseSource.Network):F0} ms, sound card {_pauses.LongestMs(PauseSource.SoundCard):F0} ms\n"
            + _pauses.Describe(4).Replace("; ", "\n", StringComparison.Ordinal);
        if (_askingStatus)
        {
            return;
        }

        _askingStatus = true;
        try
        {
            ServerStatus? status = await _http.GetFromJsonAsync<ServerStatus>($"http://{_settings.Server}/status");
            if (_player is not null)
            {
                ShowRadio(status?.Radio);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or ObjectDisposedException)
        {
            if (_player is not null)
            {
                _radio.Text = "No status from the Pi";
            }
        }
        finally
        {
            _askingStatus = false;
        }
    }

    private void ShowRadio(RadioStatus? radio)
    {
        bool on = radio is { RadioOn: true };
        _frequency.Text = on ? (radio!.VfoA / 1e6).ToString("F6", CultureInfo.CurrentCulture) + " MHz" : "--";
        _radio.Text = on ? $"On, {radio!.Mode}, {(radio.Transmitting ? "transmitting" : "receiving")}" : "No CAT reply: is the radio switched on?";
    }

    private sealed record ServerStatus(RadioStatus? Radio);

    private sealed record RadioStatus(bool RadioOn, long VfoA, string Mode, bool Transmitting);
}
