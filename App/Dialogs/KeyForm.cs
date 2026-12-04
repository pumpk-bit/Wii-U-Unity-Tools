namespace WiiUUnityTools;

/// <summary>Asks for the Wii U common key.</summary>
internal sealed class KeyForm : Form
{
    public KeyForm()
    {
        Text = "Wii U common key";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Icon = AppLogo.Icon;
        BackColor = MainForm.Canvas;
        Font = new Font("Segoe UI", 9.5f);
        ClientSize = new Size(560, 190);

        var keyBox = new KeyBox();
        var ok = MainForm.PrimaryButton("Save", 0, 0, (_, _) => { Key = keyBox.Key; DialogResult = DialogResult.OK; });
        ok.Enabled = false;
        keyBox.KeyChanged += () => ok.Enabled = keyBox.Key is not null;
        var cancel = Ui.PlainButton("Cancel", () => DialogResult = DialogResult.Cancel);
        cancel.Height = ok.Height;
        CancelButton = cancel;
        AcceptButton = ok;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(20, 16, 20, 14) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(new Label { Text = "Retail images are packed with the Wii U common key, as CafeSDKDeluxe does. Type or paste it here.", AutoSize = true, MaximumSize = new Size(510, 0), ForeColor = MainForm.Ink, Margin = new Padding(0, 0, 0, 10) }, 0, 0);
        layout.Controls.Add(keyBox, 0, 1);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty };
        ok.Margin = new Padding(8, 0, 0, 0);
        buttons.Controls.AddRange([ok, cancel]);
        layout.Controls.Add(buttons, 0, 2);
        Controls.Add(layout);
    }

    public string? Key { get; private set; }
}
