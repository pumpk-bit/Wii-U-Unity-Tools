using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace WiiUUnityTools;

/// <summary>
/// The console's log: from the USB serial cable of a CAT-R or CAT-DEV, or over the network from an Aroma plugin.
/// Each session is also written to a file. It keeps running while other pages are shown.
/// </summary>
internal sealed class LoggingPage : UserControl
{
    private const int MostLines = 200_000, MostShown = 1_500_000;

    private readonly RadioButton usb = Choice("USB serial");
    private readonly RadioButton tcp = Choice("Network (TCP)");
    private readonly Label sourceHint = Hint();
    private readonly ComboBox port = Ui.Quick(new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110, Margin = new Padding(0, 3, 8, 3), AccessibleName = "COM port" });
    private readonly TextBox baud = new() { Width = 70, Margin = new Padding(0, 3, 8, 3), AccessibleName = "Baud" };
    private readonly Label portLabel = Ui.FieldLabel("Port");
    private readonly Label baudLabel = Ui.FieldLabel("Baud");
    private readonly Button start;
    private readonly Label state = new() { AutoSize = false, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, ForeColor = MainForm.Muted, UseMnemonic = false };

    private readonly TextBox filter = new() { Width = 220, Margin = new Padding(0, 3, 8, 3), PlaceholderText = "Filter", AccessibleName = "Filter" };
    private readonly CheckBox follow = new() { Text = "Follow", AutoSize = true, Checked = true, Margin = new Padding(0, 6, 12, 0) };
    private readonly TextBox logBox = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, BorderStyle = BorderStyle.None, BackColor = MainForm.Surface, ForeColor = MainForm.Ink, Font = new Font("Consolas", 9), MaxLength = 0 };
    private readonly TextBox command = new() { Dock = DockStyle.Fill, Margin = new Padding(0, 3, 8, 3), PlaceholderText = "A command for the console", AccessibleName = "Command" };
    private readonly Button send;
    private readonly ToolTip tips = new() { AutoPopDelay = 20000 };

    private readonly List<string> lines = [];
    private readonly ConcurrentQueue<string> arrived = new();
    private readonly ConcurrentQueue<(string, bool)> states = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 120 };
    private readonly StringBuilder partial = new();
    private LogSource? source;
    private CancellationTokenSource? stopping;
    private Task? running;
    private StreamWriter? file;
    private int shownChars;

    public LoggingPage()
    {
        Dock = DockStyle.Fill;
        BackColor = MainForm.Canvas;
        start = MainForm.PrimaryButton("Start", 0, 0, (_, _) => Ui.Fire(StartOrStopAsync(), this));
        send = Ui.PlainButton("Send", () => Ui.Fire(SendAsync(), this));
        BuildLayout();

        var saved = AppPaths.Now.Logging;
        (saved.Source == "tcp" ? tcp : usb).Checked = true;
        baud.Text = saved.Baud.ToString(CultureInfo.InvariantCulture);
        FillPorts(saved.Port);
        usb.CheckedChanged += (_, _) => { Remember(); ShowSource(); };
        port.SelectedIndexChanged += (_, _) => Remember();
        baud.TextChanged += (_, _) => Remember();
        filter.TextChanged += (_, _) => ShowAll();
        command.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Ui.Fire(SendAsync(), this); } };
        timer.Tick += (_, _) => Drain();
        ShowSource();
    }

    public bool Running => running is { IsCompleted: false };

    /// <summary>The page is shown again.</summary>
    public void Refreshed()
    {
        if (!Running) { FillPorts(port.SelectedItem as string); ShowSource(); }
    }

    internal Func<string, string?> ChooseSave = name =>
    {
        using var dialog = new SaveFileDialog { FileName = name, Filter = "Log|*.log;*.txt|All files|*.*", InitialDirectory = AppPaths.Logs };
        return dialog.ShowDialog() == DialogResult.OK ? dialog.FileName : null;
    };
    internal Action<string> OpenPath = path => Ui.ShowInExplorer(path);

    // ------------------------------------------------------------ the source

    private bool IsUsb => usb.Checked;

    private void FillPorts(string? select)
    {
        port.Items.Clear();
        var ports = SerialLog.Ports();
        if (CatR.Installed && CatR.Serial().Port is { } catr && !ports.Contains(catr)) ports.Insert(0, catr);
        if (select is not null && !ports.Contains(select)) ports.Insert(0, select);
        foreach (var p in ports) port.Items.Add(p);
        var wanted = CatR.Installed ? CatR.Serial().Port : select;
        port.SelectedItem = wanted is not null && ports.Contains(wanted) ? wanted : ports.FirstOrDefault();
    }

    private void ShowSource()
    {
        var fromCatR = CatR.Installed;
        portLabel.Visible = port.Visible = baudLabel.Visible = baud.Visible = IsUsb;
        port.Enabled = baud.Enabled = IsUsb && !fromCatR && !Running;
        usb.Enabled = tcp.Enabled = !Running;
        if (IsUsb && fromCatR) baud.Text = CatR.Serial().Baud.ToString(CultureInfo.InvariantCulture);
        sourceHint.Text = !IsUsb ? $"From an Aroma plugin that sends the log over TCP {TcpLog.TcpPort}. This app calls out on UDP {TcpLog.BeaconPort} so that the console finds this PC; let the app through the firewall."
            : CatR.ServiceRunning ? "CAT-R and CAT-DEV: through catr's serial service, which has the port now."
            : fromCatR ? $"CAT-R and CAT-DEV: the port and speed of the CAT-R tools ({Path.Combine(CatR.Home, "config.json")})."
            : "CAT-R and CAT-DEV: the console's USB serial cable (Device Manager > Ports).";
        tips.SetToolTip(sourceHint, sourceHint.Text);
        send.Enabled = command.Enabled = Running && source?.CanSend == true;
    }

    private void Remember()
    {
        var settings = AppSettings.Load();
        settings.Logging.Source = IsUsb ? "usb" : "tcp";
        if (!CatR.Installed)
        {
            if (port.SelectedItem is string p) settings.Logging.Port = p;
            if (int.TryParse(baud.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var b) && b > 0) settings.Logging.Baud = b;
        }
        settings.Save();
    }

    // ------------------------------------------------------------ running

    private async Task StartOrStopAsync()
    {
        if (Running)
        {
            await StopAsync();
            return;
        }
        int speed = SerialLog.DefaultBaud;
        if (IsUsb && !int.TryParse(baud.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out speed))
        {
            Say("The baud must be a number, such as 57600.", false);
            return;
        }
        source = IsUsb ? new SerialLog(port.SelectedItem as string, speed) : new TcpLog();
        source.Received += arrived.Enqueue;
        source.State += (what, ok) => states.Enqueue((what, ok));
        try
        {
            Directory.CreateDirectory(AppPaths.Logs);
            var name = Path.Combine(AppPaths.Logs, $"{DateTime.Now:yyyyMMdd-HHmmss}-{source.Name}.log");
            file = new StreamWriter(name, append: false, new UTF8Encoding(false)) { AutoFlush = true };
            tips.SetToolTip(state, $"Written to {name}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { file = null; Say($"The log isn't written to a file: {e.Message}", false); }
        stopping = new CancellationTokenSource();
        start.Text = "Stop";
        timer.Start();
        running = RunAsync(source, stopping.Token);
        ShowSource();
        await running;
        // Only now is it no longer running, so the source and port can be chosen again.
        if (!IsDisposed) ShowSource();
    }

    private async Task RunAsync(LogSource from, CancellationToken stop)
    {
        try { await from.RunAsync(stop); }
        catch (OperationCanceledException) { }
        catch (Exception e) { states.Enqueue((e.Message, false)); }
        finally
        {
            // The last lines still go into the file, with one that didn't end, so that it isn't put before the next session's first.
            if (!IsDisposed)
            {
                Drain();
                if (partial.Length > 0)
                {
                    Add(partial.ToString());
                    partial.Clear();
                }
            }
            file?.Dispose();
            file = null;
        }
        if (IsDisposed) return;
        timer.Stop();
        start.Text = "Start";
        if (stop.IsCancellationRequested) Say("Stopped.", true);
        ShowSource();
    }

    public async Task StopAsync()
    {
        stopping?.Cancel();
        if (running is not null) await running;
    }

    private async Task SendAsync()
    {
        var text = command.Text.Trim();
        if (text.Length == 0 || source is not { CanSend: true } to) return;
        command.Clear();
        Add($"> {text}");
        if (await to.SendAsync(text) is { } problem) Say($"Not sent: {problem}", false);
    }

    /// <summary>What arrived since the last time: into lines, the file and the box.</summary>
    private void Drain()
    {
        var stateChanged = false;
        while (states.TryDequeue(out var s)) { Say(s.Item1, s.Item2); stateChanged = true; }
        // The CAT-R files are only read again when the source says something, not on every tick.
        if (stateChanged) ShowSource();
        else send.Enabled = command.Enabled = Running && source?.CanSend == true;
        if (arrived.IsEmpty) return;
        var text = new StringBuilder();
        while (arrived.TryDequeue(out var piece)) text.Append(piece);
        partial.Append(text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\0", ""));
        var all = partial.ToString();
        var end = all.LastIndexOf('\n');
        if (end < 0) return;
        partial.Clear().Append(all[(end + 1)..]);
        Add(all[..end].Split('\n'));
    }

    private void Add(string line) => Add([line]);

    /// <summary>Keeps the lines and shows those the filter matches, with one change to the box for all of them.</summary>
    private void Add(IReadOnlyList<string> newLines)
    {
        var show = new StringBuilder();
        foreach (var line in newLines)
        {
            lines.Add(line);
            try { file?.WriteLine(line); } catch (IOException) { }
            if (Matches(line)) show.Append(line).Append(Environment.NewLine);
        }
        if (lines.Count > MostLines) lines.RemoveRange(0, lines.Count - MostLines + 10_000);
        if (show.Length == 0) return;
        if (shownChars + show.Length > MostShown) { ShowAll(); return; }
        shownChars += show.Length;
        if (follow.Checked) { logBox.AppendText(show.ToString()); return; }
        // Without moving the view or the selection to the end.
        var (at, length) = (logBox.SelectionStart, logBox.SelectionLength);
        var top = SendMessage(logBox.Handle, GetFirstVisibleLine, 0, 0);
        logBox.AppendText(show.ToString());
        logBox.Select(at, length);
        SendMessage(logBox.Handle, LineScroll, 0, top - SendMessage(logBox.Handle, GetFirstVisibleLine, 0, 0));
    }

    private const int GetFirstVisibleLine = 0x00CE, LineScroll = 0x00B6; // EM_GETFIRSTVISIBLELINE, EM_LINESCROLL

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, int message, nint first, nint second);

    private bool Matches(string line) => filter.Text.Length == 0 || line.Contains(filter.Text, StringComparison.OrdinalIgnoreCase);

    /// <summary>The lines again, as the filter has them; at most the last ones that fit.</summary>
    private void ShowAll()
    {
        var shown = new List<string>();
        var size = 0;
        for (var i = lines.Count - 1; i >= 0 && size < MostShown / 2; i--)
            if (Matches(lines[i])) { shown.Add(lines[i]); size += lines[i].Length + 2; }
        shown.Reverse();
        logBox.Text = shown.Count == 0 ? "" : string.Join(Environment.NewLine, shown) + Environment.NewLine;
        shownChars = logBox.TextLength;
        if (follow.Checked) { logBox.SelectionStart = logBox.TextLength; logBox.ScrollToCaret(); }
    }

    private void Save()
    {
        if (ChooseSave($"wiiu-log-{DateTime.Now:yyyyMMdd-HHmmss}.log") is not { } to) return;
        try
        {
            File.WriteAllLines(to, lines.Where(Matches), new UTF8Encoding(false));
            Say($"Saved {Path.GetFileName(to)}.", true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say(e.Message, false); }
    }

    private void Clear()
    {
        lines.Clear();
        logBox.Clear();
        shownChars = 0;
    }

    private void Say(string text, bool ok)
    {
        if (IsDisposed) return;
        state.Text = text;
        state.ForeColor = ok ? MainForm.Muted : Ui.Warning;
    }

    // ------------------------------------------------------------ the layout

    private void BuildLayout()
    {
        var top = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, BackColor = MainForm.Surface, ColumnCount = 2, RowCount = 3, Padding = new Padding(18, 10, 18, 10), Margin = new Padding(0, 0, 0, 10) };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var choices = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        choices.Controls.AddRange([usb, tcp, portLabel, port, baudLabel, baud]);
        top.Controls.Add(choices, 0, 0);
        start.Anchor = AnchorStyles.Right;
        start.MinimumSize = new Size(90, 0);
        top.Controls.Add(start, 1, 0);
        top.SetRowSpan(start, 2);
        top.Controls.Add(sourceHint, 0, 1);
        state.Height = 22;
        top.Controls.Add(state, 0, 2);
        top.SetColumnSpan(state, 2);

        var card = Ui.Card((SizeType.AutoSize, 0), (SizeType.Percent, 100), (SizeType.AutoSize, 0));
        card.Padding = new Padding(14, 8, 14, 10);
        card.Margin = Padding.Empty;
        var tools = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 6) };
        var clear = Ui.PlainButton("Clear", Clear);
        var save = Ui.PlainButton("Save…", Save);
        var folder = Ui.PlainButton("Open folder", () => { Directory.CreateDirectory(AppPaths.Logs); OpenPath(AppPaths.Logs); });
        foreach (var b in new[] { clear, save, folder }) b.Margin = new Padding(0, 2, 6, 2);
        tools.Controls.AddRange([filter, follow, clear, save, folder]);
        tips.SetToolTip(folder, "Every session is written there as it comes");
        tips.SetToolTip(save, "Saves the lines the filter shows");
        card.Controls.Add(tools, 0, 0);
        var area = new Panel { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle, Margin = Padding.Empty };
        area.Controls.Add(logBox);
        card.Controls.Add(area, 0, 1);
        var commands = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 8, 0, 0) };
        commands.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        commands.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        commands.Controls.Add(command, 0, 0);
        commands.Controls.Add(send, 1, 0);
        tips.SetToolTip(command, "USB: a COS shell command. Network: whatever the plugin understands.");
        tips.SetToolTip(send, "Sends the command to the console (or press Enter). Only while the log is running, and only if the source can take commands.");
        tips.SetToolTip(usb, "The serial port of a CAT-R or CAT-DEV development console, through its USB serial cable");
        tips.SetToolTip(tcp, "A Wii U running Aroma, with Aroma Base Plugin > Debug > \"Enables logging and shell access via TCP\" turned on");
        tips.SetToolTip(port, "The COM port of the console's serial cable, as Device Manager lists it under Ports");
        tips.SetToolTip(baud, $"The serial speed. It must be the console's, or the text comes out garbled; {SerialLog.DefaultBaud} is usual.");
        tips.SetToolTip(start, "Starts or stops reading the log. It keeps running while other pages are shown.");
        tips.SetToolTip(filter, "Shows only the lines that contain this text, in any case");
        tips.SetToolTip(follow, "Keeps the newest lines in view as they come");
        tips.SetToolTip(clear, "Empties the view. The session's log file keeps everything.");
        card.Controls.Add(commands, 0, 2);

        var layout = Ui.Table((SizeType.AutoSize, 0), (SizeType.Percent, 100));
        layout.Controls.Add(top, 0, 0);
        layout.Controls.Add(card, 0, 1);
        Controls.Add(layout);
    }

    private static RadioButton Choice(string text) =>
        new() { Text = text, AutoSize = true, ForeColor = MainForm.Ink, Font = new Font("Segoe UI Semibold", 10, FontStyle.Bold), Margin = new Padding(0, 4, 18, 0) };

    private static Label Hint() => new() { AutoSize = false, Dock = DockStyle.Fill, Height = 20, AutoEllipsis = true, ForeColor = MainForm.Muted, Font = new Font("Segoe UI", 8.5f), Margin = new Padding(0, 4, 0, 0), UseMnemonic = false };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            stopping?.Cancel();
            timer.Dispose();
            tips.Dispose();
            file?.Dispose();
        }
        base.Dispose(disposing);
    }
}
