namespace WiiUUnityTools;

/// <summary>The open build at a glance: what it is, and what it has.</summary>
internal sealed class OverviewPage : UserControl
{
    private static Color Warning => Ui.Warning;
    private static Color Good => Ui.Good;
    private static readonly Color Frame = Color.FromArgb(30, 64, 112);

    private readonly string folder;
    private readonly CancellationTokenSource cancel = new();
    private readonly ToolTip tips = new() { AutoPopDelay = 20000 };
    private readonly PictureBox icon = Picture(Frame);
    private readonly PictureBox tv = Picture(Color.Black);
    private readonly PictureBox gamePad = Picture(Color.Black);
    private readonly Label sizeValue = CardLabel("…", 11, FontStyle.Bold, MainForm.Ink, 12, 37);
    private readonly Label sizeDetail = CardLabel("Counting the files", 8, FontStyle.Regular, MainForm.Muted, 13, 67);
    private readonly ListView list = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, ShowItemToolTips = true, HeaderStyle = ColumnHeaderStyle.Nonclickable,
        BorderStyle = BorderStyle.None, Font = new Font("Segoe UI", 9), BackColor = MainForm.Surface, ForeColor = MainForm.Ink
    };
    private BuildContents? contents;

    /// <param name="opened">The build as it was when it was opened.</param>
    public OverviewPage(UnityGame game, UnityBuild opened, Action refresh)
    {
        folder = opened.Folder;
        Dock = DockStyle.Fill;
        BackColor = MainForm.Canvas;

        var now = UnityBuild.Check(folder);
        var build = now ?? opened;
        AddItem(now is null ? new BuildItem("Build files", "", ItemState.Missing, "The folder is gone, or is no longer a Wii U build")
            : now.Complete ? new BuildItem("Build files", "", ItemState.Ok, "")
            : new BuildItem("Build files", "", ItemState.Missing, string.Join(", ", now.Problems)));
        try
        {
            var xml = BuildXml.Read(folder);
            if (TitleId.IsUnityDefault(xml.TitleId)) AddItem(new BuildItem("Title ID", "app.xml", ItemState.Warning, TitleId.DefaultWarning));
            if (TitleId.Differences(game.Folder, xml) is { Count: > 0 } differ)
                AddItem(new BuildItem("Unity project", "ProjectSettings.asset", ItemState.Warning, $"Has another {string.Join(", ", differ)}. Build Settings can put the build's there."));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { }

        list.Columns.Add("ITEM", 150);
        list.Columns.Add("STATUS", 75);
        list.Columns.Add("DETAILS", 200);
        // After the list itself has resized: only then does it update its scroll bars for the new width.
        list.SizeChanged += (_, _) => { if (list.IsHandleCreated) list.BeginInvoke(FillDetailColumn); };
        list.HandleCreated += (_, _) => list.BeginInvoke(FillDetailColumn);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = Padding.Empty };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 130));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 112));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(Hero(game, build, refresh), 0, 0);
        layout.Controls.Add(Cards(build), 0, 1);
        layout.Controls.Add(new Label { Text = "In this build", AutoSize = true, ForeColor = MainForm.Ink, Font = new Font("Segoe UI Semibold", 12, FontStyle.Bold), Margin = new Padding(0, 0, 0, 8) }, 0, 2);
        layout.Controls.Add(Details(), 0, 3);
        Controls.Add(layout);
        Ui.Fire(LoadAsync(), this);
    }

    private async Task LoadAsync()
    {
        var token = cancel.Token;
        try
        {
            var read = await Task.Run(() => BuildContents.Read(folder));
            if (token.IsCancellationRequested)
            {
                read.Dispose();
                return;
            }
            contents = read;
            icon.Image = read.Icon;
            tv.Image = read.TvImage;
            gamePad.Image = read.GamePadImage;
            list.BeginUpdate();
            foreach (var item in read.Items) AddItem(item);
            list.EndUpdate();

            var (bytes, files, debug) = await Task.Run(() => BuildContents.Measure(folder, token), token);
            if (token.IsCancellationRequested) return;
            sizeValue.Text = files == 0 ? "—" : Ui.ShowSize(bytes);
            sizeDetail.Text = files == 0 ? "No files" : debug > 0 ? $"{Ui.ShowSize(debug)} for debugging" : $"{files} files";
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            sizeValue.Text = "—";
            sizeDetail.Text = "Some files can't be read";
        }
    }

    private void AddItem(BuildItem item)
    {
        var (status, color) = item.State switch { ItemState.Ok => ("OK", Good), ItemState.Warning => ("Check", Warning), _ => ("Missing", Warning) };
        var row = new ListViewItem(item.Name) { UseItemStyleForSubItems = false };
        row.SubItems.Add(status, color, MainForm.Surface, list.Font);
        row.SubItems.Add(item.Detail, item.State == ItemState.Ok ? MainForm.Muted : Warning, MainForm.Surface, list.Font);
        var meaning = item.State switch { ItemState.Ok => "", ItemState.Warning => "Check: it is there, but something about it may be wrong.", _ => "Missing: the build doesn't have it, or it can't be read." };
        row.ToolTipText = string.Join("\n", new[] { item.File, item.Detail, meaning }.Where(t => t != ""));
        list.Items.Add(row);
    }

    private void FillDetailColumn()
    {
        if (list.Columns.Count < 3) return;
        var width = Math.Max(120, list.Width - SystemInformation.VerticalScrollBarWidth - 4 - list.Columns[0].Width - list.Columns[1].Width);
        if (list.Columns[2].Width != width) list.Columns[2].Width = width;
    }

    private Control Hero(UnityGame game, UnityBuild build, Action refresh)
    {
        var hero = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Frame, ColumnCount = 3, RowCount = 1, Padding = new Padding(16, 10, 22, 10), Margin = new Padding(0, 0, 0, 14) };
        hero.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112));
        hero.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        hero.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        icon.Dock = DockStyle.None;
        icon.Anchor = AnchorStyles.Left;
        icon.Size = new Size(96, 96);
        icon.Margin = Padding.Empty;

        var texts = new TableLayoutPanel { Anchor = AnchorStyles.Left | AnchorStyles.Right, AutoSize = true, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty };
        texts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        texts.Controls.Add(HeroLabel(build.Title == "" ? game.Name : build.Title, "Segoe UI Semibold", 15, 30, Color.White));
        texts.Controls.Add(HeroLabel(build.Name, "Segoe UI Semibold", 10, 22, Color.White));
        texts.Controls.Add(HeroLabel(string.Join("  ·  ", new[] { build.TitleId, game.EditorVersion is null ? "" : $"Unity {game.EditorVersion}" }.Where(t => t != "")), "Segoe UI", 9.5f, 22, Color.FromArgb(219, 231, 248)));

        var button = MainForm.PrimaryButton("Refresh", 0, 0, (_, _) => refresh());
        tips.SetToolTip(button, "Reads the build's files again, after Unity or another program changed them");
        tips.SetToolTip(icon, "The icon (iconTex.tga, 128×128) that the Wii U Menu shows for the game");
        button.Anchor = AnchorStyles.Right;
        hero.Controls.Add(icon, 0, 0);
        hero.Controls.Add(texts, 1, 0);
        hero.Controls.Add(button, 2, 0);
        return hero;
    }

    private Control Cards(UnityBuild build)
    {
        var cards = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = new Padding(0, 0, 0, 10) };
        for (var i = 0; i < 4; i++) cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        string Or(string text) => text == "" ? "—" : text;
        cards.Controls.Add(Card("TYPE", CardLabel(Or(build.Type), 11, FontStyle.Bold, MainForm.Ink, 12, 37), CardLabel("From the program's name", 8, FontStyle.Regular, MainForm.Muted, 13, 67)), 0, 0);
        cards.Controls.Add(Card("VERSION", CardLabel(Or(build.Version), 11, FontStyle.Bold, MainForm.Ink, 12, 37), CardLabel("Title version", 8, FontStyle.Regular, MainForm.Muted, 13, 67)), 1, 0);
        cards.Controls.Add(Card("BUILT", CardLabel(build.Built?.ToString("d") ?? "—", 11, FontStyle.Bold, MainForm.Ink, 12, 37), CardLabel(build.Built?.ToString("t") ?? "No program file", 8, FontStyle.Regular, MainForm.Muted, 13, 67)), 2, 0);
        cards.Controls.Add(Card("SIZE", sizeValue, sizeDetail), 3, 0);
        cards.GetControlFromPosition(3, 0)!.Margin = Padding.Empty;
        tips.SetToolTip(sizeValue, "All of the build's code, content and meta files. Debugging files (.elf, .map and such) are counted apart below.");
        return cards;
    }

    private static Control Card(string heading, Label value, Label detail)
    {
        var card = new Panel { Dock = DockStyle.Fill, BackColor = MainForm.Surface, Margin = new Padding(0, 0, 10, 0) };
        card.Controls.AddRange([CardLabel(heading, 7.5f, FontStyle.Bold, MainForm.Muted, 14, 14), value, detail]);
        return card;
    }

    private Control Details()
    {
        var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220));
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var table = new Panel { Dock = DockStyle.Fill, BackColor = MainForm.Surface, Padding = new Padding(14), Margin = new Padding(0, 0, 10, 0) };
        table.Controls.Add(list);

        var pictures = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = MainForm.Surface, ColumnCount = 1, RowCount = 4, Padding = new Padding(14, 10, 14, 14), Margin = Padding.Empty };
        pictures.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var (name, picture) in new[] { ("TV BOOT IMAGE", tv), ("GAMEPAD BOOT IMAGE", gamePad) })
        {
            pictures.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            pictures.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            pictures.Controls.Add(new Label { Text = name, AutoSize = true, ForeColor = MainForm.Muted, Font = new Font("Segoe UI", 7.5f, FontStyle.Bold), Margin = new Padding(0, 4, 0, 4) });
            pictures.Controls.Add(picture);
        }
        tips.SetToolTip(tv, "bootTvTex.tga: shown on the TV while the game starts, 1280×720");
        tips.SetToolTip(gamePad, "bootDrcTex.tga: shown on the GamePad while the game starts, 854×480");
        row.Controls.Add(table, 0, 0);
        row.Controls.Add(pictures, 1, 0);
        return row;
    }

    private static PictureBox Picture(Color back) => new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = back, Margin = Padding.Empty };

    private static Label CardLabel(string text, float size, FontStyle style, Color color, int x, int y) =>
        new() { Text = text, AutoSize = true, Location = new Point(x, y), ForeColor = color, Font = new Font(size > 10 ? "Segoe UI Semibold" : "Segoe UI", size, style), UseMnemonic = false };

    private static Label HeroLabel(string text, string font, float size, int height, Color color) =>
        new() { Text = text, AutoSize = false, AutoEllipsis = true, Dock = DockStyle.Fill, Height = height, TextAlign = ContentAlignment.MiddleLeft, ForeColor = color, Font = new Font(font, size), Margin = Padding.Empty, UseMnemonic = false };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            cancel.Cancel();
            tips.Dispose();
            icon.Image = tv.Image = gamePad.Image = null;
            contents?.Dispose();
        }
        base.Dispose(disposing);
    }
}
