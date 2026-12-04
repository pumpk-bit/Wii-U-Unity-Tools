namespace WiiUUnityTools;

/// <summary>The first window: choose the game and the build to work on.</summary>
internal sealed class StartForm : Form
{
    /// <param name="change">True when a build is already open and the user wants another one.</param>
    public StartForm(AppSettings settings, bool change = false)
    {
        Text = change ? "Change build" : "WiiU-Unity-Tools";
        StartPosition = change ? FormStartPosition.CenterParent : FormStartPosition.CenterScreen;
        Icon = AppLogo.Icon;
        MinimumSize = new Size(760, 560);
        Size = new Size(1000, 660);
        ShowInTaskbar = !change;
        MinimizeBox = !change;
        BackColor = MainForm.Canvas;
        Font = new Font("Segoe UI", 9.5f);

        Picker = new BuildPicker(settings);
        Picker.BuildChosen += (game, build) =>
        {
            Game = game;
            Build = build;
            DialogResult = DialogResult.OK;
        };

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(28, 22, 28, 22) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(new Label { Text = "Choose a build", AutoSize = true, Font = new Font("Segoe UI Semibold", 19, FontStyle.Bold), ForeColor = MainForm.Ink, Margin = Padding.Empty }, 0, 0);
        layout.Controls.Add(new Label { Text = "Choose a Unity game and one of its builds to work on.", AutoSize = true, ForeColor = MainForm.Muted, Margin = new Padding(2, 2, 0, 16) }, 0, 1);
        layout.Controls.Add(Picker, 0, 2);
        Controls.Add(layout);

        AcceptButton = Picker.OpenButton;
        Shown += (_, _) => Picker.FocusList();
    }

    public BuildPicker Picker { get; }
    public UnityGame? Game { get; private set; }
    public UnityBuild? Build { get; private set; }
}
