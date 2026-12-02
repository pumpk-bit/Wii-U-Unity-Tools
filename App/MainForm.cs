namespace WiiUUnityTools;

internal sealed class MainForm : Form
{
    // Light or dark, as Theme was set when the app started.
    internal static Color Canvas => Theme.Pick(Color.FromArgb(246, 248, 251), Color.FromArgb(24, 26, 31));
    internal static Color Surface => Theme.Pick(Color.White, Color.FromArgb(36, 39, 46));
    internal static Color Ink => Theme.Pick(Color.FromArgb(30, 41, 59), Color.FromArgb(226, 232, 240));
    internal static Color Muted => Theme.Pick(Color.FromArgb(105, 117, 136), Color.FromArgb(150, 162, 180));
    internal static Color Line => Theme.Pick(Color.FromArgb(226, 232, 240), Color.FromArgb(62, 67, 77));
    internal static Color Blue => Theme.Pick(Color.FromArgb(37, 99, 235), Color.FromArgb(59, 130, 246));
    internal static Color BlueSoft => Theme.Pick(Color.FromArgb(239, 246, 255), Color.FromArgb(32, 45, 72));

    private readonly Panel pageHost = new() { Dock = DockStyle.Fill, BackColor = Canvas, Padding = new Padding(30, 14, 30, 24) };
    private readonly Label pageTitle = new() { AutoSize = true, Font = new Font("Segoe UI Semibold", 19, FontStyle.Bold), ForeColor = Ink };
    private readonly Label pageSubtitle = new() { AutoSize = true, Font = new Font("Segoe UI", 9.5f), ForeColor = Muted };
    private readonly Label footerStatus = new() { AutoSize = true, Text = "Ready", ForeColor = Muted, Font = new Font("Segoe UI", 8.5f) };
    private readonly Dictionary<string, NavButton> navButtons = new();
    private readonly ToolTip tips = new() { AutoPopDelay = 20000 };
    private readonly Label buildName = new() { AutoSize = false, AutoEllipsis = true, Location = new Point(NavButton.TextLeft - 3, 12), Size = new Size(174, 18), ForeColor = Ink, Font = new Font("Segoe UI Semibold", 9), UseMnemonic = false };
    private UnityGame game;
    private UnityBuild build;
    private string activePage = "Overview";
    private MakeImagePage? making;      // kept while it works, also when another page is shown
    private ProfilingPage? profiling;   // so is this one
    private LoggingPage? logging;       // and this one
    private BuildSettingsPage? buildSettingsPage;    // takes a moment to make; it's the open build's

    public MainForm(UnityGame game, UnityBuild build)
    {
        this.game = game;
        this.build = build;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(980, 660);
        Size = new Size(1180, 780);
        BackColor = Canvas;
        Font = new Font("Segoe UI", 9.5f);
        KeyPreview = true;

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 224));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.Controls.Add(BuildSidebar(), 0, 0);
        root.Controls.Add(BuildWorkspace(), 1, 0);
        Controls.Add(root);
        ShowBuild();
        ShowPage("Overview");
    }

    private void ShowBuild()
    {
        Text = $"{build.Name} · {game.Name} · WiiU-Unity-Tools";
        buildName.Text = build.Name;
    }

    private void ChangeBuild()
    {
        if (making is { Busy: true })
        {
            MessageBox.Show(this, "An image is being made. Wait until it is done, or stop it first.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (ShownBuildSettings is { } settings && !settings.CanLeave()) return;
        using var dialog = new StartForm(AppSettings.Load(), change: true);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (making is not null && making.Parent is null) making.Dispose();
        making = null;
        if (buildSettingsPage is not null && buildSettingsPage.Parent is null) buildSettingsPage.Dispose();
        buildSettingsPage = null;
        game = dialog.Game!;
        build = dialog.Build!;
        footerStatus.Text = $"Opened {build.Name}";
        ShowBuild();
        ShowPage(activePage);
    }

    private Control BuildSidebar()
    {
        var sidebar = new Panel { Dock = DockStyle.Fill, BackColor = Surface, Padding = new Padding(16, 22, 16, 14) };
        var brand = new Panel { Dock = DockStyle.Top, Height = 52 };
        var mark = new Label { Text = "U", TextAlign = ContentAlignment.MiddleCenter, Size = new Size(38, 38), Location = new Point(2, 1), BackColor = Blue, ForeColor = Color.White, Font = new Font("Segoe UI Semibold", 17, FontStyle.Bold) };
        var name = new Label { Text = "WiiU-Unity-Tools", AutoSize = true, Location = new Point(45, 1), ForeColor = Ink, Font = new Font("Segoe UI Semibold", 10.5f, FontStyle.Bold) };
        var version = new Label { Text = "WII U BUILD TOOLS", AutoSize = true, Location = new Point(46, 24), ForeColor = Muted, Font = new Font("Segoe UI", 7.5f, FontStyle.Bold) };
        brand.Controls.AddRange([mark, name, version]);

        var nav = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        // As wide as fits, also next to a vertical scroll bar.
        nav.ClientSizeChanged += (_, _) => { foreach (Control control in nav.Controls) control.Width = nav.ClientSize.Width; };
        // Only up and down: in a low window the buttons scroll, but never sideways.
        nav.HorizontalScroll.Maximum = 0;
        nav.AutoScroll = false;
        nav.HorizontalScroll.Visible = false;
        nav.AutoScroll = true;
        AddGroupLabel(nav, "BUILD");
        AddNav(nav, "Overview");
        AddNav(nav, "Build Settings");
        AddNav(nav, "Make Image");
        AddGroupLabel(nav, "META FILES");
        AddNav(nav, "Icon");
        AddNav(nav, "Boot Sound");
        AddNav(nav, "Boot Logo");
        AddNav(nav, "Boot Movie");
        AddNav(nav, "Wii U Manual");
        AddGroupLabel(nav, "DEBUG");
        AddNav(nav, "Profiling Tools");
        AddNav(nav, "Logging");
        sidebar.Controls.Add(nav);
        sidebar.Controls.Add(brand);

        // Not about the build, so apart from the rest.
        var last = new Panel { Dock = DockStyle.Bottom, Height = 84 };
        AddNav(last, "Help");
        AddNav(last, "Settings");
        navButtons["Settings"].Dock = DockStyle.Top;
        navButtons["Help"].Dock = DockStyle.Top;
        sidebar.Controls.Add(last);

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 56 };
        var rule = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Line };
        var change = new LinkLabel { Text = "Change build…", AutoSize = true, Location = new Point(NavButton.TextLeft - 3, 32), LinkColor = Blue, ActiveLinkColor = Blue, LinkBehavior = LinkBehavior.HoverUnderline, Font = new Font("Segoe UI", 8.5f) };
        change.LinkClicked += (_, _) => ChangeBuild();
        tips.SetToolTip(change, "Open another build, or another Unity game's builds");
        tips.SetToolTip(buildName, "The build that is open: the pages show and change its files");
        bottom.Controls.AddRange([rule, buildName, change]);
        sidebar.Controls.Add(bottom);
        return sidebar;
    }

    private static void AddGroupLabel(Control nav, string text)
    {
        nav.Controls.Add(new Label { Text = text, AutoSize = false, Width = 180, Height = nav.Controls.Count == 0 ? 24 : 28, Padding = new Padding(NavButton.TextLeft - 2, 0, 0, 5), TextAlign = ContentAlignment.BottomLeft, ForeColor = Muted, Font = new Font("Segoe UI", 7.5f, FontStyle.Bold), Margin = new Padding(0) });
    }

    private void AddNav(Control nav, string text)
    {
        var button = new NavButton(text);
        button.Click += (_, _) => ShowPage(text);
        tips.SetToolTip(button, Pages[text].Tip);
        navButtons[text] = button;
        nav.Controls.Add(button);
    }

    private Control BuildWorkspace()
    {
        var area = new Panel { Dock = DockStyle.Fill, BackColor = Canvas };
        var header = new Panel { Dock = DockStyle.Top, Height = 84 };
        pageTitle.Location = new Point(25, 18);
        pageSubtitle.Location = new Point(29, 56);
        header.Controls.AddRange([pageTitle, pageSubtitle]);
        area.Controls.Add(pageHost);
        area.Controls.Add(header);
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 34, BackColor = Surface };
        footerStatus.Location = new Point(27, 9);
        footer.Controls.Add(footerStatus);
        area.Controls.Add(footer);
        return area;
    }

    private BuildSettingsPage? ShownBuildSettings => pageHost.Controls.OfType<BuildSettingsPage>().FirstOrDefault();

    private void ShowPage(string page)
    {
        // Its own button doesn't throw away what was typed.
        if (ShownBuildSettings is { } settings && (page == activePage ? settings.Changed : !settings.CanLeave())) return;
        activePage = page;
        foreach (var (name, button) in navButtons)
        {
            button.Selected = name == page;
        }
        if (navButtons.Values.Any(b => b.Focused)) navButtons[page].Focus();
        var info = Pages[page];
        pageTitle.Text = info.Name;
        pageSubtitle.Text = info.Subtitle;
        var old = pageHost.Controls.Cast<Control>().Where(c => c != making && c != profiling && c != logging && c != buildSettingsPage).ToArray();
        // A page's own button can be what led here, so it's only thrown away afterwards.
        if (IsHandleCreated) BeginInvoke(() => { foreach (var control in old) control.Dispose(); });
        else foreach (var control in old) control.Dispose();
        Ui.Show(pageHost, pageHost.Controls.Clear, info.Make());
    }

    /// <summary>A page of the sidebar: its name (also its title), the tooltip of its button, the line under its title, and how it's made.</summary>
    private sealed record PageInfo(string Name, string Tip, string Subtitle, Func<Control> Make);

    private Dictionary<string, PageInfo>? pages;

    private Dictionary<string, PageInfo> Pages => pages ??= new PageInfo[]
    {
        new("Overview", "What the build has, and what may be wrong with it", "The open build at a glance.",
            () => new OverviewPage(game, build, () => ShowPage("Overview"))),
        new("Build Settings", "Title ID, names, region, save sizes and more, in the build's app.xml, meta.xml and cos.xml", "What the build's app.xml, meta.xml and cos.xml say.",
            BuildSettings),
        new("Make Image", "Makes a Download or Update Image of the build with the Cafe SDK, to install on a console", "An installable image of a build, for the console.",
            MakeImage),
        new("Icon", "The 128×128 icon of the Wii U Menu and HOME Menu (iconTex.tga)", "The title's icon in the HOME Menu.",
            () => new IconPage(game, build)),
        new("Boot Sound", "The sound while the game starts, up to 20 seconds (bootSound.btsnd)", "The sound that plays while the title starts.",
            () => new BootSoundPage(game, build)),
        new("Boot Logo", "The logo at the top of the GamePad while the game starts (bootLogoTex.tga)", "The logo at the top of the GamePad while the title starts.",
            () => new IconPage(game, build, PictureKind.BootLogo)),
        new("Boot Movie", "The short movie at the top of the GamePad while the game starts (bootMovie.h264)", "The movie at the top of the GamePad while the title starts.",
            () => new BootMoviePage(game, build)),
        new("Wii U Manual", "The e-manual that the HOME Menu opens: make, import and edit it", "The e-manual of the HOME Menu.",
            () => new ManualPage(game, build, () => making is not { Busy: true }, BuildChanged)),
        new("Profiling Tools", "Connects the Unity Profiler to a development build running on the Wii U", "The Unity Profiler over the network.",
            Profiling),
        new("Logging", "What the console writes to its log, over USB serial or the network", "What the console writes to its log, over USB serial or the network.",
            Logging),
        new("Help", "What each page does, and answers to common questions", "What each page does, and answers to common questions.",
            () => new HelpPage(ShowPage)),
        new("Settings", "Where the app keeps its files, and the programs it uses", "Where the app keeps its files, and the programs it uses.",
            () => new SettingsPage(() => making is { Busy: true } ? "An image is being made" : profiling is { Running: true } ? "The profiler is running" : null, game.Folder)),
    }.ToDictionary(p => p.Name);

    private MakeImagePage MakeImage()
    {
        if (making is { IsDisposed: false }) return making;
        var page = new MakeImagePage(game, build, () => ShowPage("Build Settings"));
        page.Finished += result => footerStatus.Text = $"{result} · {build.Name}";
        return making = page;
    }

    private BuildSettingsPage BuildSettings()
    {
        if (buildSettingsPage is null) buildSettingsPage = new BuildSettingsPage(game, build, () => making is not { Busy: true }, BuildChanged);
        // Another page, or Unity, can have changed the files.
        else buildSettingsPage.Refreshed();
        return buildSettingsPage;
    }

    private ProfilingPage Profiling()
    {
        if (profiling is null) profiling = new ProfilingPage(() => build, () => game);
        else profiling.Refreshed();
        return profiling;
    }

    private LoggingPage Logging()
    {
        if (logging is null) logging = new LoggingPage();
        else logging.Refreshed();
        return logging;
    }

    protected override void Dispose(bool disposing)
    {
        // It can be one that isn't shown.
        if (disposing)
        {
            making?.Dispose();
            profiling?.Dispose();
            logging?.Dispose();
            buildSettingsPage?.Dispose();
            tips.Dispose();
        }
        base.Dispose(disposing);
    }

    // It read the old files.
    private void BuildChanged()
    {
        if (making is not null && making.Parent is null) making.Dispose();
        making = null;
    }

    // A box of one line beeps at Enter. Pages that have a use for it handle it first, in the box's KeyDown.
    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        if (e.KeyChar == (char)Keys.Return && FromHandle(GetFocus()) is TextBox { AcceptsReturn: false } or TextBox { Multiline: false }) e.Handled = true;
        base.OnKeyPress(e);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetFocus();

    /// <summary>Starts the app again once the window has closed. A close the user calls off clears it.</summary>
    internal bool RestartWhenClosed;

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        if (RestartWhenClosed) Application.Restart();
    }

    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (!e.Cancel && ShownBuildSettings is { } settings && !settings.CanLeave()) e.Cancel = true;
        if (e.Cancel)
        {
            RestartWhenClosed = false;
            return;
        }
        if (making is not { Busy: true } page) return;
        e.Cancel = true;
        if (MessageBox.Show(this, "An image is being made. Stop it and close?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            RestartWhenClosed = false;
            return;
        }
        // Closed also when stopping fails: the user asked for it, and an error here would have nowhere to go.
        try { await page.StopAsync(); }
        catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
        if (!IsDisposed) Close();
    }

    internal static Button PrimaryButton(string text, int x, int y, EventHandler click)
    {
        var button = new Button { Text = text, Location = new Point(x, y), AutoSize = true, Height = 36, Padding = new Padding(12, 2, 12, 2), FlatStyle = FlatStyle.Flat, BackColor = Blue, ForeColor = Color.White, Font = new Font("Segoe UI Semibold", 8.5f, FontStyle.Bold), Cursor = Cursors.Hand };
        button.FlatAppearance.BorderSize = 0;
        button.EnabledChanged += (_, _) => button.BackColor = button.Enabled ? Blue : Line;
        button.Click += click;
        return button;
    }
}
