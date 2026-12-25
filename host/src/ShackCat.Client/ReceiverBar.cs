namespace ShackCat.Client;

/// <summary>One receiver's band and mode, above its spectrum. Shows what the radio is on, whoever set it.</summary>
internal sealed class ReceiverBar : FlowLayoutPanel
{
    private readonly ComboBox _band = MakeList(90);
    private readonly ComboBox _mode = MakeList(120);
    private ReceiverState? _shown;

    public ReceiverBar(string name)
    {
        AutoSize = true;
        Dock = DockStyle.Fill;
        Margin = new Padding(0, 4, 0, 0);
        _band.AccessibleName = $"{name} band";
        _mode.AccessibleName = $"{name} mode";
        _band.Items.AddRange(RadioBand.All);
        _mode.Items.AddRange(RadioMode.All);
        Controls.AddRange([Caption($"{name}:  band"), _band, Caption("mode"), _mode]);
        foreach (ComboBox list in (ComboBox[])[_band, _mode])
        {
            list.Size = LogicalToDeviceUnits(list.Size);

            // Only a choice from the open list counts. Turning the wheel to tune, just off the edge
            // of the spectrum, would otherwise run through the bands.
            list.MouseWheel += (_, e) =>
            {
                if (!list.DroppedDown && e is HandledMouseEventArgs wheel)
                {
                    wheel.Handled = true;
                }
            };
            list.DropDownClosed += (_, _) => BeginInvoke(() => Chosen?.Invoke());
        }

        _band.SelectionChangeCommitted += (_, _) =>
        {
            if (_band.SelectedItem is RadioBand band && _shown is not null && band != RadioBand.Of(_shown.Hertz))
            {
                BandChosen?.Invoke(band);
            }
        };
        _mode.SelectionChangeCommitted += (_, _) =>
        {
            if (_mode.SelectedItem is RadioMode mode && _shown is not null && mode.Code != _shown.Mode)
            {
                ModeChosen?.Invoke(mode);
            }
        };
        ShowState(null);
    }

    public event Action<RadioBand>? BandChosen;
    public event Action<RadioMode>? ModeChosen;

    /// <summary>A list was closed, so it needn't have the keyboard any more.</summary>
    public event Action? Chosen;

    /// <summary>Shows the radio's own band and mode, or nothing if it doesn't answer.</summary>
    public void ShowState(ReceiverState? state)
    {
        // Not while the user is looking through a list.
        if (_band.DroppedDown || _mode.DroppedDown)
        {
            return;
        }

        _shown = state;
        Show(_band, state is null ? -1 : Array.IndexOf(RadioBand.All, RadioBand.Of(state.Hertz)));
        Show(_mode, state is null ? -1 : Array.FindIndex(RadioMode.All, mode => mode.Code == state.Mode));
        _band.Enabled = _mode.Enabled = state is not null;
    }

    private static void Show(ComboBox list, int index)
    {
        if (list.SelectedIndex != index)
        {
            list.SelectedIndex = index;
        }
    }

    private static ComboBox MakeList(int width)
    {
        return new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width, MaxDropDownItems = 15 };
    }

    private static Label Caption(string text)
    {
        return new Label { Text = text, AutoSize = true, Margin = new Padding(8, 7, 0, 3) };
    }
}
