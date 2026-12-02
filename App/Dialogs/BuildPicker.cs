namespace WiiUUnityTools;

/// <summary>Choose a Unity game, find its builds, select one.</summary>
internal sealed class BuildPicker : UserControl
{
    private static Color Warning => Ui.Warning;
    private static Color Good => Ui.Good;

    private readonly AppSettings settings;
    private readonly Label gamePath = PathLabel();
    private readonly Label gameDetail = DetailLabel();
    private readonly Label buildsPath = PathLabel();
    private readonly Label buildsDetail = DetailLabel();
    private readonly Label selection = new() { AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty, Font = new Font("Segoe UI Semibold", 9.5f), ForeColor = MainForm.Muted, UseMnemonic = false };
    private readonly Button chooseBuilds = SecondaryButton("Choose…");
    private readonly Button rescan = SecondaryButton("Scan again");
    private readonly Button select = MainForm.PrimaryButton("Open build", 0, 0, (_, _) => { });
    private readonly ListView list = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false,
        HeaderStyle = ColumnHeaderStyle.Nonclickable, BorderStyle = BorderStyle.None, BackColor = MainForm.Surface,
        ForeColor = MainForm.Ink, Font = new Font("Segoe UI", 9), ShowItemToolTips = true
    };

    private readonly ToolTip tips = new() { AutoPopDelay = 20000 };
    private string? buildsFolder;

    /// <summary>The user opened a complete build; it is saved as the game's selected build.</summary>
    public event Action<UnityGame, UnityBuild>? BuildChosen;

    public BuildPicker(AppSettings settings)
    {
        this.settings = settings;
        Dock = DockStyle.Fill;
        BackColor = MainForm.Canvas;
        Margin = Padding.Empty;

        foreach (var (text, width) in new[] { ("BUILD", 150), ("FILES", 130), ("TYPE", 65), ("VERSION", 65), ("BUILT", 115), ("TITLE ID", 135), ("TITLE", 160) })
            list.Columns.Add(text, width);
        list.SizeChanged += (_, _) => { if (list.IsHandleCreated) list.BeginInvoke(FillTitleColumn); };
        list.HandleCreated += (_, _) => list.BeginInvoke(FillTitleColumn);
        list.SelectedIndexChanged += (_, _) => UpdateButtons();
        list.ItemActivate += (_, _) => SelectBuild();

        var chooseGame = SecondaryButton("Choose…");
        chooseGame.Click += (_, _) => ChooseGame();
        chooseBuilds.Click += (_, _) => ChooseBuildsFolder();
        rescan.Click += (_, _) => Reload();
        select.Click += (_, _) => SelectBuild();
        tips.SetToolTip(chooseGame, "Choose the Unity project's folder: the one with Assets and ProjectSettings in it");
        tips.SetToolTip(chooseBuilds, "Choose the folder Unity builds the Wii U builds into, if it isn't found by itself");
        tips.SetToolTip(rescan, "Looks for builds in the folder again, after Unity made a new one");
        tips.SetToolTip(select, "Opens the chosen build (or double-click it). Only complete builds, with code, content and meta folders, can be opened.");

        var listCard = new Panel { Dock = DockStyle.Fill, BackColor = MainForm.Surface, Padding = new Padding(14), Margin = new Padding(0, 0, 0, 12) };
        listCard.Controls.Add(list);

        var bottom = Row(selection, rescan, select);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = Padding.Empty };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(FolderCard("UNITY GAME", gamePath, gameDetail, chooseGame), 0, 0);
        layout.Controls.Add(FolderCard("BUILDS FOLDER", buildsPath, buildsDetail, chooseBuilds), 0, 1);
        layout.Controls.Add(listCard, 0, 2);
        layout.Controls.Add(bottom, 0, 3);
        Controls.Add(layout);
        Reload();
    }

    /// <summary>The current game, or null when none is chosen or its folder is gone.</summary>
    public UnityGame? Game { get; private set; }

    public Button OpenButton => select;

    public void FocusList()
    {
        if (list.Items.Count > 0) list.Focus();
    }

    /// <summary>Reads the disk again: the game, its builds folder and the builds in it.</summary>
    public void Reload()
    {
        Game = settings.Game is null ? null : UnityGame.Open(settings.Game);
        buildsFolder = null;
        list.Items.Clear();
        if (Game is null)
        {
            SetText(gamePath, settings.Game ?? "No game chosen");
            SetDetail(gameDetail, settings.Game is null
                ? "Choose the project's folder, the one with Assets and ProjectSettings in it."
                : "This folder is gone, or is no longer a Unity project.", settings.Game is null ? MainForm.Muted : Warning);
            SetText(buildsPath, "—");
            SetDetail(buildsDetail, "Choose a game first.", MainForm.Muted);
        }
        else
        {
            SetText(gamePath, Game.Folder);
            SetDetail(gameDetail, Game.Name + (Game.EditorVersion is null ? "" : $"  ·  Unity {Game.EditorVersion}"), MainForm.Muted);
            LoadBuilds();
        }
        UpdateButtons();
    }

    private void LoadBuilds()
    {
        var chosen = settings.For(Game!.Folder).BuildsFolder;
        buildsFolder = chosen is not null && Directory.Exists(chosen) ? chosen : Game.FindBuildsFolder();
        if (buildsFolder is null)
        {
            SetText(buildsPath, "Not found");
            SetDetail(buildsDetail, "This game has no Builds folder. Choose where its builds are.", Warning);
            return;
        }
        SetText(buildsPath, buildsFolder);

        List<UnityBuild> builds;
        int others;
        try { (builds, others) = UnityBuild.Scan(buildsFolder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            SetDetail(buildsDetail, $"Can't read this folder: {e.Message}", Warning);
            return;
        }

        var selected = settings.For(Game.Folder).SelectedBuild;
        list.BeginUpdate();
        foreach (var build in builds)
        {
            var isSelected = build.Complete && build.Folder.Equals(selected, StringComparison.OrdinalIgnoreCase);
            var files = build.Complete ? "OK" : "Missing: " + string.Join(", ", build.Problems);
            var item = new ListViewItem((isSelected ? "✓ " : "") + build.Name)
            {
                Tag = build, Selected = isSelected, Focused = isSelected, ForeColor = build.Complete ? MainForm.Ink : MainForm.Muted,
                ToolTipText = build.Complete ? build.Folder : files, UseItemStyleForSubItems = false
            };
            if (isSelected) item.Font = new Font(list.Font, FontStyle.Bold);
            item.SubItems.Add(files, build.Complete ? Good : Warning, MainForm.Surface, list.Font);
            foreach (var text in new[] { build.Type, build.Version, build.Built?.ToString("g") ?? "", build.TitleId, build.Title })
                item.SubItems.Add(text, item.ForeColor, MainForm.Surface, list.Font);
            list.Items.Add(item);
        }
        list.EndUpdate();

        var complete = builds.Count(b => b.Complete);
        var summary = complete switch { 0 => "No complete builds here.", 1 => "1 build.", _ => $"{complete} builds." };
        if (builds.Count > complete) summary += $"  {builds.Count - complete} incomplete.";
        if (others > 0) summary += others == 1 ? "  1 other folder isn't a Wii U build." : $"  {others} other folders aren't Wii U builds.";
        if (chosen is not null && chosen != buildsFolder) summary += "  (The folder chosen before is gone.)";
        SetDetail(buildsDetail, summary, complete == 0 ? Warning : MainForm.Muted);
    }

    // The title takes what the other columns leave.
    private void FillTitleColumn()
    {
        var last = list.Columns[^1];
        var width = Math.Max(160, list.Width - SystemInformation.VerticalScrollBarWidth - 4 - list.Columns.Cast<ColumnHeader>().Where(c => c != last).Sum(c => c.Width));
        if (last.Width != width) last.Width = width;
    }

    private void ChooseGame()
    {
        if (PickFolder("Choose the Unity game's folder", settings.Game) is not { } folder) return;
        if (UnityGame.Open(folder) is null)
        {
            MessageBox.Show(this, "This isn't a Unity project: it has no Assets and ProjectSettings folders.\n\n" + folder,
                "Unity game", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        settings.Game = folder;
        Save();
        Reload();
        if (buildsFolder is null) ChooseBuildsFolder();
    }

    private void ChooseBuildsFolder()
    {
        if (Game is null || PickFolder($"Where are the builds of {Game.Name}?", buildsFolder ?? Game.Folder) is not { } folder) return;
        var own = Game.FindBuildsFolder();
        settings.For(Game.Folder).BuildsFolder = folder.Equals(own, StringComparison.OrdinalIgnoreCase) ? null : folder;
        Save();
        Reload();
    }

    private void SelectBuild()
    {
        if (Game is null || list.SelectedItems.Count == 0 || list.SelectedItems[0].Tag is not UnityBuild listed) return;
        // The folder can have changed since the list was made.
        var build = UnityBuild.Check(listed.Folder);
        if (build is not { Complete: true })
        {
            var what = build is null ? "It's gone, or is no longer a Wii U build." : "Missing:\n" + string.Join("\n", build.Problems);
            MessageBox.Show(this, $"{listed.Name} can't be opened.\n\n{what}", "Open build", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            Reload();
            return;
        }
        settings.For(Game.Folder).SelectedBuild = build.Folder;
        Save();
        BuildChosen?.Invoke(Game, build);
    }

    private void UpdateButtons()
    {
        chooseBuilds.Enabled = Game is not null;
        rescan.Enabled = settings.Game is not null;
        select.Enabled = list.SelectedItems.Count > 0 && list.SelectedItems[0].Tag is UnityBuild { Complete: true };
        select.BackColor = select.Enabled ? MainForm.Blue : MainForm.Line;
        if (list.SelectedItems.Count > 0 && list.SelectedItems[0].Tag is UnityBuild { Complete: false } broken)
        {
            selection.Text = $"{broken.Name} is missing: {string.Join(", ", broken.Problems)}";
            selection.ForeColor = Warning;
            return;
        }

        // Only a build that is still there and complete counts as selected.
        var saved = Game is null ? null : settings.For(Game.Folder).SelectedBuild;
        var current = saved is null ? null : list.Items.Cast<ListViewItem>().Select(i => (UnityBuild)i.Tag!)
            .FirstOrDefault(b => b.Complete && b.Folder.Equals(saved, StringComparison.OrdinalIgnoreCase));
        selection.Text = current is not null ? $"Last used: {current.Name}" + (current.Type == "" ? "" : $" ({current.Type})")
            : saved is not null ? $"{Path.GetFileName(saved)} was used last, but it's incomplete or gone."
            : "";
        selection.ForeColor = current is not null ? MainForm.Ink : saved is not null ? Warning : MainForm.Muted;
    }

    private void Save()
    {
        if (!settings.Save())
            MessageBox.Show(this, "The choice couldn't be saved for the next start.\n\n" + AppSettings.FilePath, "Settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private string? PickFolder(string title, string? start)
    {
        using var dialog = new FolderBrowserDialog { Description = title, UseDescriptionForTitle = true, ShowNewFolderButton = false };
        if (start is not null && Directory.Exists(start)) dialog.InitialDirectory = start;
        return dialog.ShowDialog(this) == DialogResult.OK ? Path.TrimEndingDirectorySeparator(dialog.SelectedPath) : null;
    }

    private static Control FolderCard(string heading, Label path, Label detail, Button button)
    {
        var texts = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty };
        texts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        texts.Controls.Add(new Label { Text = heading, AutoSize = true, ForeColor = MainForm.Muted, Font = new Font("Segoe UI", 7.5f, FontStyle.Bold), Margin = new Padding(0, 0, 0, 4) }, 0, 0);
        texts.Controls.Add(path, 0, 1);
        texts.Controls.Add(detail, 0, 2);
        var card = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = MainForm.Surface, Padding = new Padding(18, 12, 14, 12), Margin = new Padding(0, 0, 0, 12) };
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        card.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        button.Anchor = AnchorStyles.Right;
        card.Controls.Add(texts, 0, 0);
        card.Controls.Add(button, 1, 0);
        return card;
    }

    private static Control Row(Control left, params Control[] right)
    {
        var row = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 1 + right.Length, RowCount = 1, Margin = Padding.Empty };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.Controls.Add(left, 0, 0);
        for (var i = 0; i < right.Length; i++)
        {
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            right[i].Margin = new Padding(10, 0, 0, 0);
            row.Controls.Add(right[i], i + 1, 0);
        }
        return row;
    }

    // Long paths end in "…" instead of pushing the button away; the tooltip of AutoEllipsis has the rest.
    private static Label PathLabel() => new() { AutoSize = false, AutoEllipsis = true, Dock = DockStyle.Fill, Height = 24, TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Segoe UI Semibold", 10), ForeColor = MainForm.Ink, Margin = Padding.Empty, UseMnemonic = false };
    private static Label DetailLabel() => new() { AutoSize = false, AutoEllipsis = true, Dock = DockStyle.Fill, Height = 20, TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Segoe UI", 9), ForeColor = MainForm.Muted, Margin = Padding.Empty, UseMnemonic = false };

    private static void SetText(Label label, string text) => label.Text = text;

    protected override void Dispose(bool disposing)
    {
        if (disposing) tips.Dispose();
        base.Dispose(disposing);
    }

    private static void SetDetail(Label label, string text, Color color)
    {
        label.Text = text;
        label.ForeColor = color;
    }

    private static Button SecondaryButton(string text)
    {
        var button = new Button { Text = text, AutoSize = true, Height = 36, Padding = new Padding(12, 2, 12, 2), FlatStyle = FlatStyle.Flat, BackColor = MainForm.Surface, ForeColor = MainForm.Ink, Font = new Font("Segoe UI Semibold", 8.5f), Cursor = Cursors.Hand };
        button.FlatAppearance.BorderColor = MainForm.Line;
        return button;
    }
}
