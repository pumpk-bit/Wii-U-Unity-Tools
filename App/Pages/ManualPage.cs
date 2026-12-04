using System.Globalization;

namespace WiiUUnityTools;

/// <summary>The build's manual, and the manuals saved next to the app. One can be opened in the editor.</summary>
internal sealed class ManualPage : UserControl
{
    private readonly UnityGame game;
    private readonly UnityBuild build;
    private readonly Func<bool> titleIdFree;
    private readonly Action titleIdChanged;
    private readonly Label currentInfo = new() { AutoSize = true, ForeColor = MainForm.Muted, Font = new Font("Segoe UI", 9), Margin = new Padding(0, 4, 0, 8), UseMnemonic = false };
    private readonly Label idInfo = new() { AutoSize = true, ForeColor = MainForm.Muted, Font = new Font("Segoe UI", 9), Margin = new Padding(0, 4, 0, 8), UseMnemonic = false };
    private readonly ListView list = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, BorderStyle = BorderStyle.None, Font = new Font("Segoe UI", 9.5f), Margin = new Padding(0, 6, 0, 0) };
    private readonly Label empty = new() { Text = "No manuals yet. Make a new one, import one, or look at a demo.", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = MainForm.Muted, BackColor = MainForm.Surface };
    private readonly Label message = Ui.Info();
    private readonly Control overview;
    private readonly Button takeCurrent;
    private readonly Button saveCurrent;
    private readonly Button open;
    private readonly Button more;
    private readonly ToolTip tips = new() { AutoPopDelay = 20000 };
    private ManualEditor? editor;

    /// <param name="titleIdFree">Whether the build's XML files can be changed now.</param>
    /// <param name="titleIdChanged">They were.</param>
    public ManualPage(UnityGame game, UnityBuild build, Func<bool> titleIdFree, Action titleIdChanged)
    {
        this.game = game;
        this.build = build;
        this.titleIdFree = titleIdFree;
        this.titleIdChanged = titleIdChanged;
        Dock = DockStyle.Fill;
        BackColor = MainForm.Canvas;
        takeCurrent = Ui.PlainButton("Edit a copy", TakeCurrent);
        saveCurrent = Ui.PlainButton("Save as…", SaveCurrent);
        open = MainForm.PrimaryButton("Open", 0, 0, (_, _) => OpenSelected());
        more = Ui.PlainButton("More ▾", () => { });
        overview = BuildLayout();
        Controls.Add(overview);
        list.SelectedIndexChanged += (_, _) => Usable();
        list.ItemActivate += (_, _) => OpenSelected();
        list.KeyDown += (_, e) => { if (e.KeyCode == Keys.Delete) DeleteSelected(); };
        AllowDrop = true;
        DragEnter += (_, e) => { if (editor is null && Ui.Dropped(e) is { } file && NewManualDialog.CanImport(file)) e.Effect = DragDropEffects.Copy; };
        DragDrop += (_, e) => { if (editor is null && Ui.Dropped(e) is { } file) New(file); };
        ReadCurrent();
        Fill();
    }

    internal Action<string> Refuse = text => MessageBox.Show(text, "Wii U Manual", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    internal Func<string, bool> Confirm = text => MessageBox.Show(text, "Wii U Manual", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK;

    private string BuildFile => Path.Combine(build.Folder, "meta", "Manual.bfma");
    internal ManualEditor? Editor => editor;

    private ManualProject? Selected => list.SelectedItems is [{ Tag: ManualProject manual }] ? manual : null;

    // ------------------------------------------------------------ the build

    /// <summary>The build's title ID, or "" when it can't be read.</summary>
    internal static string TitleIdOf(UnityBuild build)
    {
        try
        {
            var xml = BuildXml.Read(build.Folder);
            return xml.TitleId;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return ""; }
    }

    private void ReadCurrent()
    {
        ManualInfo? info = null;
        var good = false;
        try
        {
            info = ManualInfo.Read(File.ReadAllBytes(BuildFile));
            var videos = new DirectoryInfo(Path.GetDirectoryName(BuildFile)!).GetFiles(MetaVideos.Pattern);
            info = info with { Size = info.Size + videos.Sum(v => v.Length) };
            var problem = info.Kind == ManualKind.Xhtml ? MetaVideos.Problem(build.Folder, TitleIdOf(build)) : null;
            good = info.Kind is not null;
            if (info.Size > ManualBuild.MostSize || problem is not null) good = false;
            currentInfo.Text = info.Kind is null ? "The SDK's default manual, which only reads DUMMY" : Describe(info) + (problem is null ? "" : "\n" + problem);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { currentInfo.Text = "None: the image gets the SDK's default manual"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or KeyNotFoundException) { currentInfo.Text = e.Message; }
        currentInfo.ForeColor = good ? MainForm.Muted : Ui.Warning;
        takeCurrent.Enabled = info?.Kind is not null;
        saveCurrent.Enabled = info is not null;
        var id = TitleIdOf(build);
        var opens = TitleId.OpensXhtml(id);
        var wrong = info?.Kind == ManualKind.Xhtml && !opens || info?.Kind == ManualKind.Normal && opens;
        idInfo.Text = id == "" ? "The title ID can't be read" : $"Title ID {id}: " + (opens ? "its manual opens in the browser, so it must be XHTML" : "its manual opens in the e-Manual app, so it must be a normal one");
        idInfo.ForeColor = wrong ? Ui.Warning : MainForm.Muted;
    }

    private static string Describe(ManualInfo info) =>
        $"{(info.Kind == ManualKind.Xhtml ? "XHTML" : "Normal")}  ·  {(info.Languages.Length == 1 ? info.Languages[0] : info.Languages.Length + " languages")}  ·  {info.Pages} page{(info.Pages == 1 ? "" : "s")}  ·  {Ui.ShowSize(info.Size)}" + (info.Size > ManualBuild.MostSize ? $", over Nintendo's limit of {Ui.ShowSize(ManualBuild.MostSize)}" : "");

    /// <summary>Asks for a title ID that can have an XHTML manual. True when the build has one.</summary>
    internal bool AskTitleId()
    {
        if (TitleId.OpensXhtml(TitleIdOf(build))) return true;
        if (!titleIdFree())
        {
            Refuse("An image is being made, so the title ID can't be changed now.");
            return false;
        }
        if (!ShowTitleId()) return false;
        titleIdChanged();
        ReadCurrent();
        return true;
    }

    /// <summary>The title ID the build can get for a normal manual: the Unity project's, or a new one that the project gets too.</summary>
    internal (string Id, bool New) NormalTitleId() =>
        TitleId.Project(game.Folder) is { } id && !TitleId.OpensXhtml(id) ? (id, false) : (TitleId.GenerateNormal(TitleId.Used(game)), true);

    /// <summary>False when it can't be changed; the reason is said.</summary>
    internal bool SetTitleId(string id, bool project)
    {
        if (!titleIdFree())
        {
            Refuse("An image is being made, so the title ID can't be changed now.");
            return false;
        }
        if (project && TitleId.IsOpenInUnity(game.Folder))
        {
            Refuse("Unity has this project open and would write the old ID back. Close it first.");
            return false;
        }
        try { TitleIdDialog.Set(game, build, id, project); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Refuse(e.Message);
            return false;
        }
        titleIdChanged();
        ReadCurrent();
        return true;
    }

    internal Func<bool> ShowTitleId => showTitleId ??= () =>
    {
        using var dialog = new TitleIdDialog(game, build);
        return dialog.ShowDialog(this) == DialogResult.OK;
    };
    internal Func<bool>? showTitleId;

    internal void ChangeTitleId()
    {
        if (!titleIdFree())
        {
            Refuse("An image is being made, so the title ID can't be changed now.");
            return;
        }
        if (!ShowTitleId()) return;
        titleIdChanged();
        ReadCurrent();
        Say($"The title ID is {TitleIdOf(build)} now. The files before are in the build's {BuildXml.XmlBackupFolder} folder.");
    }

    private void TakeCurrent()
    {
        try { TakeFile(BuildFile, build.Title); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or KeyNotFoundException) { Refuse(e.Message); }
    }

    /// <summary>Opens a Manual.bfma as a new manual.</summary>
    internal void TakeFile(string file, string name)
    {
        var data = File.ReadAllBytes(file);
        var info = ManualInfo.Read(data);
        var manual = ManualProject.Create(ManualProject.FreeName(name), info.Kind ?? ManualKind.Normal, build.Title);
        var notes = new HashSet<string>();
        try { ManualBuild.TakeBfma(manual, data, notes, Path.GetDirectoryName(Path.GetFullPath(file))); }
        catch
        {
            manual.Discard();
            throw;
        }
        Edit(manual);
        if (notes.Count > 0) editor!.Tell(notes);
    }

    private void SaveCurrent()
    {
        using var dialog = new SaveFileDialog { Filter = "Wii U manual|*.bfma", FileName = "Manual.bfma", AddExtension = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try { File.Copy(BuildFile, dialog.FileName, overwrite: true); Say($"Saved {Path.GetFileName(dialog.FileName)}" + (Directory.EnumerateFiles(Path.GetDirectoryName(BuildFile)!, MetaVideos.Pattern).Any() ? ", without its videos" : "")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Refuse(e.Message); }
    }

    // ------------------------------------------------------------ the list

    private void Fill(string? select = null)
    {
        select ??= Selected?.Name;
        list.BeginUpdate();
        list.Items.Clear();
        List<ManualProject> all;
        try { all = ManualProject.All(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { all = []; Say(e.Message); }
        foreach (var manual in all)
        {
            var languages = manual.AllLanguages;
            var item = new ListViewItem([manual.Name, manual.Kind == ManualKind.Xhtml ? "XHTML" : "Normal", languages.Length > 4 ? $"{languages.Length} languages" : string.Join(", ", languages), manual.Changed.ToString("g", CultureInfo.CurrentCulture)]) { Tag = manual };
            list.Items.Add(item);
            if (manual.Name == select) item.Selected = item.Focused = true;
        }
        if (list.SelectedItems.Count == 0 && list.Items.Count > 0) list.Items[0].Selected = true;
        list.EndUpdate();
        empty.Visible = list.Items.Count == 0;
        list.Visible = !empty.Visible;
        Usable();
    }

    private void Usable() => open.Enabled = Selected is not null;

    internal void New(string? file = null)
    {
        using var dialog = new NewManualDialog(build, RegionOf(build), file);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        Make(dialog.Choice);
    }

    internal static uint RegionOf(UnityBuild build)
    {
        try { return BuildXml.Read(build.Folder).Region; }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return 2; }
    }

    /// <summary>Makes the manual that was asked for and opens it.</summary>
    internal void Make(NewManual choice)
    {
        ManualProject? manual = null;
        var notes = new HashSet<string>();
        UseWaitCursor = true;
        try
        {
            var bfma = choice.File is { } f && Path.GetExtension(f).Equals(".bfma", StringComparison.OrdinalIgnoreCase) ? File.ReadAllBytes(f) : null;
            var kind = bfma is null ? choice.Kind : ManualInfo.Read(bfma).Kind ?? ManualKind.Normal;
            manual = ManualProject.Create(choice.Name, kind, build.Title);
            if (bfma is not null) ManualBuild.TakeBfma(manual, bfma, notes, Path.GetDirectoryName(Path.GetFullPath(choice.File!)));
            else
            {
                var first = choice.Languages[0];
                if (choice.File is null) manual.WriteText(first, ManualProject.Starter(build.Title));
                else Import(manual, choice.File, first, choice.KeepLook, notes);
                foreach (var other in choice.Languages.Skip(1)) manual.CopyLanguage(first, other);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or KeyNotFoundException)
        {
            manual?.Discard();
            Refuse(e.Message);
            return;
        }
        finally { UseWaitCursor = false; }
        Edit(manual);
        if (notes.Count > 0) editor!.Tell(notes);
        // An XHTML manual is of no use without it.
        if (manual.Kind == ManualKind.Xhtml) AskTitleId();
        editor!.ShowTitleId();
    }

    /// <summary>One language from a file that isn't a Manual.bfma.</summary>
    internal static void Import(ManualProject manual, string file, string code, bool keepLook, HashSet<string> notes)
    {
        switch (Path.GetExtension(file).ToLowerInvariant())
        {
            case ".epub":
                Epub.Unpack(File.ReadAllBytes(file), manual.BookFolder(code));
                break;
            case ".txt":
                manual.WriteText(code, ManualBuild.TakeText(file, manual, notes));
                break;
            case not (".html" or ".htm" or ".xhtml"):
                throw new InvalidDataException($"{Path.GetFileName(file)} isn't a kind of file that can be imported.");
            default:
                if (keepLook) HtmlImport.ToBook(file, manual.BookFolder(code), code, notes);
                else manual.WriteText(code, HtmlImport.ToText(file, manual, notes));
                break;
        }
    }

    /// <summary>Opens the copy of a demo manual, which is made when there isn't one.</summary>
    internal void Demo(string name)
    {
        var made = false;
        Try(() =>
        {
            var manual = DemoManual.Find(name);
            made = manual is null;
            Edit(manual ?? DemoManual.Create(name, RegionOf(build)));
        });
        // Not yet about the title ID: that only matters in a build.
        editor?.Welcome(made
            ? "This is your copy of the demo, saved as you type. Once it's deleted, Demo makes a new one."
            : "Your copy of the demo from before. Once it's deleted, Demo makes a new one.");
    }

    private void OpenSelected()
    {
        if (Selected is { } manual) Edit(manual);
    }

    internal void Edit(ManualProject manual)
    {
        if (editor is not null) CloseEditor();
        editor = new ManualEditor(game, build, manual, this);
        overview.Visible = false;
        Controls.Add(editor);
    }

    internal void CloseEditor()
    {
        if (editor is not { } closing) return;
        var name = closing.Manual.Name;
        editor = null;
        closing.Close();
        closing.Flush();
        Controls.Remove(closing);
        overview.Visible = true;
        ReadCurrent();
        Fill(name);
        // Its own button can be what led here.
        if (IsHandleCreated) BeginInvoke(closing.Dispose);
        else closing.Dispose();
    }

    private void DeleteSelected()
    {
        if (Selected is not { } manual || !Confirm($"Move “{manual.Name}” to the Recycle Bin?")) return;
        Try(() => ManualProject.Recycle(manual.Folder));
        Fill();
    }

    private void RenameSelected()
    {
        if (Selected is not { } manual || AskForm.Text1(this, "Rename", "Name", manual.Name, n => n.Equals(manual.Name, StringComparison.OrdinalIgnoreCase) ? null : ManualProject.NameProblem(n)) is not { } name) return;
        Try(() => manual.Rename(name));
        Fill(name);
    }

    private void Try(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException) { if (e is not OperationCanceledException) Refuse(e.Message); }
    }

    private void Say(string text) => message.Text = text;

    // ------------------------------------------------------------ the layout

    private Control BuildLayout()
    {
        var layout = Ui.Table((SizeType.AutoSize, 0), (SizeType.Percent, 100), (SizeType.Absolute, 30));
        var top = Ui.Card((SizeType.AutoSize, 0), (SizeType.AutoSize, 0), (SizeType.AutoSize, 0));
        top.AutoSize = true;
        top.Margin = new Padding(0, 0, 0, 10);
        top.Controls.Add(Ui.Row("In this build", Ui.Info(), takeCurrent, saveCurrent), 0, 0);
        top.Controls.Add(currentInfo, 0, 1);
        var id = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
        var change = new LinkLabel { Text = "Change…", AutoSize = true, LinkColor = MainForm.Blue, ActiveLinkColor = MainForm.Blue, LinkBehavior = LinkBehavior.HoverUnderline, Font = new Font("Segoe UI", 9), Margin = new Padding(4, 4, 0, 0) };
        change.LinkClicked += (_, _) => ChangeTitleId();
        id.Controls.AddRange([idInfo, change]);
        top.Controls.Add(id, 0, 2);

        var card = Ui.Card((SizeType.AutoSize, 0), (SizeType.Percent, 100));
        var menu = new ContextMenuStrip();
        menu.Items.Add("Rename…", null, (_, _) => RenameSelected());
        menu.Items.Add("Duplicate", null, (_, _) => { if (Selected is { } manual) Try(() => Fill(manual.Duplicate().Name)); });
        menu.Items.Add("Delete…", null, (_, _) => DeleteSelected());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Show the folder", null, (_, _) => Try(() =>
        {
            Directory.CreateDirectory(ManualProject.Root);
            Ui.ShowInExplorer(Selected?.Folder ?? ManualProject.Root);
        }));
        menu.Opening += (_, _) => { foreach (var i in new[] { 0, 1, 2 }) menu.Items[i].Enabled = Selected is not null; };
        more.Click += (_, _) => menu.Show(more, new Point(0, more.Height));
        list.ContextMenuStrip = menu;
        var demos = new ContextMenuStrip();
        foreach (var (name, about) in DemoManual.All) demos.Items.Add(name, null, (_, _) => Demo(name)).ToolTipText = about;
        var demo = Ui.PlainButton("Demo ▾", () => { });
        demo.Click += (_, _) => demos.Show(demo, new Point(0, demo.Height));
        // Menus aren't children of the page, so they aren't disposed with it.
        Disposed += (_, _) => { menu.Dispose(); demos.Dispose(); };
        var newButton = Ui.PlainButton("New…", () => New());
        var import = Ui.PlainButton("Import…", ChooseImport);
        tips.SetToolTip(newButton, "Makes a new manual of a few pages to begin with, normal or XHTML, in the languages you choose");
        tips.SetToolTip(import, "Makes a manual from a Manual.bfma, an EPUB, web pages or a wiiumeta.py text file. Or drop the file on this page.");
        tips.SetToolTip(demo, "Opens your copy of a demo manual, to see what a manual can have");
        tips.SetToolTip(more, "Rename, duplicate or delete the chosen manual, or show its folder");
        tips.SetToolTip(open, "Opens the chosen manual in the editor (or double-click it)");
        tips.SetToolTip(takeCurrent, "Opens the build's Manual.bfma in the editor as a new manual; the build's stays as it is");
        tips.SetToolTip(saveCurrent, "Saves the build's Manual.bfma to a file of your choice");
        tips.SetToolTip(change, "Gives the build another title ID. Which range it is in decides whether its manual is normal or XHTML.");
        card.Controls.Add(Ui.Row("Manuals", Ui.Info(), newButton, import, demo, more, open), 0, 0);
        list.Columns.Add("Name", 220);
        list.Columns.Add("Kind", 80);
        list.Columns.Add("Languages", 200);
        list.Columns.Add("Changed", 150);
        list.SizeChanged += (_, _) => list.Columns[0].Width = Math.Max(140, list.ClientSize.Width - 80 - 200 - 150 - 4);
        var area = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        area.Controls.Add(empty);
        area.Controls.Add(list);
        card.Controls.Add(area, 0, 1);
        layout.Controls.Add(top, 0, 0);
        layout.Controls.Add(card, 0, 1);
        layout.Controls.Add(message, 0, 2);
        return layout;
    }

    private void ChooseImport()
    {
        using var dialog = new OpenFileDialog { Filter = NewManualDialog.Filter, Title = "Import a manual" };
        if (dialog.ShowDialog(this) == DialogResult.OK) New(dialog.FileName);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && editor is not null)
        {
            editor.Flush();
            editor.Dispose();
        }
        if (disposing) tips.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>A manual to make.</summary>
/// <param name="File">What to fill it from; null for a few pages to begin with.</param>
/// <param name="KeepLook">For web pages: as XHTML files, not as pages for the editor.</param>
internal sealed record NewManual(string Name, ManualKind Kind, string[] Languages, string? File, bool KeepLook);

/// <summary>Asks what a new manual should be.</summary>
internal sealed class NewManualDialog : Form
{
    public const string Filter = "Manuals and web pages|*.bfma;*.epub;*.html;*.htm;*.xhtml;*.txt|Wii U manual|*.bfma|EPUB|*.epub|Web pages|*.html;*.htm;*.xhtml|Text of wiiumeta.py|*.txt|All files|*.*";
    private static readonly string[] Types = [".bfma", ".epub", ".html", ".htm", ".xhtml", ".txt"];

    private readonly string? file;
    private readonly bool isBfma, isEpub, isHtml;
    private readonly TextBox name = new() { Width = 330, Margin = new Padding(0, 2, 0, 10) };
    private readonly RadioButton normal = new() { Text = "Normal e-manual", AutoSize = true, Checked = true };
    private readonly RadioButton xhtml = new() { Text = "XHTML", AutoSize = true };
    private readonly RadioButton pages = new() { Text = "Pages for the editor (texts and pictures)", AutoSize = true, Checked = true };
    private readonly RadioButton look = new() { Text = "XHTML files that keep their look", AutoSize = true };
    private readonly CheckedListBox languages = new() { Width = 330, Height = 112, CheckOnClick = true, BorderStyle = BorderStyle.FixedSingle, IntegralHeight = false, Margin = new Padding(0, 2, 0, 0) };
    private readonly Label problem = new() { AutoSize = true, MaximumSize = new Size(400, 0), ForeColor = Ui.Warning, Margin = new Padding(0, 8, 0, 0), UseMnemonic = false };
    private readonly Button make;
    private readonly ToolTip tips = new() { AutoPopDelay = 20000 };
    private readonly string[] codes = [.. ManualProject.Regions.SelectMany(r => r.Languages.Select(l => $"{r.Region}_{l}"))];

    public NewManualDialog(UnityBuild build, uint regions, string? file)
    {
        this.file = file;
        var type = Path.GetExtension(file ?? "").ToLowerInvariant();
        isBfma = type == ".bfma";
        isEpub = type == ".epub";
        isHtml = type is ".html" or ".htm" or ".xhtml";
        Text = file is null ? "New manual" : $"Import {Path.GetFileName(file)}";
        Font = new Font("Segoe UI", 9.5f);
        BackColor = MainForm.Surface;
        ForeColor = MainForm.Ink;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        Icon = AppLogo.Icon;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        make = MainForm.PrimaryButton(file is null ? "Make" : "Import", 0, 0, (_, _) => DialogResult = DialogResult.OK);
        make.Margin = new Padding(8, 0, 0, 0);
        var cancel = Ui.PlainButton("Cancel", () => DialogResult = DialogResult.Cancel);
        AcceptButton = make;
        CancelButton = cancel;

        var all = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(20, 16, 20, 16) };
        void Head(string text) => all.Controls.Add(new Label { Text = text, AutoSize = true, ForeColor = MainForm.Muted, Margin = new Padding(0, 4, 0, 0) });
        void Note(string text) => all.Controls.Add(new Label { Text = text, AutoSize = true, MaximumSize = new Size(380, 0), ForeColor = MainForm.Muted, Font = new Font("Segoe UI", 8.5f), Margin = new Padding(20, 0, 0, 4) });
        Head("Name");
        all.Controls.Add(name);
        if (!isBfma && !isEpub)
        {
            Head("Kind");
            all.Controls.Add(normal);
            Note("For the e-Manual app. Works with every title ID that isn't in the XHTML range.");
            all.Controls.Add(xhtml);
            Note("Web pages for the console's browser, with colors and links. Needs a title ID of the XHTML range.");
        }
        if (isHtml)
        {
            Head("As");
            var how = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = Padding.Empty };
            how.Controls.AddRange([pages, look]);
            all.Controls.Add(how);
        }
        if (!isBfma)
        {
            Head(isEpub || file is not null ? "Language (others get a copy)" : "Languages (others get a copy of the first)");
            foreach (var code in codes) languages.Items.Add(ManualProject.Describe(code), ManualProject.Regions.Any(r => (regions & r.Flag) != 0 && code == $"{r.Region}_{r.Languages[0]}"));
            if (languages.CheckedItems.Count == 0) languages.SetItemChecked(1, true);
            all.Controls.Add(languages);
        }
        tips.SetToolTip(name, "The manual's name in this app's list of manuals");
        tips.SetToolTip(pages, "Turns the web pages into pages of text and pictures that the editor can change");
        tips.SetToolTip(look, "Keeps the web pages as XHTML files with their own look. Only for XHTML manuals.");
        tips.SetToolTip(languages, "The region and language versions the manual has. The console shows the one of its own language and region.");
        all.Controls.Add(problem);
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, Margin = new Padding(0, 12, 0, 0) };
        buttons.Controls.AddRange([cancel, make]);
        all.Controls.Add(buttons);
        Controls.Add(all);

        name.Text = ManualProject.FreeName(file is null || isHtml && Path.GetFileNameWithoutExtension(file) == "index" || isBfma ? build.Title : Path.GetFileNameWithoutExtension(file));
        xhtml.Checked = isEpub || TitleId.OpensXhtml(ManualPage.TitleIdOf(build));
        name.TextChanged += (_, _) => Check();
        xhtml.CheckedChanged += (_, _) => Check();
        look.CheckedChanged += (_, _) => Check();
        languages.ItemCheck += (_, _) => { if (IsHandleCreated) BeginInvoke(Check); };
        Check();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) tips.Dispose();
        base.Dispose(disposing);
    }

    public static bool CanImport(string file) => Types.Contains(Path.GetExtension(file).ToLowerInvariant());

    public NewManual Choice => new(name.Text.Trim(), isEpub || xhtml.Checked ? ManualKind.Xhtml : ManualKind.Normal, [.. languages.CheckedIndices.Cast<int>().Select(i => codes[i])], file, isHtml && look.Checked && xhtml.Checked);

    private void Check()
    {
        look.Enabled = xhtml.Checked;
        if (!xhtml.Checked) pages.Checked = true;
        problem.Text = ManualProject.NameProblem(name.Text.Trim()) ?? (!isBfma && languages.CheckedItems.Count == 0 ? "Choose a language." : "");
        make.Enabled = problem.Text == "";
    }
}
