using System.Globalization;
using System.Net.Http.Json;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using ShackCat.Protocol;

namespace ShackCat.Client;

/// <summary>
/// Plays the radio's audio from the Pi, shows how the link is doing, and can send transmit
/// audio from a virtual cable. Sending is off each time the program starts.
/// </summary>
internal sealed class MainForm : Form
{
    private const string DefaultOutput = "Windows default output";
    private const string NoInput = "Not chosen";
    private const string NoComPort = "Not used";
    private const int SoundCardMs = 20;

    // Where the automatic buffer starts after changing the link, since the old size no longer applies.
    private const int NewLinkBufferMs = 100;

    private readonly TextBox _server = new() { PlaceholderText = "Pi address:8080" };
    private readonly ComboBox _output = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _input = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _channel = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _linkChoice = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _receiveFormat = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _transmitFormat = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly NumericUpDown _bufferMs = new() { Minimum = 20, Maximum = 500, Increment = 10 };
    private readonly CheckBox _automatic = new() { Text = "Automatic", AutoSize = true, Margin = new Padding(12, 3, 3, 3) };
    private readonly NumericUpDown _silence = new() { Minimum = 0, Maximum = ClientSettings.MaximumSilenceMs, Increment = 100, Width = 80 };
    private readonly NumericUpDown _smallest = new() { Minimum = 40, Maximum = 500, Increment = 10, Width = 80 };
    private readonly NumericUpDown _repeat = new() { Minimum = AudioPacket.ShortestRepeatMs, Maximum = AudioPacket.LongestRepeatMs, Increment = 10, Width = 80 };
    private readonly Button _start = new() { Text = "Start audio", AutoSize = true, Padding = new Padding(16, 4, 16, 4) };
    private readonly Button _reset = new() { Text = "Reset counts", AutoSize = true, Padding = new Padding(8, 4, 8, 4) };
    private readonly CheckBox _send = new() { Text = "Send transmit audio", AutoSize = true, Enabled = false };
    private readonly CheckBox _skipSilence = new() { Text = "Only while there is sound, to save traffic", AutoSize = true };
    private readonly Button _stopTransmit = new() { Text = "Stop transmitting", AutoSize = true, Padding = new Padding(8, 4, 8, 4) };
    private readonly Button _power = new() { Text = "Radio on/off", AutoSize = true, Padding = new Padding(8, 4, 8, 4) };
    private readonly Button _showSpectrum = new() { Text = "Spectrum", AutoSize = true, Padding = new Padding(8, 4, 8, 4) };
    private readonly ComboBox _comPort = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Label _cat = new() { Text = "Off", AutoSize = true };
    private readonly System.Windows.Forms.Timer _catTimer = new() { Interval = 500 };
    private readonly Label _transmit = new() { Text = "Off", AutoSize = true };
    private readonly Label _frequency = new() { Text = "--", AutoSize = true };
    private readonly Label _radio = new() { Text = "Stopped", AutoSize = true };
    private readonly Label _link = new() { Text = "--", AutoSize = true };
    private readonly Label _bufferNeeded = new() { Text = "--", AutoSize = true };
    private readonly Label _bufferNow = new() { Text = "--", AutoSize = true };
    private readonly Label _counts = new() { Text = "--", AutoSize = true };
    private readonly Label _pauseText = new() { Text = "--", AutoSize = true };
    private readonly PauseLog _pauses = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 250 };
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(2) };
    private readonly HttpClient _powerHttp = new(new SocketsHttpHandler { UseProxy = false });
    private readonly Button[] _profileButtons = new Button[ClientProfiles.Count];
    private readonly ToolTip _tips = new();
    private readonly ClientProfiles _profiles;

    private ClientSettings _settings = ClientSettings.Load();

    private JitterBuffer? _buffer;
    private AudioReceiver? _receiver;
    private PlaybackSource? _source;
    private WasapiOut? _player;
    private WasapiCapture? _capture;
    private AudioSender? _sender;
    private CancellationTokenSource? _stopSending;
    private CancellationTokenSource? _stop;
    private CatBridge? _bridge;
    private CancellationTokenSource? _stopBridge;
    private SpectrumForm? _spectrum;
    private DateTime _startedUtc;
    private bool _askingStatus;
    private string? _powerNote;

    public MainForm(ClientProfiles profiles)
    {
        _profiles = profiles;
        Text = "ShackCat audio";
        Font = new Font("Segoe UI", 10F);
        _frequency.Font = new Font("Segoe UI", 22F);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        FlowLayoutPanel buttons = new() { AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        buttons.Controls.AddRange([_start, _power, _showSpectrum, _reset, _stopTransmit]);

        TableLayoutPanel table = new() { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Fill };
        TableLayoutPanel top = new() { AutoSize = true, ColumnCount = 2, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.Controls.Add(_frequency, 0, 0);
        top.Controls.Add(MakeProfileButtons(), 1, 0);
        table.Controls.Add(top, 0, 0);
        table.SetColumnSpan(top, 2);
        AddRow(table, "Radio", _radio);
        AddRow(table, "Pi address", _server);
        AddRow(table, "Play through", _output);
        AddRow(table, "Channel", _channel);
        AddRow(table, "Audio link", _linkChoice);
        FlowLayoutPanel repeat = new() { AutoSize = true };
        repeat.Controls.AddRange([_repeat, new Label { Text = "ms behind, or half the buffer if less", AutoSize = true, Margin = new Padding(3, 6, 3, 3) }]);
        AddRow(table, "Repeat", repeat);
        AddRow(table, "Receive quality", _receiveFormat);
        FlowLayoutPanel bufferSize = new() { AutoSize = true };
        bufferSize.Controls.AddRange([_bufferMs, _automatic]);
        AddRow(table, "Buffer (ms)", bufferSize);
        FlowLayoutPanel smallest = new() { AutoSize = true };
        smallest.Controls.AddRange([_smallest, new Label { Text = "ms, which Automatic never goes below", AutoSize = true, Margin = new Padding(3, 6, 3, 3) }]);
        AddRow(table, "Minimum", smallest);
        FlowLayoutPanel accepted = new() { AutoSize = true };
        accepted.Controls.AddRange([_silence, new Label { Text = "ms lost in 10 minutes, for a smaller buffer", AutoSize = true, Margin = new Padding(3, 6, 3, 3) }]);
        AddRow(table, "Accept", accepted);
        AddRow(table, "Link", _link);
        AddRow(table, "Buffer now", _bufferNow);
        AddRow(table, "Buffer needed", _bufferNeeded);
        AddRow(table, "Counts", _counts);
        AddRow(table, "Pauses", _pauseText);
        AddRow(table, "Send from", _input);
        AddRow(table, "Send quality", _transmitFormat);
        AddRow(table, "", _skipSilence);
        AddRow(table, "", _send);
        AddRow(table, "Transmit", _transmit);
        AddRow(table, "CAT COM port", _comPort);
        AddRow(table, "CAT", _cat);
        AddRow(table, "", buttons);
        Controls.Add(table);

        _server.Width = 340;
        _output.Width = 340;
        _input.Width = 340;
        _comPort.Width = 340;
        _linkChoice.Width = 340;
        _linkChoice.Items.AddRange(["Original (TCP)", "Enhanced (UDP, repeats each block)"]);
        foreach (ComboBox format in (ComboBox[])[_receiveFormat, _transmitFormat])
        {
            format.Width = 340;
            format.Items.AddRange(["Full (48 kHz)", "Narrow (12 kHz, for slow links)"]);
        }

        _channel.Items.AddRange([ChannelChoice.Left, ChannelChoice.Right, ChannelChoice.Both]);
        ShowSettings();
        LoadOutputs();
        LoadInputs();

        _start.Click += (_, _) => StartOrStop();
        _reset.Click += (_, _) => ResetCounts();
        _channel.SelectedIndexChanged += (_, _) => ApplyChannel();
        _bufferMs.ValueChanged += (_, _) => ApplyBuffer();
        _automatic.CheckedChanged += (_, _) => ApplyAutomatic();
        _silence.ValueChanged += (_, _) => ApplySilence();
        _smallest.ValueChanged += (_, _) => ApplySilence();
        _repeat.ValueChanged += (_, _) => ApplyRepeat();
        _linkChoice.SelectionChangeCommitted += (_, _) => ChangeLink();
        _skipSilence.CheckedChanged += (_, _) => SaveFormats();
        _receiveFormat.SelectionChangeCommitted += (_, _) => SaveFormats();
        _transmitFormat.SelectionChangeCommitted += (_, _) => SaveFormats();
        _output.DropDown += (_, _) => LoadOutputs();
        _input.DropDown += (_, _) => LoadInputs();
        _input.SelectionChangeCommitted += (_, _) => SaveInput();
        _comPort.DropDown += (_, _) => LoadComPorts();
        _comPort.SelectionChangeCommitted += (_, _) => SaveComPort();
        _catTimer.Tick += (_, _) => _cat.Text = _bridge?.State ?? "Off";
        _catTimer.Start();
        Shown += (_, _) =>
        {
            StartBridge();
            LoadProfiles();
        };
        _send.CheckedChanged += (_, _) => StartOrStopSending();
        _power.Click += async (_, _) => await ChangePowerAsync();
        _showSpectrum.Click += (_, _) => ShowSpectrum();
        _stopTransmit.Click += async (_, _) => await StopTransmittingAsync();
        _timer.Tick += async (_, _) => await RefreshDisplayAsync();
        FormClosing += (_, _) =>
        {
            // First what the radio depends on, then what only this PC does.
            StopAudio("Stopped");
            _stopBridge?.Cancel();
            _spectrum?.Close();
            SaveBuffer();
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _catTimer.Dispose();
            _http.Dispose();
            _powerHttp.Dispose();
            _tips.Dispose();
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

    /// <summary>Two rows beside the frequency, so that the window stays about as tall.</summary>
    private TableLayoutPanel MakeProfileButtons()
    {
        TableLayoutPanel panel = new() { AutoSize = true, ColumnCount = 2, Margin = Padding.Empty };
        for (int i = 0; i < ClientProfiles.Count; i++)
        {
            int slot = i;
            Button button = new() { Size = LogicalToDeviceUnits(new Size(140, 34)), Margin = new Padding(3, 2, 3, 2), AutoEllipsis = true, UseMnemonic = false };
            button.Click += (_, _) => LoadProfile(slot);
            button.MouseUp += (_, e) =>
            {
                if (e.Button == MouseButtons.Right && button.ClientRectangle.Contains(e.Location))
                {
                    SaveProfile(slot);
                }
            };
            _tips.SetToolTip(button, "Left click: load. Right click: save current settings.");
            _profileButtons[slot] = button;
            panel.Controls.Add(button, i % 2, i / 2);
        }

        ShowProfileNames();
        return panel;
    }

    private void ShowProfileNames()
    {
        for (int slot = 0; slot < ClientProfiles.Count; slot++)
        {
            _profileButtons[slot].Text = _profiles[slot]?.Name ?? $"Profile {slot + 1} (empty)";
        }
    }

    private void LoadProfiles()
    {
        try
        {
            _profiles.Load();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Warn($"The saved profiles couldn't be read: {ex.Message}");
        }

        ShowProfileNames();
    }

    private void SaveProfile(int slot)
    {
        string? oldName = _profiles[slot]?.Name;
        string message = oldName is null ? "Save the current settings as:" : $"Replace \"{oldName}\" with the current settings, as:";
        using ProfileNameDialog dialog = new($"Save profile {slot + 1}", message, oldName ?? $"Profile {slot + 1}");
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        try
        {
            _profiles.Save(slot, dialog.ProfileName, ReadSettings());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Warn($"The profile couldn't be saved: {ex.Message}");
        }

        ShowProfileNames();
    }

    /// <summary>
    /// Changes every setting to the saved ones. Sending transmit audio is stopped before
    /// anything else and stays off: ending that stream makes the Pi stop transmitting. Running
    /// receive audio is stopped for the change and started again afterwards.
    /// </summary>
    private void LoadProfile(int slot)
    {
        if (_profiles[slot] is not ClientProfiles.Profile profile)
        {
            MessageBox.Show(this, $"Profile {slot + 1} is empty. Right click it to save the current settings there.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        ClientSettings settings;
        try
        {
            settings = ReadSettings().With(profile.Settings);
        }
        catch (System.Text.Json.JsonException ex)
        {
            Warn($"\"{profile.Name}\" can't be used: {ex.Message}");
            return;
        }

        bool playing = _player is not null;
        bool sending = _send.Checked;
        _send.Checked = false;

        // Listing the devices can take seconds, so do it while the old audio still plays.
        List<string> missing = KeepPresentDevices(settings);
        if (playing)
        {
            StopAudio("Stopped");
        }

        _settings = settings;
        ShowSettings();
        _output.SelectedIndex = Math.Max(0, _output.Items.IndexOf(settings.OutputDevice));
        _input.SelectedIndex = Math.Max(0, _input.Items.IndexOf(settings.TransmitInput));
        _settings.Save();
        StartBridge();
        UpdateSpectrum();
        _radio.Text = $"Loaded {profile.Name}";
        if (playing)
        {
            StartOrStop();
        }

        if (sending)
        {
            _transmit.Text = "Off, because a profile was loaded";
        }

        if (missing.Count > 0)
        {
            Warn($"\"{profile.Name}\" was loaded, but this computer doesn't have:\n\n{string.Join("\n", missing)}");
        }
    }

    /// <summary>Puts the devices in use now in place of any that this computer doesn't have.</summary>
    private List<string> KeepPresentDevices(ClientSettings settings)
    {
        List<string> missing = [];
        LoadOutputs();
        LoadInputs();
        if (settings.OutputDevice.Length > 0 && !_output.Items.Contains(settings.OutputDevice))
        {
            missing.Add($"{settings.OutputDevice}\nStill playing through: {_output.SelectedItem}");
            settings.OutputDevice = (string)_output.SelectedItem!;
        }

        if (settings.TransmitInput.Length > 0 && !_input.Items.Contains(settings.TransmitInput))
        {
            missing.Add($"{settings.TransmitInput}\nStill sending from: {_input.SelectedItem}");
            settings.TransmitInput = ChosenInput();
        }

        return missing;
    }

    private void Warn(string message)
    {
        MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    /// <summary>The settings as the window shows them, including any not yet in use.</summary>
    private ClientSettings ReadSettings()
    {
        ClientSettings settings = _settings.With([]);
        settings.Server = TryReadServer(_server.Text, out string server) ? server : _server.Text.Trim();
        settings.OutputDevice = (string)_output.SelectedItem!;
        settings.TransmitInput = ChosenInput();
        settings.CatComPort = ChosenComPort();
        settings.Channel = (ChannelChoice)_channel.SelectedItem!;
        settings.Link = (AudioLink)_linkChoice.SelectedIndex;
        settings.ReceiveFormat = (AudioFormat)_receiveFormat.SelectedIndex;
        settings.TransmitFormat = (AudioFormat)_transmitFormat.SelectedIndex;
        settings.SkipSilence = _skipSilence.Checked;
        settings.BufferMs = (int)_bufferMs.Value;
        settings.AutomaticBuffer = _automatic.Checked;
        settings.AcceptedSilenceMs = (int)_silence.Value;
        settings.SmallestMs = (int)_smallest.Value;
        settings.RepeatMs = (int)_repeat.Value;
        return settings;
    }

    /// <summary>All but the sound devices. Only while stopped. A new setting needs a line here and one in <see cref="ReadSettings"/>.</summary>
    private void ShowSettings()
    {
        // The formats go before the check box, which saves all three when it changes.
        _receiveFormat.SelectedIndex = (int)_settings.ReceiveFormat;
        _transmitFormat.SelectedIndex = (int)_settings.TransmitFormat;
        _skipSilence.Checked = _settings.SkipSilence;
        _server.Text = _settings.Server;
        _channel.SelectedIndex = (int)_settings.Channel;
        _linkChoice.SelectedIndex = (int)_settings.Link;
        _repeat.Value = _settings.RepeatMs;
        _repeat.Enabled = _settings.Link == AudioLink.Udp;
        _bufferMs.Value = _settings.BufferMs;
        _automatic.Checked = _settings.AutomaticBuffer;
        _bufferMs.Enabled = !_automatic.Checked;
        _silence.Value = _settings.AcceptedSilenceMs;
        _silence.Enabled = _automatic.Checked;
        _smallest.Value = _settings.SmallestMs;
        _smallest.Enabled = _automatic.Checked;

        // Emptied first, because a filled list keeps its present choice.
        _comPort.Items.Clear();
        LoadComPorts();
    }

    private string ChosenInput()
    {
        return _input.SelectedIndex > 0 ? (string)_input.SelectedItem! : "";
    }

    private string ChosenComPort()
    {
        return _comPort.SelectedIndex > 0 ? (string)_comPort.SelectedItem! : "";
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

    private void LoadInputs()
    {
        string wanted = _input.SelectedItem as string ?? _settings.TransmitInput;
        _input.Items.Clear();

        // No default here: that could be a microphone.
        _input.Items.Add(NoInput);
        using MMDeviceEnumerator devices = new();
        foreach (MMDevice device in devices.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            using (device)
            {
                _input.Items.Add(device.FriendlyName);
            }
        }

        _input.SelectedIndex = Math.Max(0, _input.Items.IndexOf(wanted));
    }

    private void LoadComPorts()
    {
        string wanted = _comPort.SelectedItem as string ?? _settings.CatComPort;
        _comPort.Items.Clear();
        _comPort.Items.Add(NoComPort);
        foreach (string name in System.IO.Ports.SerialPort.GetPortNames().Distinct().Order(StringComparer.OrdinalIgnoreCase))
        {
            _comPort.Items.Add(name);
        }

        // Keep the chosen port even while its driver isn't running.
        if (wanted.Length > 0 && !_comPort.Items.Contains(wanted))
        {
            _comPort.Items.Add(wanted);
        }

        _comPort.SelectedIndex = Math.Max(0, _comPort.Items.IndexOf(wanted));
    }

    private void SaveComPort()
    {
        _settings.CatComPort = ChosenComPort();
        _settings.Save();
        StartBridge();
    }

    /// <summary>Joins the chosen COM port to the Pi, whether or not the audio is running.</summary>
    private void StartBridge()
    {
        string host = TryReadServer(_server.Text, out string server) ? new Uri($"http://{server}/").Host : "";
        bool wanted = _settings.CatComPort.Length > 0 && host.Length > 0;
        if (wanted && _bridge?.Joins(_settings.CatComPort, host, _settings.RawCatPort) == true)
        {
            return;
        }

        CatBridge? last = _bridge;
        _stopBridge?.Cancel();
        _stopBridge = null;
        _bridge = null;
        if (!wanted)
        {
            return;
        }

        // The radio program doesn't know that it's now joined to another address.
        CatBridge bridge = new(_settings.CatComPort, host, _settings.RawCatPort,
            last is not null && last.PortName == _settings.CatComPort && last.ReportsWanted);
        _bridge = bridge;
        _stopBridge = new CancellationTokenSource();
        CancellationToken token = _stopBridge.Token;
        _ = Task.Run(() => bridge.RunAsync(token));
    }

    /// <summary>Opens the spectrum's window. It works whether or not the audio is running.</summary>
    private void ShowSpectrum()
    {
        if (_spectrum is not null)
        {
            _spectrum.WindowState = _spectrum.WindowState == FormWindowState.Minimized ? FormWindowState.Normal : _spectrum.WindowState;
            _spectrum.Activate();
            UpdateSpectrum();
            return;
        }

        if (!TryReadServer(_server.Text, out string server))
        {
            _radio.Text = "Enter the Pi's address first, for example 192.168.1.50:8080";
            return;
        }

        SpectrumForm form = new(_settings, server, new BandMemory(BandMemory.DefaultPath));
        form.FormClosed += (_, _) =>
        {
            _spectrum = null;
            _settings.Save();
        };
        _spectrum = form;
        form.Show();
    }

    /// <summary>Tells an open spectrum window about another address or other settings.</summary>
    private void UpdateSpectrum()
    {
        if (_spectrum is not null && TryReadServer(_server.Text, out string server))
        {
            _spectrum.Use(_settings, server);
        }
    }

    private static MMDevice? FindInput(string name)
    {
        using MMDeviceEnumerator devices = new();
        foreach (MMDevice device in devices.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            if (device.FriendlyName == name)
            {
                return device;
            }

            device.Dispose();
        }

        return null;
    }

    /// <summary>Only possible while stopped, so one link is used at a time.</summary>
    private void ChangeLink()
    {
        AudioLink link = (AudioLink)_linkChoice.SelectedIndex;
        if (link == _settings.Link)
        {
            return;
        }

        _settings.Link = link;
        _repeat.Enabled = link == AudioLink.Udp;
        _settings.Save();
        if (_automatic.Checked)
        {
            _bufferMs.Value = NewLinkBufferMs;
        }
    }

    /// <summary>Each is only possible while its own direction is stopped.</summary>
    private void SaveFormats()
    {
        _settings.ReceiveFormat = (AudioFormat)_receiveFormat.SelectedIndex;
        _settings.TransmitFormat = (AudioFormat)_transmitFormat.SelectedIndex;
        _settings.SkipSilence = _skipSilence.Checked;
        _settings.Save();
    }

    private void SaveInput()
    {
        _settings.TransmitInput = ChosenInput();
        _settings.Save();
    }

    private void StartOrStopSending()
    {
        if (!_send.Checked)
        {
            StopSending();
            return;
        }

        try
        {
            StartSending();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or NotSupportedException or ArgumentException)
        {
            _send.Checked = false;
            _transmit.Text = $"Couldn't open the sound input: {ex.Message}";
        }
    }

    private void StartSending()
    {
        MMDevice? device = _input.SelectedIndex > 0 ? FindInput((string)_input.SelectedItem!) : null;
        if (device is null)
        {
            _send.Checked = false;
            _transmit.Text = "Choose what to send from first";
            return;
        }

        AudioSender sender = new(_settings.Server, (int)_bufferMs.Value, _automatic.Checked, _settings.Link,
            _settings.TransmitFormat, _settings.SkipSilence);
        WasapiCapture capture = new(device, true, SoundCardMs)
        {
            WaveFormat = new WaveFormat(JitterBuffer.SampleRate, 16, 2),
        };
        _capture = capture;
        _sender = sender;
        capture.DataAvailable += (_, e) => sender.Write(e.Buffer.AsSpan(0, e.BytesRecorded));
        capture.RecordingStopped += (_, _) =>
        {
            // Also raised by our own Stop, when there's nothing to report.
            if (capture == _capture)
            {
                _send.Checked = false;
                _transmit.Text = "The sound input stopped";
            }
        };
        capture.StartRecording();
        _stopSending = new CancellationTokenSource();
        CancellationToken token = _stopSending.Token;
        _ = Task.Run(() => sender.RunAsync(token));
        _input.Enabled = false;
        _transmitFormat.Enabled = false;
        _skipSilence.Enabled = false;
    }

    private void StopSending()
    {
        // Ending the stream makes the Pi stop transmitting.
        _stopSending?.Cancel();
        _stopSending = null;
        _sender = null;
        WasapiCapture? capture = _capture;
        _capture = null;
        if (capture is not null)
        {
            // This waits for the sound input, and one that never finishes opening would freeze the window.
            _ = Task.Run(capture.Dispose);
        }

        _input.Enabled = true;
        _transmitFormat.Enabled = true;
        _skipSilence.Enabled = true;
        _transmit.Text = "Off";
    }

    private async Task StopTransmittingAsync()
    {
        _send.Checked = false;
        if (!TryReadServer(_server.Text, out string server))
        {
            return;
        }

        try
        {
            using HttpResponseMessage response = await _http.PostAsync($"http://{server}/transmit/stop", null);
            response.EnsureSuccessStatusCode();
            _transmit.Text = "Stopped";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or ObjectDisposedException)
        {
            _transmit.Text = "THE PI DIDN'T ANSWER: check the radio";
        }
    }

    /// <summary>Switches the radio on if it's off, or off if it's on. Works without starting the audio.</summary>
    private async Task ChangePowerAsync()
    {
        if (!TryReadServer(_server.Text, out string server))
        {
            _radio.Text = "Enter the Pi's address first, for example 192.168.1.50:8080";
            return;
        }

        _power.Enabled = false;
        try
        {
            ServerStatus? status = await _http.GetFromJsonAsync<ServerStatus>($"http://{server}/status");
            bool on = status?.Radio is { RadioOn: true };
            if (on && MessageBox.Show(this, "Switch the radio off?", Text, MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                return;
            }

            _powerNote = on ? "Switching off" : "Switching on, this takes a few seconds";
            _radio.Text = _powerNote;
            using CancellationTokenSource limit = new(TimeSpan.FromSeconds(8));
            using HttpResponseMessage response = await _powerHttp.PostAsync(
                $"http://{server}/power/{(on ? "off" : "on")}", null, limit.Token);
            if (response.StatusCode == System.Net.HttpStatusCode.Conflict)
            {
                _radio.Text = $"Not switched: {await response.Content.ReadAsStringAsync(limit.Token)}";
                await Task.Delay(3000);
                return;
            }

            response.EnsureSuccessStatusCode();
            if (!await WaitForPowerAsync(server, !on))
            {
                _radio.Text = on ? "The radio is still answering" : "The radio hasn't answered: check it has mains power";
                await Task.Delay(3000);
                return;
            }

            _radio.Text = on ? "Switched off" : "Switched on";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or ObjectDisposedException)
        {
            _radio.Text = "The Pi didn't answer";
        }
        finally
        {
            _powerNote = null;
            _power.Enabled = true;
        }
    }

    private async Task<bool> WaitForPowerAsync(string server, bool wanted)
    {
        for (int attempt = 0; attempt < 40; attempt++)
        {
            ServerStatus? status = await _http.GetFromJsonAsync<ServerStatus>($"http://{server}/status");
            if (status?.Radio?.RadioOn == wanted)
            {
                return true;
            }

            await Task.Delay(500);
        }

        return false;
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
            StopAudio("Stopped");
            SaveBuffer();
            return;
        }

        if (!TryReadServer(_server.Text, out string server))
        {
            _radio.Text = "Enter the Pi's address first, for example 192.168.1.50:8080";
            return;
        }

        _server.Text = server;
        if (_settings.Server != server || _bridge is null)
        {
            _settings.Server = server;
            StartBridge();
            UpdateSpectrum();
        }

        _settings.OutputDevice = (string)_output.SelectedItem!;
        _settings.BufferMs = (int)_bufferMs.Value;
        _settings.AutomaticBuffer = _automatic.Checked;
        _settings.AcceptedSilenceMs = (int)_silence.Value;
        _settings.SmallestMs = (int)_smallest.Value;
        _settings.RepeatMs = (int)_repeat.Value;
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
        _buffer = new JitterBuffer(_settings.BufferMs, _settings.ReceiveFormat)
        {
            Automatic = _automatic.Checked,
            AcceptedSilenceMs = (int)_silence.Value,
            SmallestMs = (int)_smallest.Value,
        };
        _source = new PlaybackSource(_buffer, _pauses) { Channel = (ChannelChoice)_channel.SelectedItem! };
        WasapiOut player = new(FindOutput(_settings.OutputDevice), AudioClientShareMode.Shared, true, SoundCardMs);
        _player = player;
        player.PlaybackStopped += (_, e) => OnPlaybackStopped(player, e);
        player.Init(_source);
        player.Play();

        StartReceiver(server);
        _startedUtc = DateTime.UtcNow;
        _start.Text = "Stop audio";
        _server.Enabled = false;
        _output.Enabled = false;
        _linkChoice.Enabled = false;
        _receiveFormat.Enabled = false;
        _send.Enabled = true;
        _timer.Start();
    }

    private void StartReceiver(string server)
    {
        // Only the channel being played is sent, to halve the traffic.
        PacketChannels channels = (ChannelChoice)_channel.SelectedItem! switch
        {
            ChannelChoice.Left => PacketChannels.Left,
            ChannelChoice.Right => PacketChannels.Right,
            _ => PacketChannels.Both,
        };
        _stop = new CancellationTokenSource();
        AudioReceiver receiver = new(server, _buffer!, _pauses, _settings.Link, channels, AudioPriority.RaiseThread)
        {
            RepeatMs = (int)_repeat.Value,
        };
        _receiver = receiver;
        CancellationToken token = _stop.Token;
        _ = Task.Run(() => receiver.RunAsync(token));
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
        _send.Checked = false;
        _send.Enabled = false;
        WasapiOut? player = _player;
        _player = null;
        player?.Dispose();
        _stop?.Cancel();
        _stop = null;
        _receiver = null;
        _start.Text = "Start audio";
        _server.Enabled = true;
        _output.Enabled = true;
        _linkChoice.Enabled = true;
        _receiveFormat.Enabled = true;
        _frequency.Text = "--";
        _link.Text = "--";
        _radio.Text = reason;
    }

    /// <summary>Keeps a buffer size that was changed while playing.</summary>
    private void SaveBuffer()
    {
        _settings.BufferMs = (int)_bufferMs.Value;
        _settings.AutomaticBuffer = _automatic.Checked;
        _settings.AcceptedSilenceMs = (int)_silence.Value;
        _settings.SmallestMs = (int)_smallest.Value;
        _settings.RepeatMs = (int)_repeat.Value;
        _settings.Save();
    }

    private void ResetCounts()
    {
        _buffer?.ResetCounts();
        _receiver?.ResetCounts();
        _pauses.Reset();
        _startedUtc = DateTime.UtcNow;
    }

    private void ApplyChannel()
    {
        _settings.Channel = (ChannelChoice)_channel.SelectedItem!;
        _settings.Save();
        if (_source is not null)
        {
            _source.Channel = (ChannelChoice)_channel.SelectedItem!;
            if (_stop is not null)
            {
                // Ask the Pi for the other channel.
                _stop.Cancel();
                StartReceiver(_settings.Server);
            }
        }
    }

    private void ApplyBuffer()
    {
        // In automatic the buffer sets this number, not the other way round.
        if (_buffer is not null && _player is not null && !_automatic.Checked)
        {
            _buffer.TargetMs = (int)_bufferMs.Value;
            ResetCounts();
        }
    }

    /// <summary>The Pi hears of it within a second.</summary>
    private void ApplyRepeat()
    {
        if (_receiver is not null)
        {
            _receiver.RepeatMs = (int)_repeat.Value;
        }
    }

    private void ApplySilence()
    {
        if (_buffer is not null)
        {
            _buffer.AcceptedSilenceMs = (int)_silence.Value;
            if (_buffer.SmallestMs != (int)_smallest.Value)
            {
                _buffer.SmallestMs = (int)_smallest.Value;
            }
        }
    }

    private void ApplyAutomatic()
    {
        _bufferMs.Enabled = !_automatic.Checked;
        _silence.Enabled = _automatic.Checked;
        _smallest.Enabled = _automatic.Checked;
        if (_buffer is not null)
        {
            _buffer.Automatic = _automatic.Checked;
        }
    }

    /// <summary>Says how small the buffer could have been, and whether the minimum could come down.</summary>
    private string DescribeNeeded(BufferStats stats, TimeSpan elapsed)
    {
        if (stats.NeededMs <= 0)
        {
            return "--";
        }

        if (stats.Gaps > 0)
        {
            return $"At least {Math.Ceiling(stats.NeededMs):F0} ms, to avoid every gap";
        }

        string needed = $"{Math.Ceiling(stats.NeededMs):F0} ms, to avoid every gap";

        // Leave 20 ms to spare, and wait until there has been time for a few storms.
        int enough = Math.Max((int)_smallest.Minimum, (int)Math.Ceiling((stats.NeededMs + 20) / 10) * 10);
        if (!_automatic.Checked || (int)_smallest.Value - enough < 20)
        {
            return needed;
        }

        return elapsed < TimeSpan.FromMinutes(30)
            ? $"{needed} so far"
            : $"{needed}. Minimum could be {enough}";
    }

    private async Task RefreshDisplayAsync()
    {
        if (_buffer is null || _receiver is null)
        {
            return;
        }

        if (_automatic.Checked)
        {
            _bufferMs.Value = Math.Clamp(_buffer.TargetMs, _bufferMs.Minimum, _bufferMs.Maximum);
        }

        BufferStats stats = _buffer.GetStats();
        TimeSpan elapsed = DateTime.UtcNow - _startedUtc;
        _receiver.Traffic.Update();
        _link.Text = _receiver.State + Describe(_receiver.Traffic);
        _bufferNow.Text = $"{stats.LevelMs:F0} ms, lowest {stats.LowestMs:F0} ms, clock correction {stats.DriftPpm:F0} ppm";
        _bufferNeeded.Text = DescribeNeeded(stats, elapsed);
        _counts.Text = $"{stats.Gaps} gaps ({stats.SilenceMs:F0} ms), {stats.Skips} skips, {stats.BlocksLost} blocks lost in {elapsed:h\\:mm\\:ss}"
            + (_receiver.Packets is PacketStats packets
                ? $"\nPackets: {packets.Lost} lost of {packets.Received + packets.Lost}, {packets.Repaired} repaired by repeats {packets.RepeatMs} ms behind"
                : "");
        _pauseText.Text = $"Longest: network {_pauses.LongestMs(PauseSource.Network):F0} ms, sound card {_pauses.LongestMs(PauseSource.SoundCard):F0} ms, this program {_pauses.LongestMs(PauseSource.Program):F0} ms\n"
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
                ShowTransmit(status);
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

    private static string Describe(TrafficMeter traffic)
    {
        return traffic.MegabitsPerSecond > 0 ? $", {traffic.MegabitsPerSecond:F2} Mbit/s" : "";
    }

    private void ShowRadio(RadioStatus? radio)
    {
        // Leave the power button's own messages up until it has finished.
        if (_powerNote is not null)
        {
            return;
        }

        bool on = radio is { RadioOn: true };
        _frequency.Text = on ? (radio!.VfoA / 1e6).ToString("F6", CultureInfo.CurrentCulture) + " MHz" : "--";
        _radio.Text = on ? $"On, {radio!.Mode}, {(radio.Transmitting ? "transmitting" : "receiving")}" : "Switched off, or not answering CAT";
    }

    private void ShowTransmit(ServerStatus? status)
    {
        if (_sender is null || status?.Transmit is not TransmitStatus transmit)
        {
            return;
        }

        double peak = _sender.TakePeak();
        _sender.Traffic.Update();
        string sound = peak > 0 ? $"cable level {20 * Math.Log10(peak):F0} dB" : "no sound from the cable";
        _transmit.Text = status.Radio?.Meters is TransmitMeters meters
            ? $"TRANSMITTING, {sound}\nPower {meters.Power}, ALC {meters.Alc}, SWR {meters.Swr} (each out of 255)"
            : $"{_sender.State}{Describe(_sender.Traffic)}, {sound}\nLimit {transmit.MaximumWatts} W and {transmit.MaximumSeconds} s\nLast: {transmit.LastEvent}";
    }

    private sealed record ServerStatus(RadioStatus? Radio, TransmitStatus? Transmit);

    private sealed record TransmitStatus(bool Enabled, int MaximumWatts, int MaximumSeconds, string LastEvent);

    private sealed record TransmitMeters(int Power, int Alc, int Swr);

    private sealed record RadioStatus(bool RadioOn, long VfoA, string Mode, bool Transmitting, TransmitMeters? Meters);
}
