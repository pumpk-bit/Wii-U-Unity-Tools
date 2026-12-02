namespace WiiUUnityTools;

/// <summary>A box for the Wii U common key: shown as dots, and checked as it is typed.</summary>
internal sealed class KeyBox : TableLayoutPanel
{
    private readonly TextBox box = new() { Dock = DockStyle.Fill, UseSystemPasswordChar = true, MaxLength = 40, Margin = new Padding(0, 3, 0, 3), Font = new Font("Consolas", 9.5f), AccessibleName = "Wii U common key" };
    private readonly Label state = new() { AutoSize = false, Dock = DockStyle.Fill, Height = 20, AutoEllipsis = true, ForeColor = MainForm.Muted, Font = new Font("Segoe UI", 8.5f), Margin = new Padding(0, 0, 0, 4), UseMnemonic = false };
    private readonly ToolTip tips = new() { AutoPopDelay = 20000 };

    public KeyBox()
    {
        Dock = DockStyle.Fill;
        AutoSize = true;
        ColumnCount = 2;
        RowCount = 2;
        Margin = Padding.Empty;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var show = new CheckBox { Text = "Show", AutoSize = true, ForeColor = MainForm.Muted, Margin = new Padding(8, 5, 0, 0) };
        show.CheckedChanged += (_, _) => box.UseSystemPasswordChar = !show.Checked;
        tips.SetToolTip(box, "The Wii U common key, 32 hex digits. It is checked as you type, and kept encrypted for this Windows user only.");
        tips.SetToolTip(show, "Shows the key instead of dots");
        Controls.Add(box, 0, 0);
        Controls.Add(show, 1, 0);
        Controls.Add(state, 0, 1);
        SetColumnSpan(state, 2);
        box.TextChanged += (_, _) => Changed();
        Changed();
    }

    /// <summary>The key when it's the right one, else null.</summary>
    public string? Key => RetailPacker.IsCommonKey(box.Text) ? box.Text.Trim() : null;
    public bool Empty => box.Text.Trim().Length == 0;
    public event Action? KeyChanged;
    /// <summary>What is said while the box is empty.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string EmptyText { get => emptyText; set { emptyText = value; Changed(); } }
    private string emptyText = "32 hex digits. The app can't get it for you; it's kept encrypted for this Windows user.";

    private void Changed()
    {
        var text = box.Text.Trim();
        (state.Text, state.ForeColor) = text.Length == 0 ? (emptyText, MainForm.Muted)
            : Key is not null ? ("That's the Wii U common key.", Ui.Good)
            : text.Length < 32 ? ($"{text.Length} of 32 hex digits.", MainForm.Muted)
            : ("That isn't the Wii U common key.", Ui.Warning);
        KeyChanged?.Invoke();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) tips.Dispose();
        base.Dispose(disposing);
    }
}
