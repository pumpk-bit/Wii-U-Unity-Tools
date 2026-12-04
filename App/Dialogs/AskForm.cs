namespace WiiUUnityTools;

/// <summary>A small question: some fields, what is wrong with them, and two buttons.</summary>
internal sealed class AskForm : Form
{
    private readonly FlowLayoutPanel fields = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = Padding.Empty };
    private readonly Label problem = new() { AutoSize = true, MaximumSize = new Size(360, 0), ForeColor = Ui.Warning, Margin = new Padding(0, 6, 0, 0), UseMnemonic = false };
    private readonly Button ok;

    /// <summary>What is wrong, or null. Asked after each change.</summary>
    public Func<string?> Problem = () => null;

    public AskForm(string title, string button)
    {
        Text = title;
        Font = new Font("Segoe UI", 9.5f);
        BackColor = MainForm.Surface;
        ForeColor = MainForm.Ink;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        Icon = AppLogo.Icon;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        ok = MainForm.PrimaryButton(button, 0, 0, (_, _) => { Check(); if (ok!.Enabled) DialogResult = DialogResult.OK; });
        ok.Margin = new Padding(8, 0, 0, 0);
        var cancel = Ui.PlainButton("Cancel", () => DialogResult = DialogResult.Cancel);
        AcceptButton = ok;
        CancelButton = cancel;
        var all = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(20, 16, 20, 16) };
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, Margin = new Padding(0, 12, 0, 0) };
        buttons.Controls.AddRange([cancel, ok]);
        all.Controls.AddRange([fields, problem, buttons]);
        Controls.Add(all);
        Load += (_, _) => Check();
    }

    public void Note(string text) => fields.Controls.Add(new Label { Text = text, AutoSize = true, MaximumSize = new Size(360, 0), ForeColor = MainForm.Muted, Margin = new Padding(0, 0, 0, 8), UseMnemonic = false });

    public TextBox Line(string label, string value, int most = 100)
    {
        Label(label);
        var box = new TextBox { Text = value, Width = 340, MaxLength = most, Margin = new Padding(0, 2, 0, 8) };
        box.TextChanged += (_, _) => Check();
        fields.Controls.Add(box);
        return box;
    }

    public ComboBox Choice(string label, IEnumerable<string> choices, int selected = 0)
    {
        Label(label);
        var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 340, Margin = new Padding(0, 2, 0, 8) };
        box.Items.AddRange([.. choices]);
        if (box.Items.Count > 0) box.SelectedIndex = Math.Clamp(selected, 0, box.Items.Count - 1);
        box.SelectedIndexChanged += (_, _) => Check();
        fields.Controls.Add(box);
        return box;
    }

    public CheckBox Check(string text, bool value)
    {
        var box = new CheckBox { Text = text, Checked = value, AutoSize = true, Margin = new Padding(0, 2, 0, 6) };
        box.CheckedChanged += (_, _) => Check();
        fields.Controls.Add(box);
        return box;
    }

    /// <summary>A button with a color, which is its BackColor.</summary>
    public Button Pick(string label, Color color)
    {
        var line = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 4) };
        var button = new Button { BackColor = color, FlatStyle = FlatStyle.Flat, Size = new Size(64, 26), Cursor = Cursors.Hand, AccessibleName = label, Margin = Padding.Empty };
        button.FlatAppearance.BorderColor = MainForm.Line;
        button.Click += (_, _) =>
        {
            using var dialog = new ColorDialog { Color = button.BackColor, FullOpen = true };
            if (dialog.ShowDialog(this) == DialogResult.OK) button.BackColor = dialog.Color;
        };
        line.Controls.AddRange([button, new Label { Text = label, AutoSize = true, Margin = new Padding(10, 4, 0, 0) }]);
        fields.Controls.Add(line);
        return button;
    }

    private void Label(string text) => fields.Controls.Add(new Label { Text = text, AutoSize = true, ForeColor = MainForm.Muted, Margin = Padding.Empty });

    private void Check()
    {
        problem.Text = Problem() ?? "";
        ok.Enabled = problem.Text == "";
    }

    /// <summary>One line of text, or null.</summary>
    public static string? Text1(IWin32Window owner, string title, string label, string value, Func<string, string?> problem, string button = "OK")
    {
        using var form = new AskForm(title, button);
        var box = form.Line(label, value);
        form.Problem = () => problem(box.Text.Trim());
        return form.ShowDialog(owner) == DialogResult.OK ? box.Text.Trim() : null;
    }
}
