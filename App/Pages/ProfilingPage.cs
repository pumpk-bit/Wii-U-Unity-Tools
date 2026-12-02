using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;

namespace WiiUUnityTools;

/// <summary>Connects the Unity Profiler to a Wii U, shows that frames arrive, and saves them if wanted.</summary>
internal sealed class ProfilingPage : UserControl
{
    private const string HowTo = "Build the title as a Development Build without Autoconnect Profiler, press Start, then start the title. If the Windows firewall asks, let this app through on your network.";
    private const string EditorAddress = "127.0.0.1";

    private readonly Func<UnityBuild> build;
    private readonly Func<UnityGame?> game;
    private readonly ToolTip tips = new() { AutoPopDelay = 20000 };
    private readonly Label wiiu = Value();
    private readonly Label unity = Value();
    private readonly TextBox editor = new() { Text = EditorAddress, Dock = DockStyle.Fill, ReadOnly = true, BackColor = MainForm.Surface, Margin = new Padding(0, 4, 8, 4), Font = new Font("Consolas", 10, FontStyle.Bold), AccessibleName = "Connect the Editor to" };
    private readonly CheckBox save = new() { Text = "Save the files", AutoSize = true, ForeColor = MainForm.Ink, Anchor = AnchorStyles.Left, Margin = new Padding(0, 3, 8, 3) };
    private readonly TextBox folder = new() { Dock = DockStyle.Fill, ReadOnly = true, BackColor = MainForm.Surface, Margin = new Padding(0, 4, 8, 4), Font = new Font("Segoe UI", 9) };
    private readonly Button start;
    private readonly Label message = new() { AutoSize = false, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, ForeColor = MainForm.Muted, Font = new Font("Segoe UI", 8.5f), UseMnemonic = false };
    private readonly Label state = Ui.Info();
    private readonly FrameGraph graph = new() { Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 4) };
    private readonly Label[] numbers = [.. Enumerable.Range(0, 5).Select(_ => new Label { AutoSize = true, ForeColor = MainForm.Ink, Font = new Font("Segoe UI Semibold", 11, FontStyle.Bold), Margin = new Padding(0, 0, 0, 2), Text = "—", UseMnemonic = false })];
    private readonly TextBox log = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, BackColor = MainForm.Surface, ForeColor = MainForm.Ink, Font = new Font("Consolas", 9), Margin = Padding.Empty, MaxLength = int.MaxValue };
    private readonly ListView recordings = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, BorderStyle = BorderStyle.None, HeaderStyle = ColumnHeaderStyle.Nonclickable, Margin = Padding.Empty };
    private readonly Button report;
    private readonly Button openFolder;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 200 };
    private readonly Queue<(TimeSpan At, long Frames, long Bytes)> rate = new();
    private readonly Stopwatch clock = new();

    private ProfilerRelay? relay;
    private CancellationTokenSource? reading;
    private bool filling;
    private string? shownRecording;

    /// <param name="build">The open build.</param>
    /// <param name="game">Its Unity project.</param>
    public ProfilingPage(Func<UnityBuild> build, Func<UnityGame?> game)
    {
        this.build = build;
        this.game = game;
        Dock = DockStyle.Fill;
        BackColor = MainForm.Canvas;
        start = MainForm.PrimaryButton("Start", 0, 0, (_, _) => { if (Running) Stop(); else Start(); });
        report = Ui.PlainButton("Report", () => Ui.Fire(ReportAsync(), this));
        openFolder = Ui.PlainButton("Open folder", OpenFolder);
        BuildLayout();
        timer.Tick += (_, _) => ShowNow();
        ShowSettings();
        ShowRecordings();
        ShowRunning();
    }

    public bool Running => relay is not null;

    internal Action<string> Refuse = text => MessageBox.Show(text, "Profiling Tools", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    /// <summary>Opens a file or folder in Windows.</summary>
    internal Action<string> OpenPath = path =>
    {
        try { Ui.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { }
    };
    /// <summary>Makes the relay.</summary>
    internal Func<string, ProfilerRelay> NewRelay = folder => new ProfilerRelay(folder);

    // ------------------------------------------------------------ the settings

    private void ShowSettings()
    {
        filling = true;
        var settings = AppSettings.Load().Profiling;
        save.Checked = settings.Save;
        folder.Text = settings.Folder is { Length: > 0 } chosen ? chosen : AppPaths.DefaultFolder(AppPaths.RecordingsName);
        filling = false;
    }

    private void Remember()
    {
        if (filling) return;
        var settings = AppSettings.Load();
        settings.Profiling.Save = save.Checked;
        settings.Profiling.Folder = folder.Text.Equals(AppPaths.DefaultFolder(AppPaths.RecordingsName), StringComparison.OrdinalIgnoreCase) ? null : folder.Text;
        settings.Save();
    }

    private void ChooseFolder()
    {
        using var dialog = new FolderBrowserDialog { Description = "Where recordings are saved", UseDescriptionForTitle = true, InitialDirectory = Directory.Exists(folder.Text) ? folder.Text : AppPaths.DataFolder };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
        folder.Text = dialog.SelectedPath;
        Remember();
        ShowRecordings();
    }

    // ------------------------------------------------------------ running

    internal void Start()
    {
        if (Running) return;
        if (save.Checked && AppPaths.Unusable(folder.Text) is { } why)
        {
            Refuse($"Nothing can be saved in {folder.Text}: {why}");
            return;
        }
        Remember();
        var fresh = NewRelay(folder.Text);
        fresh.Save = save.Checked;
        try { fresh.Start(); }
        catch (SocketException e)
        {
            fresh.Dispose();
            Refuse($"None of the ports for the Editor ({fresh.FirstEditorPort} to {fresh.FirstEditorPort + ProfilerRelay.EditorPorts - 1}), or the Wii U's ({fresh.AnnouncePort}), can be used on this PC. Is another relay running?\n\n{e.Message}");
            return;
        }
        relay = fresh;
        log.Clear();
        if (UnityPlayer.Of(build(), game()) is { Support: not UnityPlayer.Support.Supported } found) fresh.Say("Unity " + found.Text);
        graph.Clear();
        rate.Clear();
        clock.Restart();
        timer.Start();
        ShowRunning();
        ShowNow();
    }

    internal void Stop()
    {
        if (relay is null) return;
        relay.Dispose();
        ShowNow();
        relay = null;
        timer.Stop();
        ShowRunning();
        ShowRecordings();
    }

    private void SaveChanged()
    {
        if (filling) return;
        if (relay is not null && save.Checked && AppPaths.Unusable(folder.Text) is { } why)
        {
            filling = true;
            save.Checked = false;
            filling = false;
            Refuse($"Nothing can be saved in {folder.Text}: {why}");
        }
        if (relay is not null) relay.Save = save.Checked;
        Remember();
    }

    private void ShowRunning()
    {
        start.Text = Running ? "Stop" : "Start";
        // Another folder would only count for the next start.
        foreach (var button in folderButtons) button.Enabled = !Running;
        message.Text = build().Type.Equals("Master", StringComparison.OrdinalIgnoreCase) ? "The open build is a Master build, which has no profiler. " + HowTo : HowTo;
        tips.SetToolTip(message, message.Text);
        Ui.Fire(ShowUnityAsync(), this);
        if (Running) return;
        state.Text = "Not running";
        wiiu.Text = "Found automatically when its title runs";
        foreach (var label in numbers) label.Text = "—";
    }

    // The first time, the build's ELF (100 MB or more) is read. A Task rather than async void, so that Ui.Fire sees what goes wrong.
    private async Task ShowUnityAsync()
    {
        var (b, g) = (build(), game());
        if (unity.Tag as string != b.Folder)
        {
            unity.Text = "Reading the build…";
            unity.ForeColor = MainForm.Muted;
        }
        unity.Tag = b.Folder;
        var found = await Task.Run(() => UnityPlayer.Of(b, g));
        if (IsDisposed || unity.Tag as string != b.Folder) return;
        unity.Text = found.Text;
        unity.ForeColor = found.Support == UnityPlayer.Support.Supported ? MainForm.Ink : Ui.Warning;
        tips.SetToolTip(unity, $"{found.Text}\n\nRead in the build's code\\Unity-*.elf, or else the project's ProjectVersion.txt. Only {UnityPlayer.Supported} (Unity for Wii U 4.0.2) is known to work with the Profiler.");
    }

    private void ShowNow()
    {
        if (relay is not { } r) return;
        var text = new StringBuilder();
        while (r.Lines.TryDequeue(out var line)) text.AppendLine(line);
        if (text.Length > 0)
        {
            // A title can log for hours.
            if (log.TextLength > 400_000) log.Text = log.Text[(log.Text.IndexOf('\n', log.TextLength - 200_000) + 1)..];
            log.AppendText(text.ToString());
        }

        ProfilerFrame? last = null;
        while (r.Newest.TryDequeue(out var frame))
        {
            graph.Add((float)frame.Milliseconds);
            last = frame;
        }
        var now = (clock.Elapsed, r.Frames, r.Bytes);
        rate.Enqueue(now);
        while (rate.Count > 1 && now.Elapsed - rate.Peek().At > TimeSpan.FromSeconds(2)) rate.Dequeue();
        var seconds = (now.Elapsed - rate.Peek().At).TotalSeconds;
        if (last is not null)
        {
            graph.Invalidate();
            numbers[0].Text = string.Create(CultureInfo.CurrentCulture, $"{last.Milliseconds:0.0} ms");
            numbers[1].Text = string.Create(CultureInfo.CurrentCulture, $"{last.UsedMb:0.0} MB");
            numbers[2].Text = last.SetPassCalls.ToString(CultureInfo.CurrentCulture);
        }
        if (seconds > 0.5) numbers[3].Text = string.Create(CultureInfo.CurrentCulture, $"{(now.Frames - rate.Peek().Frames) / seconds:0} /s  ·  {Ui.ShowSize((long)((now.Bytes - rate.Peek().Bytes) / seconds))}/s");
        numbers[4].Text = r.Recording is { } recording ? Ui.ShowSize(recording.Bytes) : r.Save ? "Nothing yet" : "Off";

        if (r.Save != save.Checked)     // it stopped by itself, such as for a full disk
        {
            filling = true;
            save.Checked = r.Save;
            filling = false;
        }
        wiiu.Text = r.Player is { } at ? $"{at.Address}, port {at.Port}" : "Looking for it…";
        state.Text = r.Connected ? $"Editor and Wii U are connected  ·  {r.Frames:N0} frames{(r.BadFrames > 0 ? $", {r.BadFrames:N0} damaged and left out" : "")}, {r.Logs:N0} log lines"
            : r.Player is not null ? $"Waiting for the Editor. Connect it to {EditorAddress}" : "Waiting for the Wii U's title";
        if (r.Recording?.Folder is var saving && saving != shownRecording)
        {
            shownRecording = saving;
            ShowRecordings();
        }
    }

    // ------------------------------------------------------------ the recordings

    private void ShowRecordings()
    {
        var chosen = Chosen;
        recordings.BeginUpdate();
        recordings.Items.Clear();
        try
        {
            if (Directory.Exists(folder.Text))
                foreach (var found in new DirectoryInfo(folder.Text).EnumerateDirectories().Select(d => new FileInfo(Path.Combine(d.FullName, ProfilerRecorder.FromPlayer))).Where(f => f.Exists).OrderByDescending(f => f.Directory!.CreationTime))
                    recordings.Items.Add(new ListViewItem([found.Directory!.Name, found.DirectoryName == relay?.Recording?.Folder ? "Saving…" : Ui.ShowSize(found.Length)]) { Tag = found.DirectoryName, Selected = found.DirectoryName == chosen, ToolTipText = found.DirectoryName });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        recordings.EndUpdate();
        ShowChosen();
    }

    private string? Chosen => recordings.SelectedItems.Count == 1 ? recordings.SelectedItems[0].Tag as string : null;

    private void ShowChosen()
    {
        report.Text = reading is null ? "Report" : "Stop report";
        report.Enabled = reading is not null || Chosen is not null;
    }

    private void OpenFolder()
    {
        var path = Chosen is { } chosen && Directory.Exists(chosen) ? chosen : folder.Text;
        if (Directory.Exists(path)) OpenPath(path);
        else Refuse("The folder isn't there yet. It's made when the first recording is saved.");
    }

    internal async Task ReportAsync()
    {
        if (reading is not null)
        {
            reading.Cancel();
            return;
        }
        if (Chosen is not { } chosen) return;
        using var cancel = reading = new CancellationTokenSource();
        ShowChosen();
        var progress = new Progress<double>(part => { if (reading is not null && !IsDisposed) message.Text = $"Reading {Path.GetFileName(chosen)}: {part:P0}"; });
        try
        {
            var file = Path.Combine(chosen, "report.txt");
            var text = await Task.Run(() => ProfilerReport.Make(Path.Combine(chosen, ProfilerRecorder.FromPlayer), progress, cancel.Token));
            await File.WriteAllTextAsync(file, text);
            if (!IsDisposed) OpenPath(file);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { if (!IsDisposed) Refuse(e.Message); }
        finally { reading = null; }
        if (IsDisposed) return;
        ShowChosen();
        message.Text = HowTo;
    }

    // ------------------------------------------------------------ the layout

    private readonly List<Button> folderButtons = [];

    private void BuildLayout()
    {
        var copy = Ui.PlainButton("Copy", () =>
        {
            try { Clipboard.SetText(EditorAddress); }
            catch (System.Runtime.InteropServices.ExternalException) { }
        });
        tips.SetToolTip(copy, "The Editor can also connect by itself, as “WiiUPlayer via relay”");
        tips.SetToolTip(editor, "This PC: the Editor connects to this app, and this app to the Wii U. Connecting the Editor to the Wii U's own address doesn't work");
        tips.SetToolTip(save, "Saves every message of the Profiler, about 1 MB a second. Can be turned on and off while it runs");
        tips.SetToolTip(report, "Reads the recording and writes report.txt: frame times, the biggest parts of each thread, memory and log lines");
        tips.SetToolTip(start, "Starts the relay between the Unity Editor and the Wii U; press again to stop it. Start it before the title.");
        tips.SetToolTip(openFolder, "Opens the chosen recording's folder, or the folder of all recordings");
        tips.SetToolTip(wiiu, "The Wii U running a development build. It is found by itself when the title starts on the same network.");
        tips.SetToolTip(folder, "Where recordings are saved, one folder for each run. Change it with Browse… while the relay is stopped.");
        tips.SetToolTip(graph, "How long each frame took. Orange ones took longer than about 33 ms, so the title ran under 30 frames a second.");
        tips.SetToolTip(log, "The title's log lines that came with the Profiler's data, and what the relay did");

        var settings = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, BackColor = MainForm.Surface, ColumnCount = 4, RowCount = 4, Padding = new Padding(18, 10, 18, 10), Margin = new Padding(0, 0, 0, 10) };
        settings.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160));
        settings.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        settings.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        settings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        settings.Controls.Add(Ui.FieldLabel("Connect the Editor to"), 0, 0);
        settings.Controls.Add(editor, 1, 0);
        settings.Controls.Add(copy, 2, 0);
        settings.Controls.Add(new Label { Text = "In its Profiler: Active Player > Enter IP. Not the Wii U's own address.", AutoSize = true, ForeColor = MainForm.Muted, Font = new Font("Segoe UI", 8.5f), Anchor = AnchorStyles.Left, Margin = new Padding(10, 0, 0, 0), UseMnemonic = false }, 3, 0);
        settings.Controls.Add(Ui.FieldLabel("Wii U"), 0, 1);
        settings.Controls.Add(wiiu, 1, 1);
        settings.SetColumnSpan(wiiu, 3);
        settings.Controls.Add(Ui.FieldLabel("Unity"), 0, 2);
        settings.Controls.Add(unity, 1, 2);
        settings.SetColumnSpan(unity, 3);
        settings.Controls.Add(save, 0, 3);
        var where = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        where.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        where.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var browse = Ui.PlainButton("Browse…", ChooseFolder);
        folderButtons.Add(browse);
        tips.SetToolTip(browse, "Choose where recordings are saved");
        where.Controls.Add(folder, 0, 0);
        where.Controls.Add(browse, 1, 0);
        settings.Controls.Add(where, 1, 3);
        settings.SetColumnSpan(where, 3);

        var live = Ui.Card((SizeType.AutoSize, 0), (SizeType.Percent, 100), (SizeType.AutoSize, 0));
        live.Margin = new Padding(0, 0, 0, 10);
        live.Controls.Add(Ui.Row("Live", state), 0, 0);
        live.Controls.Add(graph, 0, 1);
        var tiles = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = numbers.Length, RowCount = 2, Margin = Padding.Empty };
        foreach (var (caption, i) in new[] { "Frame", "Memory used", "SetPass calls", "Received", "Saved" }.Select((c, i) => (c, i)))
        {
            tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, i == 3 ? 28 : 18));
            tiles.Controls.Add(new Label { Text = caption, AutoSize = true, ForeColor = MainForm.Muted, Font = new Font("Segoe UI", 8.5f), Margin = Padding.Empty }, i, 0);
            tiles.Controls.Add(numbers[i], i, 1);
            tips.SetToolTip(numbers[i], i switch
            {
                0 => "How long the newest frame took. 16.7 ms is 60 frames a second, 33.3 ms is 30.",
                1 => "The memory the title used in the newest frame, as the Profiler counts it",
                2 => "SetPass calls of the newest frame: how often the shader pass changed. Fewer is faster.",
                3 => "Frames and data that came from the Wii U in the last two seconds",
                _ => "How much of this run was saved, when Save the files is on",
            });
        }
        live.Controls.Add(tiles, 0, 2);

        recordings.Columns.Add("Name", 190);
        recordings.Columns.Add("Size", 80, HorizontalAlignment.Right);
        recordings.ShowItemToolTips = true;
        recordings.SelectedIndexChanged += (_, _) => ShowChosen();
        recordings.DoubleClick += (_, _) => { if (Chosen is not null) OpenFolder(); };
        recordings.SizeChanged += (_, _) => recordings.Columns[0].Width = Math.Max(60, recordings.ClientSize.Width - recordings.Columns[1].Width - 2);

        var logCard = Ui.Card((SizeType.AutoSize, 0), (SizeType.Percent, 100));
        logCard.Margin = new Padding(0, 0, 10, 0);
        logCard.Controls.Add(Ui.Row("Log", Ui.Info()), 0, 0);
        logCard.Controls.Add(log, 0, 1);
        var listCard = Ui.Card((SizeType.AutoSize, 0), (SizeType.Percent, 100));
        listCard.Margin = Padding.Empty;
        listCard.Controls.Add(Ui.Row("Recordings", Ui.Info(), report, openFolder), 0, 0);
        listCard.Controls.Add(recordings, 0, 1);
        var lower = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        lower.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        lower.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        lower.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        lower.Controls.Add(logCard, 0, 0);
        lower.Controls.Add(listCard, 1, 0);

        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        start.Anchor = AnchorStyles.Right;
        start.Margin = new Padding(12, 0, 0, 0);
        bottom.Controls.Add(message, 0, 0);
        bottom.Controls.Add(start, 1, 0);

        var layout = Ui.Table((SizeType.AutoSize, 0), (SizeType.Percent, 48), (SizeType.Percent, 52), (SizeType.Absolute, 52));
        layout.Controls.Add(settings, 0, 0);
        layout.Controls.Add(live, 0, 1);
        layout.Controls.Add(lower, 0, 2);
        layout.Controls.Add(bottom, 0, 3);
        Controls.Add(layout);

        save.CheckedChanged += (_, _) => SaveChanged();
    }

    // Long ones end with … rather than going past the card; the tooltip has all.
    private static Label Value() => new() { AutoSize = false, Dock = DockStyle.Fill, AutoEllipsis = true, Height = 17, ForeColor = MainForm.Ink, Margin = new Padding(0, 7, 0, 7), UseMnemonic = false };

    /// <summary>The page is shown again, perhaps with another build.</summary>
    public void Refreshed()
    {
        // The Settings page can have chosen another folder; it counts from the next start.
        if (!Running) ShowSettings();
        ShowRecordings();
        ShowRunning();
        ShowNow();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            reading?.Cancel();
            timer.Dispose();
            relay?.Dispose();
            tips.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>The newest frames' times as bars.</summary>
internal sealed class FrameGraph : Control
{
    private const int Bar = 3;
    private readonly List<float> times = [];

    public FrameGraph()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = MainForm.Canvas;
        Font = new Font("Segoe UI", 8);
        TabStop = false;
    }

    public void Add(float milliseconds)
    {
        times.Add(milliseconds);
        if (times.Count > 4000) times.RemoveRange(0, 2000);
    }

    public void Clear()
    {
        times.Clear();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        var shown = Math.Min(times.Count, Math.Max(1, (ClientSize.Width - 46) / Bar));
        var recent = times.GetRange(times.Count - shown, shown);
        // A single hitch doesn't flatten the rest.
        var most = Math.Clamp(recent.Count == 0 ? 40 : recent.Order().ElementAt((int)((recent.Count - 1) * 0.97)) * 1.25f, 40, 2000);
        float Y(float ms) => ClientSize.Height - 1 - Math.Min(ms / most, 1) * (ClientSize.Height - 6);
        using var blue = new SolidBrush(MainForm.Blue);
        using var slow = new SolidBrush(Ui.Warning);
        for (var i = 0; i < recent.Count; i++)
        {
            var y = Y(recent[i]);
            g.FillRectangle(recent[i] > 34 ? slow : blue, 46 + i * Bar, y, Bar - 1, ClientSize.Height - y);
        }
        using var line = new Pen(MainForm.Line);
        using var ink = new SolidBrush(MainForm.Muted);
        foreach (var (ms, text) in new[] { (1000 / 60f, "16.7 ms"), (1000 / 30f, "33.3 ms") })
        {
            var y = Y(ms);
            g.DrawLine(line, 46, y, ClientSize.Width, y);
            if (Math.Abs(Y(1000 / 60f) - Y(1000 / 30f)) > 12 || ms > 20) g.DrawString(text, Font, ink, 0, y - 7);
        }
        if (recent.Count > 0) return;
        const string empty = "Frame times appear here";
        var size = g.MeasureString(empty, Font);
        g.DrawString(empty, Font, ink, (ClientSize.Width - size.Width) / 2, 6);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Font.Dispose();
        base.Dispose(disposing);
    }
}
