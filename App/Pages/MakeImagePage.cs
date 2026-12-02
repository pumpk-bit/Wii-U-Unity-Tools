using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace WiiUUnityTools;

/// <summary>Makes a Download Image or an Update Image of a build. Its other settings are on the Build Settings page.</summary>
internal sealed class MakeImagePage : UserControl
{
    private static Color Warning => Ui.Warning;
    private static Color Good => Ui.Good;

    private readonly UnityGame game;
    private readonly UnityBuild opened;
    private readonly Panel options = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly Panel progress = new() { Dock = DockStyle.Fill, Margin = Padding.Empty, Visible = false };

    private readonly RadioButton download = Choice("Download Image");
    private readonly RadioButton update = Choice("Update Image");
    private readonly Label kindHint = new() { AutoSize = true, ForeColor = MainForm.Muted, Font = new Font("Segoe UI", 8.5f), Margin = new Padding(8, 8, 0, 0) };
    private readonly RadioButton devkit = Choice("Devkit");
    private readonly RadioButton retail = Choice("Retail");
    private readonly Label targetHint = new() { AutoSize = true, ForeColor = MainForm.Muted, Font = new Font("Segoe UI", 8.5f), Margin = new Padding(8, 8, 0, 0) };
    private readonly Label baseLabel = Ui.FieldLabel("Base");
    private readonly Label buildLabel = Ui.FieldLabel("Build");
    private readonly ComboBox baseBox = BuildBox();
    private readonly ComboBox buildBox = BuildBox();
    private readonly Button baseBrowse;
    private readonly Button buildBrowse;
    private readonly ToolTip tips = new() { AutoPopDelay = 20000 };

    private readonly TextBox version = Ui.Field();
    private readonly Label versionHint = new() { AutoSize = true, ForeColor = MainForm.Muted, Font = new Font("Segoe UI", 8.5f), Anchor = AnchorStyles.Left, Margin = new Padding(8, 0, 0, 0), UseMnemonic = false };
    private readonly TableLayoutPanel about = new() { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Margin = Padding.Empty };
    private readonly Label aboutInfo = Ui.Info();
    private readonly Button settingsButton;
    private readonly Label message = new() { AutoSize = false, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, ForeColor = MainForm.Muted, Font = new Font("Segoe UI", 8.5f), UseMnemonic = false };
    private readonly Button make;

    private readonly Label state = new() { AutoSize = false, Dock = DockStyle.Fill, AutoEllipsis = true, ForeColor = MainForm.Ink, Font = new Font("Segoe UI Semibold", 12, FontStyle.Bold), UseMnemonic = false };
    private readonly Label detail = new() { AutoSize = false, Dock = DockStyle.Fill, AutoEllipsis = true, ForeColor = MainForm.Muted, Font = new Font("Segoe UI", 8.5f), UseMnemonic = false };
    private readonly ProgressBar bar = new() { Dock = DockStyle.Fill, Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 25, Margin = new Padding(0, 4, 0, 10) };
    private readonly TextBox logBox = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, BackColor = MainForm.Surface, ForeColor = MainForm.Ink, Font = new Font("Consolas", 9), TabStop = false };
    private readonly Button stop;
    private readonly Button openFolder;
    private readonly Button back;

    private readonly ConcurrentQueue<string> lines = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 150 };
    private readonly Stopwatch clock = new();
    private (string What, string Detail) doing = ("", "");
    private CancellationTokenSource? cancel;
    private Task? running;
    private string? image;

    private BuildXml? xml;      // of the build whose settings are shown
    private bool filling;
    private bool versionTyped;

    /// <param name="showSettings">Shows the opened build's settings.</param>
    public MakeImagePage(UnityGame game, UnityBuild opened, Action? showSettings = null)
    {
        this.game = game;
        this.opened = opened;
        settingsButton = Ui.PlainButton("Build Settings…", () => showSettings?.Invoke());
        Dock = DockStyle.Fill;
        BackColor = MainForm.Canvas;

        baseBrowse = Ui.PlainButton("Browse…", () => Browse(baseBox));
        buildBrowse = Ui.PlainButton("Browse…", () => Browse(buildBox));
        make = MainForm.PrimaryButton("Make image", 0, 0, (_, _) => Start());
        stop = Ui.PlainButton("Stop", () => { cancel?.Cancel(); stop!.Enabled = false; });
        openFolder = MainForm.PrimaryButton("Open folder", 0, 0, (_, _) => OpenImage());
        back = Ui.PlainButton("Back", ShowOptions);

        BuildOptions();
        BuildProgress();
        Controls.Add(options);
        Controls.Add(progress);

        FillBuilds(opened);
        var last = AppSettings.Load().For(game.Folder);
        (last.MakeUpdate ? update : download).Checked = true;
        (last.MakeRetail ? retail : devkit).Checked = true;
        download.CheckedChanged += (_, _) => KindChanged();
        retail.CheckedChanged += (_, _) => KindChanged();
        baseBox.SelectedIndexChanged += (_, _) => { if (!filling) { Remember(); ShowBase(); } };
        buildBox.SelectedIndexChanged += (_, _) => { if (!filling) ReadBuild(); };
        version.TextChanged += (_, _) => { if (!filling) versionTyped = true; };
        // Enter makes the image, as the button does (it asks first); no beep.
        version.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            if (make.Enabled) Start();
        };
        timer.Tick += (_, _) => Drain();
        // The Settings page can have changed what retail images need.
        // After the page is laid out, and only while it's on a window.
        VisibleChanged += (_, _) =>
        {
            if (Visible && IsHandleCreated && Parent is not null)
                BeginInvoke(() => { if (!IsDisposed && Visible && FindForm() is not null && options.Visible && !Busy) ShowBase(); });
        };
        ReadBuild();
        KindChanged();
    }

    public bool Busy => running is { IsCompleted: false };
    /// <summary>Raised when an image is done, has failed or was stopped.</summary>
    public event Action<string>? Finished;
    /// <summary>Asks whether to go on.</summary>
    internal Func<string, bool> Confirm = text => MessageBox.Show(text, "Make image", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) == DialogResult.OK;
    internal Action<string> Refuse = text => MessageBox.Show(text, "Make image", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private ImageKind Kind => update.Checked ? ImageKind.Update : ImageKind.Download;
    private bool IsRetail => retail.Checked;

    /// <summary>Stops what is running, and is done when it has stopped.</summary>
    public async Task StopAsync()
    {
        cancel?.Cancel();
        if (running is not null) await running;
    }

    // ------------------------------------------------------------ the builds

    private void FillBuilds(UnityBuild opened)
    {
        filling = true;
        var settings = AppSettings.Load().For(game.Folder);
        var builds = new List<UnityBuild>();
        try
        {
            if ((settings.BuildsFolder ?? game.FindBuildsFolder()) is { } folder && Directory.Exists(folder))
                builds.AddRange(UnityBuild.Scan(folder).Builds.Where(b => b.Complete));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (!builds.Any(b => Same(b, opened.Folder))) builds.Insert(0, opened);
        foreach (var b in builds)
        {
            baseBox.Items.Add(b);
            buildBox.Items.Add(b);
        }
        buildBox.SelectedItem = builds.First(b => Same(b, opened.Folder));
        if (settings.BaseBuild is { } last && (builds.FirstOrDefault(b => Same(b, last)) ?? Existing(last)) is { } known)
        {
            if (!baseBox.Items.Contains(known)) baseBox.Items.Add(known);
            baseBox.SelectedItem = known;
        }
        filling = false;

        static UnityBuild? Existing(string folder) { try { return UnityBuild.Check(folder) is { Complete: true } b ? b : null; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; } }
    }

    private static bool Same(UnityBuild build, string folder) =>
        Path.TrimEndingDirectorySeparator(build.Folder).Equals(Path.TrimEndingDirectorySeparator(folder), StringComparison.OrdinalIgnoreCase);

    private void Browse(ComboBox box)
    {
        using var dialog = new FolderBrowserDialog { Description = "Choose a Wii U build's folder", UseDescriptionForTitle = true, ShowNewFolderButton = false };
        if (box.SelectedItem is UnityBuild now) dialog.InitialDirectory = Path.GetDirectoryName(now.Folder) ?? "";
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        Pick(box, dialog.SelectedPath);
    }

    internal void Pick(ComboBox box, string folder)
    {
        var found = UnityBuild.Check(folder);
        if (found is not { Complete: true })
        {
            Refuse(found is null ? $"{folder}\n\nThis isn't a Wii U build: it has no code, content and meta folders." : $"{found.Name} is incomplete: {string.Join(", ", found.Problems)}");
            return;
        }
        var item = box.Items.Cast<UnityBuild>().FirstOrDefault(b => Same(b, folder));
        if (item is null)
        {
            item = found;
            box.Items.Add(item);
        }
        box.SelectedItem = item;
    }

    private void Remember()
    {
        var settings = AppSettings.Load();
        settings.For(game.Folder).MakeUpdate = Kind == ImageKind.Update;
        settings.For(game.Folder).MakeRetail = IsRetail;
        if (baseBox.SelectedItem is UnityBuild b) settings.For(game.Folder).BaseBuild = b.Folder;
        settings.Save();
    }

    // ------------------------------------------------------------ the settings

    private void KindChanged()
    {
        if (filling) return;
        var isUpdate = Kind == ImageKind.Update;
        kindHint.Text = isUpdate ? "The changes since a released build, to install on top of it." : "The whole game, to install from an SD card.";
        targetHint.Text = IsRetail ? "For any Wii U with signature patches. Packed with CafeSDKDeluxe's tools." : "For a CAT-R or CAT-DEV, which have the devkit key.";
        buildLabel.Text = isUpdate ? "New build" : "Build";
        baseLabel.Visible = baseBox.Visible = baseBrowse.Visible = isUpdate;
        Remember();
        ShowBase();
    }

    /// <summary>Reads the chosen build's files.</summary>
    private void ReadBuild()
    {
        xml = null;
        if (buildBox.SelectedItem is not UnityBuild build) return;
        tips.SetToolTip(buildBox, build.Folder);
        try
        {
            var read = BuildXml.Read(build.Folder);
            filling = true;
            version.Text = read.TitleVersion.ToString(CultureInfo.InvariantCulture);
            xml = read;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Say(e.Message, warn: true);
        }
        finally { filling = false; }
        versionTyped = false;
        ShowBase();
    }

    /// <summary>What the image gets from the files.</summary>
    private void ShowAbout(BuildXml? released)
    {
        foreach (var old in about.Controls.Cast<Control>().ToArray()) old.Dispose();
        about.Controls.Clear();
        var isUpdate = Kind == ImageKind.Update;
        var own = buildBox.SelectedItem is UnityBuild build && Same(build, opened.Folder);
        settingsButton.Enabled = own && xml is not null;
        aboutInfo.Text = own ? "" : $"To change them, open {(buildBox.SelectedItem as UnityBuild)?.Name} with Change build…";
        versionHint.Text = "";
        if (xml is null) return;
        void Add(string what, Func<string> value)
        {
            string shown;
            try { shown = value(); }
            catch (InvalidDataException e) { shown = e.Message; }
            about.Controls.Add(Ui.FieldLabel(what));
            about.Controls.Add(new Label { Text = shown, AutoSize = true, ForeColor = MainForm.Ink, Margin = new Padding(0, 7, 0, 0), UseMnemonic = false });
        }
        // An update has its game's ID and system version.
        var ids = isUpdate ? released : xml;
        var from = isUpdate ? "   (the base's)" : "";
        Add("Title ID", () => ids is null ? "The base's" : ids.TitleId + from);
        Add("OS version", () => ids is null ? "The base's" : ids.OsVersion + from);
        Add("Product code", () => $"{xml.ProductCode}  ·  {xml.CompanyCode}");
        Add("Name", () => xml.Names("longname").Values.Distinct().ToArray() is [var one] ? ManualText.OneLine(one) : "Differs by language");
        Add("Region", () => BuildXml.DescribeRegions(xml.Region));
        Add("Save data", () => $"{Ui.ExactSize(xml.CommonSaveSize)} common, {Ui.ExactSize(xml.AccountSaveSize)} for each user");
        Add("SD card", () => !xml.HasSdCard ? "—" : xml.SdCard switch { true => "Can be used", false => "Can't be used", _ => "Own permissions" });
        versionHint.Text = $"The build has {xml.TitleVersion} now (0x{xml.TitleVersion:X4})";
    }

    private void ShowBase()
    {
        BuildXml? released = null;
        if (Kind == ImageKind.Update && baseBox.SelectedItem is UnityBuild from)
        {
            try { released = BuildXml.Read(from.Folder); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { }
        }
        ShowAbout(released);
        if (xml is null) { make.Enabled = false; return; }
        make.Enabled = true;
        var note = $"The title version is written into the build's app.xml and meta.xml; the originals are kept in its {BuildXml.XmlBackupFolder} folder.";
        if (Kind == ImageKind.Update)
        {
            if (baseBox.SelectedItem is UnityBuild b)
            {
                tips.SetToolTip(baseBox, b.Folder);
                if (!versionTyped && released is not null)
                {
                    try
                    {
                        // Updates go up by 16, as the SDK's versions do.
                        var lowest = released.TitleVersion;
                        var suggested = xml.TitleVersion > lowest ? xml.TitleVersion : Math.Min(65535, (lowest / 16 + 1) * 16);
                        filling = true;
                        version.Text = suggested.ToString(CultureInfo.InvariantCulture);
                    }
                    // The base's title_version can be unreadable; the version box then keeps what it has.
                    catch (InvalidDataException) { }
                    finally { filling = false; }
                }
            }
            note = "The title ID and OS version come from the base. The title version must be higher than the installed update's. " + note;
        }
        else if (!versionTyped)
        {
            filling = true;
            version.Text = xml.TitleVersion.ToString(CultureInfo.InvariantCulture);
            filling = false;
        }
        if (IsRetail)
        {
            var missing = new List<string>();
            if (AppPaths.Deluxe(game.Folder) is null) missing.Add(AppPaths.DeluxeMissing);
            if (AppPaths.CommonKey is null) missing.Add(AppPaths.KeyMissing);
            if (missing.Count > 0) { Say(string.Join(" ", missing), warn: true); return; }
            note = $"The devkit image is made first, then packed again in {RetailPacker.FolderName}. " + note;
        }
        Say(note, warn: false);
    }

    /// <summary>The typed version, or what is wrong with it and with the build's ID.</summary>
    private (TitleOptions Options, List<string> Problems) Typed()
    {
        var problems = new List<string>();
        var isUpdate = Kind == ImageKind.Update;
        void Need(bool ok, string problem) { if (!ok) problems.Add(problem); }

        var versionOk = int.TryParse(version.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number <= 65535;
        Need(versionOk && (!isUpdate || number > 0), isUpdate ? "The title version must be 1 to 65535." : "The title version must be 0 to 65535.");
        if (!isUpdate)
        {
            try
            {
                Need(Regex.IsMatch(xml!.TitleId, "^0005000[02][0-9A-F]{8}$"), "The title ID must start with 00050000 (a game) or 00050002 (a demo). Change it on the Build Settings page.");
                Need(Regex.IsMatch(xml.OsVersion, "^00050010[0-9A-F]{8}$"), "The OS version must be 16 hex digits that start with 00050010. Change it on the Build Settings page.");
            }
            catch (InvalidDataException e) { problems.Add(e.Message); }
        }
        return (new TitleOptions { TitleVersion = versionOk ? number : null }, problems);
    }

    // ------------------------------------------------------------ making it

    private void Start()
    {
        if (Busy || xml is null || buildBox.SelectedItem is not UnityBuild build) return;
        var (typed, problems) = Typed();
        var released = Kind == ImageKind.Update ? baseBox.SelectedItem as UnityBuild : null;
        var job = new ImageJob(Kind, build, released, typed, IsRetail, game.Folder);
        try
        {
            Cursor.Current = Cursors.WaitCursor;
            // The rest can only be checked with settings that make sense.
            if (problems.Count == 0) problems.AddRange(job.Problems());
            else if (released is null && Kind == ImageKind.Update) problems.Insert(0, ImageJob.NoBase);
            if (problems.Count > 0)
            {
                Refuse(string.Join("\n\n", problems));
                return;
            }
            var target = IsRetail ? "retail" : "devkit";
            var about = Kind == ImageKind.Download ? $"Make a {target} Download Image of {build.Name}, version {typed.TitleVersion}?"
                : $"Make a {target} Update Image of {build.Name}, version {typed.TitleVersion}, for {released!.Name}?";
            if (!Confirm(string.Join("\n\n", new[] { about }.Concat(job.Notes())))) return;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Refuse(e.Message);
            return;
        }

        image = null;
        logBox.Clear();
        lines.Clear();
        doing = ("Starting", "");
        job.Line += lines.Enqueue;
        job.Doing += (what, more) => doing = (what, more);
        cancel?.Dispose();
        cancel = new CancellationTokenSource();
        stop.Enabled = stop.Visible = bar.Visible = true;
        openFolder.Visible = back.Visible = false;
        state.ForeColor = MainForm.Ink;
        options.Visible = false;
        progress.Visible = true;
        clock.Restart();
        timer.Start();
        running = RunAsync(job, cancel.Token);
    }

    private async Task RunAsync(ImageJob job, CancellationToken token)
    {
        string result;
        var good = false;
        try
        {
            image = await Task.Run(() => job.Run(token), CancellationToken.None);
            result = "The image is ready";
            good = true;
        }
        catch (OperationCanceledException) { result = "Stopped"; }
        // Anything at all: the page must not stay in its running state. The job has written why into the log.
        catch (Exception) { result = "The image couldn't be made"; }
        clock.Stop();
        timer.Stop();
        Drain();
        if (IsDisposed) return;
        state.Text = result;
        state.ForeColor = good ? Good : Warning;
        detail.Text = $"{clock.Elapsed:m\\:ss}  ·  Log: {job.LogFile}";
        bar.Visible = stop.Visible = false;
        openFolder.Visible = good;
        back.Visible = true;
        Finished?.Invoke(result);
    }

    private void Drain()
    {
        if (IsDisposed) return;
        var text = new StringBuilder();
        while (lines.TryDequeue(out var line)) text.AppendLine(line);
        if (text.Length > 0) logBox.AppendText(text.ToString());
        var (what, more) = doing;
        if (state.Text != what) state.Text = what;
        detail.Text = $"{clock.Elapsed:m\\:ss}   {more}";
    }

    private void ShowOptions()
    {
        progress.Visible = false;
        options.Visible = true;
        // The files can be different now.
        ReadBuild();
    }

    private void OpenImage()
    {
        if (image is null || !Directory.Exists(image)) return;
        Ui.ShowInExplorer(image, select: true);
    }

    private void Say(string text, bool warn)
    {
        message.Text = text;
        message.ForeColor = warn ? Warning : MainForm.Muted;
        tips.SetToolTip(message, text);
    }

    // ------------------------------------------------------------ the layout

    private void BuildOptions()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = Padding.Empty };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));

        var source = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, BackColor = MainForm.Surface, ColumnCount = 3, RowCount = 4, Padding = new Padding(18, 12, 18, 12), Margin = new Padding(0, 0, 0, 10) };
        source.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        source.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        source.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var kinds = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 6) };
        kinds.Controls.AddRange([download, update, kindHint]);
        source.Controls.Add(kinds, 0, 0);
        source.SetColumnSpan(kinds, 3);
        // Their own panel, so that they're a choice of their own.
        var targets = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 6) };
        targets.Controls.AddRange([devkit, retail, targetHint]);
        source.Controls.Add(targets, 0, 1);
        source.SetColumnSpan(targets, 3);
        source.Controls.Add(baseLabel, 0, 2);
        source.Controls.Add(baseBox, 1, 2);
        source.Controls.Add(baseBrowse, 2, 2);
        source.Controls.Add(buildLabel, 0, 3);
        source.Controls.Add(buildBox, 1, 3);
        source.Controls.Add(buildBrowse, 2, 3);

        var versions = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, BackColor = MainForm.Surface, ColumnCount = 3, RowCount = 1, Padding = new Padding(18, 10, 18, 10), Margin = new Padding(0, 0, 0, 10) };
        versions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        versions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        versions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        versions.Controls.Add(Ui.FieldLabel("Title version"), 0, 0);
        versions.Controls.Add(version, 1, 0);
        versions.Controls.Add(versionHint, 2, 0);

        var card = Ui.Card((SizeType.AutoSize, 0), (SizeType.Percent, 100));
        card.Padding = new Padding(18, 8, 18, 10);
        card.Margin = Padding.Empty;
        card.Controls.Add(Ui.Row("In the image", aboutInfo, settingsButton), 0, 0);
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
        about.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        about.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        scroll.Controls.Add(about);
        card.Controls.Add(scroll, 0, 1);

        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        make.Anchor = AnchorStyles.Right;
        make.Margin = new Padding(12, 0, 0, 0);
        bottom.Controls.Add(message, 0, 0);
        var reset = Ui.PlainButton("Reset", ReadBuild);
        reset.Anchor = AnchorStyles.Right;
        reset.Height = make.Height;
        reset.Margin = new Padding(12, 0, 0, 0);
        tips.SetToolTip(reset, "Reads the build's files again");
        tips.SetToolTip(download, "The whole game as a title of its own, made with the Cafe SDK's makecfmaster. Copy the folder it makes to sd:/install/ and install it.");
        tips.SetToolTip(update, "Only what changed since the base (the build that was released), made with makecfmaster patch. It installs on top of the game; start the game, not the update.");
        tips.SetToolTip(devkit, "Encrypted with the devkit key, as the SDK makes it: installs on a CAT-DEV or CAT-R, not on a retail Wii U.");
        tips.SetToolTip(retail, "The devkit image, decrypted and packed again with CafeSDKDeluxe's tools. Installs on a retail Wii U with signature patches (custom firmware).");
        tips.SetToolTip(baseBrowse, "Choose the build that was released and installed: the update is made against it, and gets its title ID and OS version.");
        tips.SetToolTip(buildBrowse, "Choose another Wii U build's folder: one with code, content and meta folders.");
        tips.SetToolTip(version, "title_version, 0 to 65535, written into the build's app.xml and meta.xml. An update must have a higher one than the base and any installed update, or the console doesn't take it; updates usually go up by 16.");
        tips.SetToolTip(settingsButton, "The title ID, names, region and other settings of the open build");
        tips.SetToolTip(make, "Checks the build and the settings, asks, then makes the image. It can take several minutes.");
        bottom.Controls.Add(reset, 1, 0);
        bottom.Controls.Add(make, 2, 0);

        layout.Controls.Add(source, 0, 0);
        layout.Controls.Add(versions, 0, 1);
        layout.Controls.Add(card, 0, 2);
        layout.Controls.Add(bottom, 0, 3);
        options.Controls.Add(layout);
    }

    private void BuildProgress()
    {
        var card = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = MainForm.Surface, ColumnCount = 1, RowCount = 5, Padding = new Padding(22, 18, 22, 14) };
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 8, 0, 0) };
        openFolder.Margin = stop.Margin = back.Margin = new Padding(0, 0, 8, 0);
        stop.Height = back.Height = openFolder.Height;
        buttons.Controls.AddRange([openFolder, stop, back]);
        tips.SetToolTip(openFolder, "Shows the image in Explorer. Copy that folder to sd:/install/ on the SD card and install it from there.");
        tips.SetToolTip(stop, "Stops the SDK's tools. The image isn't finished then.");
        tips.SetToolTip(back, "Back to the settings, to make another image");
        tips.SetToolTip(logBox, "What the SDK's tools write while they work. It is also saved as a log file, shown above.");
        card.Controls.Add(state, 0, 0);
        card.Controls.Add(detail, 0, 1);
        card.Controls.Add(bar, 0, 2);
        card.Controls.Add(logBox, 0, 3);
        card.Controls.Add(buttons, 0, 4);
        progress.Controls.Add(card);
    }

    private static RadioButton Choice(string text) =>
        new() { Text = text, AutoSize = true, ForeColor = MainForm.Ink, Font = new Font("Segoe UI Semibold", 10, FontStyle.Bold), Margin = new Padding(0, 4, 18, 0) };

    private static ComboBox BuildBox() => Ui.Quick(new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = nameof(UnityBuild.Name), Margin = new Padding(0, 4, 8, 4) });

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            cancel?.Cancel();
            timer.Dispose();
            tips.Dispose();
        }
        base.Dispose(disposing);
    }
}
