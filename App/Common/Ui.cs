using System.Globalization;
using System.Runtime.InteropServices;

namespace WiiUUnityTools;

/// <summary>Layout parts the pages share.</summary>
internal static class Ui
{
    public static Color Warning => Theme.Pick(Color.FromArgb(180, 83, 9), Color.FromArgb(245, 158, 11));
    public static Color Good => Theme.Pick(Color.FromArgb(21, 128, 61), Color.FromArgb(74, 222, 128));

    /// <summary>
    /// Runs work that is started from an event and not awaited. The work handles the errors it expects; any other
    /// one is shown to the user instead of being lost, so a page never just stops responding.
    /// </summary>
    public static async void Fire(Task work, Control owner)
    {
        try { await work; }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (owner.IsDisposed) return;
            owner.UseWaitCursor = false;
            MessageBox.Show(owner.FindForm() ?? (IWin32Window)owner, $"Something went wrong:\n\n{e.Message}", "Wii U Unity Tools", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    public static Label FieldLabel(string text) => new() { Text = text, AutoSize = true, ForeColor = MainForm.Muted, Margin = new Padding(0, 7, 8, 0) };

    public static TextBox Field(int length = 500) => new() { Dock = DockStyle.Fill, MaxLength = length, Margin = new Padding(0, 3, 0, 3), Font = new Font("Segoe UI", 9) };

    /// <summary>A short box for a number, such as seconds or a percentage.</summary>
    public static TextBox NumberField() => new() { Width = 62, MaxLength = 9, Margin = new Padding(0, 3, 0, 3), Font = new Font("Segoe UI", 9) };

    /// <summary>The number in a box, with a point or a comma whatever Windows is set to; null when it isn't one.</summary>
    public static double? ParseNumber(TextBox box) =>
        double.TryParse(box.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>Seconds as the sound boxes show them: at most three decimals, in the user's own format.</summary>
    public static string ShowSeconds(double seconds) => seconds.ToString("0.###", CultureInfo.CurrentCulture);

    /// <summary>The seconds in a sound box as frames at the boot sound's rate; null when it isn't a number.</summary>
    public static int? ParseFrames(TextBox box) => ParseNumber(box) is { } seconds and < 10000 ? (int)Math.Round(seconds * Sound.Rate) : null;

    public static Button PlainButton(string text, Action click)
    {
        var button = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = MainForm.Surface, ForeColor = MainForm.Ink, Font = new Font("Segoe UI Semibold", 8.5f), Cursor = Cursors.Hand, Margin = new Padding(0, 2, 0, 2), Padding = new Padding(8, 0, 8, 0) };
        button.FlatAppearance.BorderColor = MainForm.Line;
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>A size to read, rounded: "1.5 MB".</summary>
    public static string ShowSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0} KB",
        _ => $"{bytes} bytes"
    };

    /// <summary>A size exactly: in MB or KB when it is a whole number of them, else in bytes.</summary>
    public static string ExactSize(ulong bytes) =>
        bytes > 0 && bytes % (1 << 20) == 0 ? $"{bytes >> 20} MB" : bytes > 0 && bytes % (1 << 10) == 0 ? $"{bytes >> 10} KB" : $"{bytes} bytes";

    public static TableLayoutPanel Table(params (SizeType Type, float Size)[] rows)
    {
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = rows.Length, Margin = Padding.Empty };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var (type, size) in rows) table.RowStyles.Add(new RowStyle(type, size));
        return table;
    }

    public static TableLayoutPanel Card(params (SizeType, float)[] rows)
    {
        var card = Table(rows);
        card.BackColor = MainForm.Surface;
        card.Padding = new Padding(18, 10, 18, 8);
        return card;
    }

    /// <summary>A card's heading, with something about it and buttons on the right.</summary>
    public static Control Row(string title, Label info, params ButtonBase[] buttons)
    {
        var row = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 + buttons.Length, RowCount = 1, Margin = Padding.Empty };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.Controls.Add(new Label { Text = title, AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = MainForm.Ink, Font = new Font("Segoe UI Semibold", 11, FontStyle.Bold), Margin = new Padding(0, 0, 14, 0) });
        row.Controls.Add(info);
        foreach (var button in buttons)
        {
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            button.Margin = new Padding(6, 2, 0, 2);
            row.Controls.Add(button);
        }
        return row;
    }

    /// <summary>The bottom of a page: a checkbox, a message and the main button.</summary>
    public static Control Bottom(CheckBox box, Label message, Control button)
    {
        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var texts = Table((SizeType.Percent, 50), (SizeType.Percent, 50));
        box.Anchor = AnchorStyles.Left;
        box.Margin = new Padding(3, 4, 0, 0);
        texts.Controls.Add(box, 0, 0);
        texts.Controls.Add(message, 0, 1);
        button.Anchor = AnchorStyles.Right;
        button.Margin = new Padding(12, 0, 0, 0);
        bottom.Controls.Add(texts, 0, 0);
        bottom.Controls.Add(button, 1, 0);
        return bottom;
    }

    /// <summary>
    /// Puts a page in its place in one piece: it's laid out once and drawn once, instead of again for each of its
    /// controls.
    /// </summary>
    public static void Show(Control host, Action remove, Control page)
    {
        var hidden = host.IsHandleCreated && host.Visible;
        if (hidden) SendMessage(host.Handle, SetRedraw, 0, 0);
        try
        {
            remove();
            var parents = Parents(page).ToArray();
            foreach (var parent in parents) parent.SuspendLayout();
            // A page of its own font keeps it while it isn't shown. Pages that are kept would otherwise get the
            // default one then, and come back with their labels sized for it.
            if (!Equals(page.Font, host.Font)) page.Font = host.Font;
            try { host.Controls.Add(page); }
            finally
            {
                // The inner ones first, so that the outer ones know their sizes.
                for (var i = parents.Length - 1; i >= 0; i--) parents[i].ResumeLayout(false);
                page.PerformLayout();
            }
        }
        finally
        {
            if (hidden)
            {
                SendMessage(host.Handle, SetRedraw, 1, 0);
                RedrawWindow(host.Handle, 0, 0, Invalidate | Erase | AllChildren | UpdateNow);
            }
        }
    }

    /// <summary>
    /// Lists that round themselves to whole items take 30 ms each to make, so this one is sized when it opens.
    /// </summary>
    public static ComboBox Quick(ComboBox box)
    {
        box.IntegralHeight = false;
        box.DropDown += (_, _) => box.DropDownHeight = Math.Clamp(box.Items.Count, 1, 16) * box.ItemHeight + 2;
        return box;
    }

    private static IEnumerable<Control> Parents(Control control) =>
        control.Controls.Count == 0 ? [] : control.Controls.Cast<Control>().SelectMany(Parents).Prepend(control);

    private const int SetRedraw = 0x000B;
    private const uint Invalidate = 1, Erase = 4, AllChildren = 0x80, UpdateNow = 0x100;

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, int message, nint first, nint second);

    [DllImport("user32.dll")]
    private static extern bool RedrawWindow(nint window, nint rectangle, nint region, uint flags);

    public static Label Info() => new() { AutoSize = false, AutoEllipsis = true, Dock = DockStyle.Fill, Height = 22, TextAlign = ContentAlignment.MiddleLeft, ForeColor = MainForm.Muted, Font = new Font("Segoe UI", 9), Margin = Padding.Empty, UseMnemonic = false };

    /// <summary>
    /// Opens a folder, file or website in Windows, as Explorer or the program it belongs to.
    /// </summary>
    /// <exception cref="System.ComponentModel.Win32Exception">It can't be opened.</exception>
    internal static Action<System.Diagnostics.ProcessStartInfo> Start = start => System.Diagnostics.Process.Start(start)?.Dispose();

    /// <summary>A folder in Explorer, or a file selected in its folder.</summary>
    public static void ShowInExplorer(string path, bool select = false)
    {
        try { Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", select ? $"/select,\"{path}\"" : $"\"{path}\"")); }
        catch (System.ComponentModel.Win32Exception) { }
    }

    /// <summary>The one file that is being dropped, or null.</summary>
    public static string? Dropped(DragEventArgs e) =>
        e.Data?.GetData(DataFormats.FileDrop) is string[] { Length: 1 } files && File.Exists(files[0]) ? files[0] : null;
}
