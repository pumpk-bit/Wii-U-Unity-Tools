using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace WiiUUnityTools;

/// <summary>Edits one manual: its categories and pages, or the files of a language that is kept as XHTML files.</summary>
internal sealed partial class ManualEditor : UserControl
{
    private const string PictureFilter = "Pictures|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif;*.tga;*.tif;*.tiff;*.avif;*.psd;*.dds|All files|*.*";
    private const string FirstPage = "First page (menu)";
    private static readonly string[] MediaTypes = [".mp4", ".m4v", ".webm", ".mp3", ".m4a", ".ogg", ".wav"];
    private static readonly string[] SourceTypes = [".xhtml", ".html", ".htm", ".css", ".js", ".xml", ".opf", ".ncx", ".svg", ".json", ".txt"];
    private static readonly string[] PictureTypes = [".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif", ".tga", ".tif", ".tiff", ".avif", ".psd", ".dds"];

    // A file of a book. The longest of Super Mario Maker's manual has 64 000.
    private const int MostInFile = 1_000_000;

    private readonly UnityGame game;
    private readonly UnityBuild build;
    private readonly ManualPage page;
    private readonly PictureCache pictures = new();
    private readonly TempFolder temporary = new();
    private readonly Label name = Ui.Info();
    private readonly ComboBox language = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200, Margin = new Padding(6, 5, 0, 2), AccessibleName = "Language" };
    private readonly TreeView tree = new() { Dock = DockStyle.Fill, HideSelection = false, BorderStyle = BorderStyle.None, ShowLines = false, FullRowSelect = true, ItemHeight = 24, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), Margin = Padding.Empty, ShowNodeToolTips = true };
    // A node whose font is bolder than the tree's gets cut off, so it's the other way round.
    private readonly Font plain = new("Segoe UI", 9.5f);
    // Made once: a font set on a control isn't disposed with it, and the text box changes fonts on every selection.
    private readonly Font codeFont = new("Consolas", 9.5f);
    private readonly Font textFont = new("Segoe UI", 10.5f);
    private readonly Font nameFont = new("Segoe UI Semibold", 11);
    private readonly TextBox titleBox = new() { Dock = DockStyle.Fill, MaxLength = 120, Font = new Font("Segoe UI Semibold", 11), Margin = new Padding(0, 0, 0, 6), PlaceholderText = "Title", AccessibleName = "Title" };
    private readonly CodeBox body = new() { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle, DetectUrls = false, AcceptsTab = false, HideSelection = false, ScrollBars = RichTextBoxScrollBars.Vertical, Margin = Padding.Empty, AccessibleName = "Text of the page" };
    private readonly Label status = Ui.Info();
    private readonly Label message = Ui.Info();
    private readonly CheckBox keep = new() { Text = "Also for new builds (WiiUMeta folder of the Unity project)", AutoSize = true, UseMnemonic = false };
    private readonly FlowLayoutPanel tools = new() { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(0, 0, 0, 4) };
    private readonly FlowLayoutPanel treeTools = new() { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(0, 6, 0, 0) };
    private readonly LayoutPreview layoutView;
    private readonly BookView bookView = new();
    private readonly PictureBox pictureView = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = MainForm.Canvas, Margin = Padding.Empty, Visible = false };
    private readonly Button saveAs;
    private readonly Button put;
    private readonly Button browse;
    private readonly Button music;
    private readonly CheckBox internet = new() { Text = "Internet", AutoSize = true, Anchor = AnchorStyles.None };
    private readonly CheckBox playMusic = new() { Text = "Music", AutoSize = true, Anchor = AnchorStyles.None };
    private readonly BgmPlayer bgm = new();
    private Button? video;
    private Button? web;
    private readonly System.Windows.Forms.Timer settling = new() { Interval = 500 };
    private readonly ToolTip tips = new() { AutoPopDelay = 20000 };
    private readonly BackgroundWork working = new();
    private CancellationTokenSource? making;
    private ManualText? text;                // null for XHTML files, and when the text can't be read
    private ManualCategory? category;        // what is being edited
    private ManualEntry? entry;
    private string? file;                    // or a file of the book
    private string code = "";
    private bool changed, filling;
    private int previews;
    private string? generated;               // the text's pages that the preview shows
    private MemoryStream? pictureData;
    private OriginalManual? original;        // what the language was imported from
    private OriginalManual.Plan? plan;       // what becomes of the page's layout

    public ManualEditor(UnityGame game, UnityBuild build, ManualProject manual, ManualPage page)
    {
        this.game = game;
        this.build = build;
        this.page = page;
        Manual = manual;
        Dock = DockStyle.Fill;
        BackColor = MainForm.Canvas;
        layoutView = new LayoutPreview(pictures);
        saveAs = Ui.PlainButton("Save as…", () => Ui.Fire(SaveAsAsync(), this));
        put = MainForm.PrimaryButton("Put in build", 0, 0, (_, _) => Ui.Fire(PutAsync(), this));
        browse = Ui.PlainButton("Browser", () => { if (bookView.File is { } shown) Open(shown); });
        tips.SetToolTip(browse, "Open the page in the PC's browser");
        music = Ui.PlainButton("Music…", ChooseMusic);
        BuildLayout();
        settling.Tick += (_, _) => Settle();
        tree.AfterSelect += (_, e) => { if (!filling) Select(e.Node); };
        titleBox.TextChanged += (_, _) => TitleChanged();
        body.TextChanged += (_, _) => BodyChanged();
        body.KeyDown += BodyKey;
        body.AllowDrop = true;
        body.DragEnter += (_, e) => { if (text is not null && entry is not null && Ui.Dropped(e) is { } f && (PictureTypes.Contains(Path.GetExtension(f).ToLowerInvariant()) || IsXhtml && Video.IsVideo(f))) e.Effect = DragDropEffects.Copy; };
        body.DragDrop += (_, e) => { if (Ui.Dropped(e) is { } f) InsertFile(f); };
        tree.AllowDrop = true;
        tree.DragEnter += (_, e) => { if (IsBook && Ui.Dropped(e) is not null) e.Effect = DragDropEffects.Copy; };
        tree.DragDrop += (_, e) => { if (IsBook && Ui.Dropped(e) is { } f) AddFiles([f]); };
        layoutView.Arranged += ShowStatus;
        bookView.Followed += Followed;
        bookView.Outside += address => Say($"On the console, this opens the website {address}");
        bookView.Failed += problem => Say($"Preview: {problem}", warning: true);
        internet.CheckedChanged += (_, _) => bookView.Internet = internet.Checked;
        playMusic.CheckedChanged += (_, _) => PlayMusic();
        // Only while the manual is on the screen.
        VisibleChanged += (_, _) => PlayMusic();
        ParentChanged += (_, _) => PlayMusic();
        language.SelectedIndexChanged += (_, _) => { if (!filling && language.SelectedItem is Language l) ShowLanguage(l.Code); };
        keep.Visible = File.Exists(Path.Combine(game.Folder, "Assets", "Editor", "WiiUMetaFiles.cs"));
        ShowName();
        Say("Everything is saved as you type.");
        FillLanguages(null);
    }

    private sealed record Language(string Code)
    {
        public override string ToString() => ManualProject.Describe(Code);
    }

    public ManualProject Manual { get; }

    private bool IsBook => code != "" && Manual.IsBook(code);
    private bool IsXhtml => Manual.Kind == ManualKind.Xhtml;

    // ------------------------------------------------------------ languages

    private void ShowName()
    {
        name.Text = $"{Manual.Name}  ·  {(IsXhtml ? "XHTML" : "Normal e-manual")}";
        name.Font = nameFont;
        name.ForeColor = MainForm.Ink;
        music.Visible = playMusic.Visible = IsXhtml;
        ShowTools();
    }

    private void ChooseMusic()
    {
        bgm.Stop();
        using (var form = new MusicForm(Manual.Name, Path.Combine(Manual.Folder, ManualProject.MusicFile)))
            form.ShowDialog(this);
        PlayMusic();
    }

    private bool closed;

    // Visible stays true when the editor is taken off the page, so the form is asked too.
    private bool OnScreen => !closed && !IsDisposed && !Disposing && Visible && Parent is not null && FindForm() is { Visible: true };

    /// <summary>The editor is closed: its music stops and doesn't come back.</summary>
    internal void Close()
    {
        closed = true;
        bgm.Stop();
    }

    /// <summary>The manual's music while it's being edited, as on the console, when Music is on.</summary>
    private void PlayMusic()
    {
        if (!playMusic.Checked || !IsXhtml || !OnScreen)
        {
            bgm.Stop();
            return;
        }
        if (bgm.Play(Path.Combine(Manual.Folder, ManualProject.MusicFile)) is { } problem)
        {
            Say(problem, warning: true);
            playMusic.Checked = false;
        }
    }

    internal void FillLanguages(string? select)
    {
        select ??= code;
        var all = Manual.AllLanguages;
        filling = true;
        language.Items.Clear();
        foreach (var l in all) language.Items.Add(new Language(l));
        filling = false;
        var at = Math.Max(0, Array.IndexOf(all, select));
        if (all.Length == 0) ShowLanguage("");
        else if (language.SelectedIndex != at) language.SelectedIndex = at;
        else ShowLanguage(all[at]);
    }

    private void ShowLanguage(string newCode)
    {
        Flush();
        code = newCode;
        text = null;
        category = null;
        entry = null;
        file = null;
        original = null;
        var problem = code == "" ? "The manual has no languages. Add one with Manual ▾." : null;
        if (code != "" && !IsBook)
        {
            try
            {
                text = Manual.ReadText(code);
                original = OriginalManual.Open(Manual.Folder, code);
            }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { problem = e.Message; }
        }
        FillTree();
        Tools();
        if (text is { Cuts.Count: > 0 }) Say(status.Text, warning: true);
        if (problem is null) return;
        status.Text = problem.ReplaceLineEndings(" ");
        status.ForeColor = Ui.Warning;
    }

    private void FillTree(object? select = null)
    {
        filling = true;
        tree.BeginUpdate();
        tree.Nodes.Clear();
        if (text is not null)
        {
            if (IsXhtml) tree.Nodes.Add(new TreeNode(FirstPage) { Tag = FirstPage, NodeFont = plain, ForeColor = MainForm.Muted });
            foreach (var c in text.Categories)
            {
                var node = new TreeNode(Shown(c.Name, "Category")) { Tag = c };
                foreach (var p in c.Pages) node.Nodes.Add(new TreeNode(Shown(p.Title, "Page")) { Tag = p, NodeFont = plain });
                tree.Nodes.Add(node);
            }
        }
        else if (IsBook)
        {
            foreach (var f in BookFiles()) tree.Nodes.Add(new TreeNode(f.StartsWith("OEBPS/", StringComparison.Ordinal) ? f[6..] : f) { Tag = f, ToolTipText = f, NodeFont = plain, ForeColor = IsSource(f) ? MainForm.Ink : MainForm.Muted });
        }
        tree.ExpandAll();
        var wanted = Nodes().FirstOrDefault(n => select is not null && Equals(n.Tag, select)) ?? Nodes().FirstOrDefault(n => n.Tag is ManualEntry) ?? Nodes().FirstOrDefault();
        tree.SelectedNode = wanted;
        tree.EndUpdate();
        filling = false;
        Select(wanted);
    }

    // The pages in reading order, then everything else.
    private List<string> BookFiles()
    {
        var folder = Manual.BookFolder(code);
        var all = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".tmp", StringComparison.Ordinal) && !f.EndsWith(".new", StringComparison.Ordinal)).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).Where(f => f is not "mimetype" and not "META-INF/container.xml").Order(StringComparer.OrdinalIgnoreCase).ToList();
        List<string> pages;
        try { pages = Epub.Pages(folder); }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { pages = []; }
        return [.. pages.Where(p => all.Contains(p)), .. all.Where(f => !pages.Contains(f)).OrderBy(f => !IsSource(f))];
    }

    private IEnumerable<TreeNode> Nodes() => tree.Nodes.Cast<TreeNode>().SelectMany(n => n.Nodes.Cast<TreeNode>().Prepend(n));

    private static string Shown(string title, string otherwise) => title == "" ? otherwise : ManualButtons.Plain(title);

    private static bool IsSource(string f) => SourceTypes.Contains(Path.GetExtension(f).ToLowerInvariant());

    // ------------------------------------------------------------ what is being edited

    private void Select(TreeNode? node)
    {
        Flush();
        entry = node?.Tag as ManualEntry;
        category = node?.Tag as ManualCategory ?? (entry is null ? null : text?.Categories.FirstOrDefault(c => c.Pages.Contains(entry)));
        file = IsBook ? node?.Tag as string : null;
        var problem = "";
        string? source = null;
        if (file is not null && IsSource(file))
        {
            try
            {
                var path = ManualProject.Inside(Manual.BookFolder(code), file);
                var bytes = new FileInfo(path).Length;
                if (bytes > 4 * MostInFile) problem = TooLong(bytes);
                else source = HtmlReader.ReadText(path).ReplaceLineEndings("\n");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { problem = e.Message; }
            if (source is { Length: > MostInFile and var length }) (source, problem) = (null, TooLong(length));
        }
        filling = true;
        titleBox.Visible = !IsBook;
        titleBox.Enabled = category is not null;
        titleBox.PlaceholderText = entry is null && category is not null ? "Name of the category" : "Title of the page";
        titleBox.Text = entry?.Title ?? category?.Name ?? "";
        body.ReadOnly = entry is null && source is null;
        body.BackColor = body.ReadOnly ? MainForm.Canvas : MainForm.Surface;
        body.Font = IsBook ? codeFont : textFont;
        body.WordWrap = !IsBook;
        body.ScrollBars = IsBook ? RichTextBoxScrollBars.Both : RichTextBoxScrollBars.Vertical;
        body.MaxLength = int.MaxValue;
        body.Text = entry?.Body ?? source ?? "";
        body.MaxLength = Most;
        body.ClearUndo();
        body.Select(0, 0);
        filling = false;
        foreach (Control tool in tools.Controls) tool.Enabled = entry is not null || tool == web && IsPage && source is not null;
        Preview();
        if (problem == "") return;
        status.Text = problem;
        status.ForeColor = Ui.Warning;
    }

    private int Most => entry is not null ? ManualText.MostInPage : MostInFile;

    private static string TooLong(long length) => $"This file is too long to be changed here ({length:N0} characters). Use another program.";

    /// <summary>Whether there is room for what is put in the place of the selection; otherwise says that there isn't.</summary>
    private bool Fits(long length, int instead)
    {
        var all = body.TextLength - instead + length;
        // What is too long already can be shortened.
        if (all <= Most || length <= instead) return true;
        page.Refuse($"That doesn't fit: {(entry is not null ? "a page" : "a file")} can have {Most:N0} characters, and there would be {all:N0}." + (entry is not null ? " Split the text into several pages." : ""));
        return false;
    }

    /// <summary>Instead of the selection. With the box's own limit, everything is gone when a line ends with two characters and there's just too much.</summary>
    private void Put(string fresh)
    {
        body.MaxLength = int.MaxValue;
        body.SelectedText = fresh;
        body.MaxLength = Most;
    }

    private void TitleChanged()
    {
        if (filling || category is null) return;
        var typed = ManualText.OneLine(titleBox.Text);
        if (entry is not null) entry.Title = typed;
        else category.Name = typed;
        if (tree.SelectedNode is { } node) node.Text = Shown(typed, entry is not null ? "Page" : "Category");
        Changed();
    }

    private void BodyChanged()
    {
        if (filling || body.ReadOnly) return;
        if (entry is not null) entry.Body = body.Text.ReplaceLineEndings("\n");
        else if (file is null) return;
        Changed();
    }

    private void Changed()
    {
        changed = true;
        settling.Stop();
        settling.Start();
    }

    private void Settle()
    {
        settling.Stop();
        Flush();
        Preview();
    }

    /// <summary>Saves what was typed.</summary>
    public bool Flush()
    {
        settling.Stop();
        if (!changed) return true;
        try
        {
            if (text is not null) Manual.WriteText(code, text);
            else if (file is not null)
            {
                // It's saved as UTF-8, whatever it was before.
                var source = Declaration().Replace(body.Text.ReplaceLineEndings("\n"), "$1\"UTF-8\"");
                SafeFile.Write(ManualProject.Inside(Manual.BookFolder(code), file), new UTF8Encoding(false).GetBytes(source));
            }
            changed = false;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Say("Not saved: " + e.Message, warning: true);
            return false;
        }
    }

    private void BodyKey(object? sender, KeyEventArgs e)
    {
        // Only text: a page has no fonts and no alignment of its own.
        if (e.Control && e.KeyCode == Keys.V || e.Shift && e.KeyCode == Keys.Insert)
        {
            e.Handled = e.SuppressKeyPress = true;
            PasteText();
        }
        else if (e.Control && !e.Alt && e.KeyCode is Keys.L or Keys.E or Keys.R or Keys.J or Keys.D1 or Keys.D2 or Keys.D5 or Keys.Oemplus or Keys.I) e.Handled = e.SuppressKeyPress = true;
    }

    private void PasteText()
    {
        if (body.ReadOnly) return;
        try
        {
            if (entry is not null && Clipboard.ContainsFileDropList() && Clipboard.GetFileDropList() is { Count: 1 } files && (PictureTypes.Contains(Path.GetExtension(files[0]!).ToLowerInvariant()) || IsXhtml && Video.IsVideo(files[0]!))) InsertFile(files[0]!);
            else if (Clipboard.ContainsText())
            {
                var pasted = Clipboard.GetText(TextDataFormat.UnicodeText);
                // Two characters end a line there, and one here.
                if (pasted.Length <= 2 * Most) pasted = pasted.ReplaceLineEndings("\n");
                if (Fits(pasted.Length, body.SelectionLength)) Put(pasted);
            }
        }
        catch (System.Runtime.InteropServices.ExternalException) { }
        catch (OutOfMemoryException) { page.Refuse("That's too much text."); }
    }

    /// <summary>Puts a mark before the lines of the selection, or takes it away.</summary>
    private void Mark(string mark)
    {
        if (entry is null) return;
        var all = body.Text;
        var from = body.SelectionStart == 0 ? 0 : all.LastIndexOf('\n', body.SelectionStart - 1) + 1;
        var last = Math.Max(body.SelectionStart, body.SelectionStart + body.SelectionLength - 1);
        var to = last >= all.Length ? all.Length : all.IndexOf('\n', last) is >= 0 and var end ? end : all.Length;
        var lines = all[from..to].Split('\n');
        var there = lines.Where(l => l.Trim() != "").ToArray() is { Length: > 0 } filled && filled.All(l => l.StartsWith(mark, StringComparison.Ordinal));
        var fresh = string.Join('\n', lines.Select(l => there ? (l.StartsWith(mark, StringComparison.Ordinal) ? l[mark.Length..] : l) : l.Trim() == "" && lines.Length > 1 ? l : mark + Marks().Replace(l, "")));
        if (!Fits(fresh.Length, to - from)) return;
        body.Select(from, to - from);
        Put(fresh);
        body.Select(from + fresh.Length, 0);
        body.Focus();
    }

    private void Insert(string inserted)
    {
        if (entry is null && !IsPage || body.ReadOnly || !Fits(inserted.Length, body.SelectionLength)) return;
        Put(inserted);
        body.Focus();
    }

    internal void InsertPicture(string picture)
    {
        if (entry is null || text is null) return;
        try { InsertLine($"[img: {Manual.AddPicture(picture)}]"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { page.Refuse(e.Message); }
    }

    private void InsertLine(string line)
    {
        var before = body.SelectionStart > 0 && body.Text[body.SelectionStart - 1] != '\n' ? "\n" : "";
        var after = body.SelectionStart + body.SelectionLength < body.TextLength && body.Text[body.SelectionStart + body.SelectionLength] != '\n' ? "\n" : "";
        Insert(before + line + after);
    }

    private void InsertFile(string from)
    {
        if (Video.IsVideo(from)) Ui.Fire(InsertVideoAsync(from), this);
        else InsertPicture(from);
    }

    /// <summary>Adds a video to the page. Others can be edited while it's converted.</summary>
    internal async Task InsertVideoAsync(string from)
    {
        if (entry is null || text is null || !IsXhtml) return;
        var (into, of) = (entry, text);
        Say($"Converting {Path.GetFileName(from)}… This can take a while.");
        UseWaitCursor = true;
        try
        {
            var added = await Work(() => Manual.AddVideo(from, closing.Token));
            if (IsDisposed) return;
            var line = $"[video: {added}]";
            if (entry == into) InsertLine(line);
            else if (text == of && of.Pages.Contains(into))
            {
                into.Body = into.Body == "" ? line : into.Body.TrimEnd('\n') + "\n" + line;
                changed = true;
                // What is edited now belongs to the same text.
                Flush();
            }
            Say($"Added {Path.GetFileName(added)} ({Ui.ShowSize(new FileInfo(ManualProject.Inside(Manual.Folder, added)).Length)}).");
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (IsDisposed) return;
            Say("");
            page.Refuse(e.Message);
        }
        finally { if (!IsDisposed) UseWaitCursor = false; }
    }

    private void ChooseVideo()
    {
        using var dialog = new OpenFileDialog { Filter = Video.Filter, Title = "Add a video" };
        if (dialog.ShowDialog(this) == DialogResult.OK) Ui.Fire(InsertVideoAsync(dialog.FileName), this);
    }

    private bool IsPage => file is not null && Path.GetExtension(file).ToLowerInvariant() is ".xhtml" or ".html" or ".htm";

    private void ChooseLink()
    {
        if (body.ReadOnly || !IsXhtml || entry is null && !IsPage) return;
        var (from, length) = (body.SelectionStart, body.SelectionLength);
        string address = "https://", label;
        var all = body.Text;
        if (entry is null)
        {
            label = body.SelectedText;
            if (label.AsSpan().ContainsAny('<', '>', '&') || !WebLink.Fits(all, from))
            {
                page.Refuse("A link can't be there. Put the cursor in the text of the page, outside of < and >, or select some of it.");
                return;
            }
            label = ManualText.OneLine(label);
        }
        else
        {
            // The one the cursor is in is changed.
            var begin = from == 0 ? 0 : all.LastIndexOf('\n', from - 1) + 1;
            var end = all.IndexOf('\n', from) is >= 0 and var e ? e : all.Length;
            label = ManualText.OneLine(body.SelectedText);
            if (from + length <= end && ManualText.Link().Match(all[begin..end].Trim()) is { Success: true } old)
            {
                (address, label) = (old.Groups[1].Value, old.Groups[2].Value);
                (from, length) = (begin, end - begin);
            }
        }
        using var form = new AskForm("Web link", "Add");
        form.Note("A button that opens a website in the console's browser. The console must be online. Its browser is old, so link to a page you know opens on a Wii U.");
        var where = form.Line("Address", address, 500);
        var words = form.Line("Text", label, 100);
        form.Problem = () => WebLink.Address(where.Text) is null ? "Type a website address that begins with http:// or https://, such as https://example.com" : null;
        form.Shown += (_, _) => where.Select(where.TextLength, 0);
        if (form.ShowDialog(this) != DialogResult.OK) return;
        body.Select(from, length);
        InsertLink(where.Text, words.Text);
    }

    /// <summary>Puts a link to a website in the place of what is selected.</summary>
    internal void InsertLink(string address, string label)
    {
        if (WebLink.Address(address) is not { } good) return;
        label = ManualText.OneLine(label);
        if (entry is not null) InsertLine(WebLink.Line(good, label));
        else if (IsPage) Insert(WebLink.Element(good, label));
    }

    private void ChoosePicture()
    {
        using var dialog = new OpenFileDialog { Filter = PictureFilter, Title = "Add a picture" };
        if (dialog.ShowDialog(this) == DialogResult.OK) InsertPicture(dialog.FileName);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            closed = true;
            Flush();
            bgm.Dispose();
            settling.Dispose();
            making?.Cancel();
            closing.Cancel();
            tips.Dispose();
            pictureView.Image?.Dispose();
            pictureData?.Dispose();
            working.WhenIdle(() =>
            {
                pictures.Dispose();
                temporary.Dispose();
            });
        }
        var fonts = disposing ? new[] { tree.Font, titleBox.Font, plain, codeFont, textFont, nameFont } : Array.Empty<Font>();
        base.Dispose(disposing);
        // Only once the controls that use them are gone.
        foreach (var font in fonts) font.Dispose();
    }

    [GeneratedRegex("""^(<\?xml[^>]*?\sencoding\s*=\s*)(?:"[^"]*"|'[^']*')""")]
    private static partial Regex Declaration();

    [GeneratedRegex("^(## |- )")]
    private static partial Regex Marks();
}
