namespace ScuLan101.Client;

/// <summary>Asks for the name to save a profile under.</summary>
internal sealed class ProfileNameDialog : Form
{
    private const int LongestName = 30;

    private readonly TextBox _name = new() { Width = 320, MaxLength = LongestName };

    public ProfileNameDialog(string title, string message, string name)
    {
        Text = title;
        Font = new Font("Segoe UI", 10F);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        Button save = new() { Text = "Save", AutoSize = true, DialogResult = DialogResult.OK };
        Button cancel = new() { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        FlowLayoutPanel buttons = new() { AutoSize = true, Anchor = AnchorStyles.Right };
        buttons.Controls.AddRange([save, cancel]);
        TableLayoutPanel table = new() { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };
        table.Controls.Add(new Label { Text = message, AutoSize = true, UseMnemonic = false, MaximumSize = new Size(320, 0), Margin = new Padding(3, 3, 3, 8) });
        table.Controls.Add(_name);
        table.Controls.Add(buttons);
        Controls.Add(table);
        AcceptButton = save;
        CancelButton = cancel;

        _name.TextChanged += (_, _) => save.Enabled = ProfileName.Length > 0;
        _name.Text = name;
        save.Enabled = ProfileName.Length > 0;
        Shown += (_, _) => _name.SelectAll();
    }

    public string ProfileName => _name.Text.Trim();
}
