using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using ShackCat.Spectrum;

namespace ShackCat.Client;

/// <summary>
/// The radio's live spectrum, in a window of its own. It has its own connection to the Pi, and
/// another to tune the radio with the mouse. Its choices are kept with the other settings.
/// </summary>
internal sealed class SpectrumForm : Form
{
    private const int DrawMs = 40;
    private const string ColinsProject = "https://github.com/mm5agm/Yaesu_ACC_Spectrum";

    // Enough for a couple of seconds, if this window can't draw for a while.
    private const int WaitingRows = 100;

    private static readonly int[] _rates = [1, 2, 5, 25];
    private static readonly Color _page = Color.FromArgb(18, 22, 26);
    private static readonly Color _text = Color.FromArgb(232, 236, 239);

    private readonly ComboBox _receiver = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 80 };
    private readonly ComboBox _rate = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 60 };
    private readonly CheckBox _smooth = new() { Text = "Smooth", AutoSize = true, Margin = new Padding(12, 6, 3, 3) };
    private readonly CheckBox _automatic = new() { Text = "Automatic level", AutoSize = true, Margin = new Padding(12, 6, 3, 3) };
    private readonly CheckBox _audio = new() { Text = "Audio", AutoSize = true, Margin = new Padding(12, 6, 3, 3) };
    private readonly TrackBar _floor = MakeSlider(0, SpectrumPicture.HighestFloor, "Floor");
    private readonly TrackBar _range = MakeSlider(SpectrumPicture.SmallestRange, SpectrumPicture.LargestRange, "Range");
    private readonly Label _state = new() { AutoSize = true, Margin = new Padding(3, 3, 3, 8) };
    private readonly TableLayoutPanel _layout = new() { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 5 };
    private readonly SpectrumView _main = new("Main") { Dock = DockStyle.Fill };
    private readonly SpectrumView _sub = new("Sub") { Dock = DockStyle.Fill };
    private readonly SpectrumView _mainAudio = new("Main", true) { Dock = DockStyle.Fill };
    private readonly SpectrumView _subAudio = new("Sub", true) { Dock = DockStyle.Fill };
    private readonly LinkLabel _credit = new()
    {
        Text = "Spectrum decoding by Colin MM5AGM",
        LinkArea = new LinkArea(21, 12),
        LinkColor = Color.FromArgb(142, 194, 255),
        AutoSize = true,
        Margin = new Padding(3, 6, 3, 0),
    };

    private readonly System.Windows.Forms.Timer _timer = new() { Interval = DrawMs };
    private readonly TrafficMeter _traffic = new();

    private ClientSettings _settings;
    private string _server;
    private Feed? _feed;
    private RadioTuner? _tuner;
    private int _tunerPort;
    private long _bytesCounted;
    private bool _showing;

    public SpectrumForm(ClientSettings settings, string server)
    {
        _settings = settings;
        _server = server;
        Text = "ShackCat spectrum";
        Font = new Font("Segoe UI", 10F);
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = _page;
        ForeColor = _text;
        ClientSize = LogicalToDeviceUnits(new Size(1040, 620));
        foreach (Control control in (Control[])[_receiver, _rate, _floor, _range])
        {
            control.Size = LogicalToDeviceUnits(control.Size);
        }

        MinimumSize = new Size(480, 320);
        Padding = new Padding(8);

        _receiver.Items.AddRange(["Main", "Sub", "Both"]);
        foreach (int every in _rates)
        {
            _rate.Items.Add(SpectrumClient.RowsPerSecond / every);
        }

        FlowLayoutPanel controls = new() { AutoSize = true, Dock = DockStyle.Fill };
        controls.Controls.AddRange([Caption("Receiver"), _receiver, Caption("Rows a second"), _rate, _smooth, _audio, _automatic,
            Caption("Floor"), _floor, Caption("Range"), _range]);
        _layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 0));
        _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _layout.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        _layout.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _layout.Controls.Add(controls, 0, 0);
        _layout.Controls.Add(_state, 0, 1);
        _layout.Controls.Add(_main, 0, 2);
        _layout.Controls.Add(_sub, 0, 3);
        _layout.Controls.Add(_mainAudio, 1, 2);
        _layout.Controls.Add(_subAudio, 1, 3);
        _layout.Controls.Add(_credit, 0, 4);
        foreach (Control control in (Control[])[controls, _state, _credit])
        {
            _layout.SetColumnSpan(control, 2);
        }

        Controls.Add(_layout);
        ShowSettings();

        _receiver.SelectionChangeCommitted += (_, _) => ChangeFeed();
        _rate.SelectionChangeCommitted += (_, _) => ChangeFeed();
        _audio.CheckedChanged += (_, _) => ChangeAudio();
        _smooth.CheckedChanged += (_, _) => ChangeLevels();
        _automatic.CheckedChanged += (_, _) => ChangeAutomatic();
        _floor.ValueChanged += (_, _) => ChangeLevels();
        _range.ValueChanged += (_, _) => ChangeLevels();
        _credit.LinkClicked += (_, _) => OpenColinsProject();
        foreach (SpectrumView view in (SpectrumView[])[_main, _sub])
        {
            bool sub = view == _sub;
            view.TuneAsked += hertz =>
            {
                if (IsLive)
                {
                    _tuner?.Tune(sub, hertz);
                }
            };
            view.StepAsked += change =>
            {
                if (IsLive && view.Picture.Latest is SpectrumRow { HasTuning: true } row)
                {
                    _tuner?.Step(sub, change, row.VfoHz);
                }
            };
        }

        _timer.Tick += (_, _) => TakeRows();
        Shown += (_, _) => Connect();
        FormClosed += (_, _) => Disconnect();
    }

    /// <summary>Changes to other settings, which this window then keeps up to date, or another address.</summary>
    public void Use(ClientSettings settings, string server)
    {
        bool reconnect = server != _server || settings.SpectrumReceivers != ChosenReceivers || settings.SpectrumEvery != ChosenEvery
            || settings.SpectrumAudio != _audio.Checked || settings.RawCatPort != _tunerPort;
        _settings = settings;
        _server = server;
        ShowSettings();
        if (reconnect)
        {
            Connect();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
        }

        base.Dispose(disposing);
    }

    private SpectrumReceivers ChosenReceivers => (SpectrumReceivers)_receiver.SelectedIndex;

    /// <summary>False when the picture is an old one, which says nothing about where the radio is now.</summary>
    private bool IsLive => _feed is Feed feed && feed.Client.IsConnected && feed.Status is SpectrumStatus { FramesPerSecond: > 0 };

    private int ChosenEvery => _rates[_rate.SelectedIndex];

    private static Label Caption(string text)
    {
        return new Label { Text = text, AutoSize = true, Margin = new Padding(12, 7, 0, 3) };
    }

    private static TrackBar MakeSlider(int least, int most, string name)
    {
        return new TrackBar { Minimum = least, Maximum = most, TickStyle = TickStyle.None, AutoSize = false, Width = 100, Height = 28, AccessibleName = name };
    }

    private static void OpenColinsProject()
    {
        try
        {
            using Process? browser = Process.Start(new ProcessStartInfo(ColinsProject) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            // No web browser is set up.
        }
    }

    private void ShowSettings()
    {
        // Setting one control mustn't save the others' old values.
        _showing = true;
        _receiver.SelectedIndex = (int)_settings.SpectrumReceivers;
        int rate = Array.FindLastIndex(_rates, every => every <= _settings.SpectrumEvery);
        _rate.SelectedIndex = Math.Max(0, rate);
        _settings.SpectrumEvery = ChosenEvery;
        _smooth.Checked = _settings.SpectrumSmooth;
        _audio.Checked = _settings.SpectrumAudio;
        _automatic.Checked = _settings.SpectrumAutomatic;
        _floor.Value = _settings.SpectrumFloor;
        _range.Value = _settings.SpectrumRange;
        _showing = false;
        ApplyLevels();
        ShowReceivers();
    }

    private void ChangeAutomatic()
    {
        SpectrumPicture picture = (ChosenReceivers == SpectrumReceivers.Sub ? _sub : _main).Picture;
        if (!_showing && !_automatic.Checked && picture.Latest is not null)
        {
            // Start the slider from what is on the screen.
            _floor.Value = Math.Clamp((int)Math.Round(picture.Lowest), _floor.Minimum, _floor.Maximum);
        }

        ChangeLevels();
    }

    private void ChangeAudio()
    {
        if (!_showing)
        {
            _settings.SpectrumAudio = _audio.Checked;
            ShowReceivers();
            Connect();
        }
    }

    private void ChangeLevels()
    {
        if (_showing)
        {
            return;
        }

        _settings.SpectrumSmooth = _smooth.Checked;
        _settings.SpectrumAutomatic = _automatic.Checked;
        _settings.SpectrumFloor = _floor.Value;
        _settings.SpectrumRange = _range.Value;
        ApplyLevels();
    }

    private void ApplyLevels()
    {
        _floor.Enabled = !_automatic.Checked;
        foreach (SpectrumView view in (SpectrumView[])[_main, _sub])
        {
            view.Picture.Smooth = _smooth.Checked;
            view.Picture.Automatic = _automatic.Checked;
            view.Picture.Floor = _floor.Value;
            view.Picture.Range = _range.Value;
            view.Invalidate();
        }

        // The audio always finds its own level.
        foreach (SpectrumView view in (SpectrumView[])[_mainAudio, _subAudio])
        {
            view.Picture.Smooth = _smooth.Checked;
            view.Invalidate();
        }
    }

    private void ShowReceivers()
    {
        // Not read back from Visible, which is false for everything until the window is open.
        bool main = ChosenReceivers != SpectrumReceivers.Sub;
        bool sub = ChosenReceivers != SpectrumReceivers.Main;
        _main.Visible = main;
        _sub.Visible = sub;
        _mainAudio.Visible = main && _audio.Checked;
        _subAudio.Visible = sub && _audio.Checked;
        _layout.ColumnStyles[0].Width = _audio.Checked ? 72 : 100;
        _layout.ColumnStyles[1].Width = _audio.Checked ? 28 : 0;
        _layout.RowStyles[2].Height = main ? 50 : 0;
        _layout.RowStyles[3].Height = sub ? 50 : 0;
    }

    private void ChangeFeed()
    {
        _settings.SpectrumReceivers = ChosenReceivers;
        _settings.SpectrumEvery = ChosenEvery;
        ShowReceivers();
        Connect();
    }

    private void Connect()
    {
        Disconnect();
        _main.Clear();
        _sub.Clear();
        _mainAudio.Clear();
        _subAudio.Clear();
        _bytesCounted = 0;
        _feed = new Feed(_server, ChosenReceivers, ChosenEvery, _audio.Checked);
        _tunerPort = _settings.RawCatPort;
        _tuner = new RadioTuner(new Uri($"http://{_server}/").Host, _tunerPort);
        _timer.Start();
    }

    private void Disconnect()
    {
        _timer.Stop();
        Feed? feed = _feed;
        _feed = null;
        if (feed is not null)
        {
            _ = feed.Client.DisposeAsync().AsTask();
        }

        RadioTuner? tuner = _tuner;
        _tuner = null;
        if (tuner is not null)
        {
            _ = tuner.DisposeAsync().AsTask();
        }
    }

    private void TakeRows()
    {
        if (_feed is not Feed feed)
        {
            return;
        }

        while (feed.Rows.TryDequeue(out SpectrumRow? row))
        {
            SpectrumView view = row.IsSub ? _sub : _main;
            view.Picture.Add(row);
            view.Invalidate();
        }

        while (feed.Audio.TryDequeue(out AudioSpectrumRow? row))
        {
            SpectrumView view = row.IsSub ? _subAudio : _mainAudio;
            view.Picture.Add(row);
            view.Invalidate();
        }

        long bytes = feed.Client.BytesReceived;
        _traffic.Add((int)(bytes - _bytesCounted));
        _bytesCounted = bytes;
        _traffic.Update();
        ShowState(feed);
    }

    private void ShowState(Feed feed)
    {
        string text = !feed.Client.IsConnected ? feed.Client.State
            : feed.Status is not SpectrumStatus status ? "Connected"
            : status.FramesPerSecond == 0 ? $"No spectrum: {status.Message}"
            : $"Receiving, {_traffic.MegabitsPerSecond:F2} Mbit/s. "
                + $"Rows lost: {status.PacketsMissed} between the Pico and the Pi, {feed.Client.RowsSkipped} left out for a slow network";
        if (_tuner?.Problem is string problem)
        {
            text = $"Not tuned: {problem}. {text}";
        }

        if (_state.Text != text)
        {
            _state.Text = text;
        }
    }

    /// <summary>One connection, and what it has brought that isn't drawn yet.</summary>
    private sealed class Feed
    {
        private volatile SpectrumStatus? _status;

        public Feed(string server, SpectrumReceivers receivers, int every, bool audio)
        {
            Client = new SpectrumClient(server, receivers, every, audio);
            Client.StatusReceived += status => _status = status;
            Client.RowReceived += row => Keep(Rows, row);
            Client.AudioReceived += row => Keep(Audio, row);
            Client.Start();
        }

        public SpectrumClient Client { get; }
        public ConcurrentQueue<SpectrumRow> Rows { get; } = new();
        public ConcurrentQueue<AudioSpectrumRow> Audio { get; } = new();
        public SpectrumStatus? Status => _status;

        private static void Keep<T>(ConcurrentQueue<T> waiting, T row)
        {
            waiting.Enqueue(row);
            if (waiting.Count > WaitingRows)
            {
                waiting.TryDequeue(out _);
            }
        }
    }
}
