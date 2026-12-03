using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace WiiUUnityTools;

/// <summary>The controls of the editor and its toolbars.</summary>
internal sealed partial class ManualEditor
{
    // ------------------------------------------------------------ the layout

    private void BuildLayout()
    {
        var layout = Ui.Table((SizeType.AutoSize, 0), (SizeType.Percent, 100), (SizeType.Absolute, 56));
        var menu = new ContextMenuStrip();
        var manual = Ui.PlainButton("Manual ▾", () => { });
        manual.Click += (_, _) => menu.Show(manual, new Point(0, manual.Height));
        menu.Items.Add("Import a language…", null, (_, _) => ChooseImport());
        menu.Items.Add("Add a language…", null, (_, _) => AddLanguage());
        var remove = menu.Items.Add("Remove this language…", null, (_, _) => RemoveLanguage());
        menu.Items.Add(new ToolStripSeparator());
        var back = menu.Items.Add("Put this page back as it was imported", null, (_, _) => PutBack());
        menu.Items.Add("Look…", null, (_, _) => ChangeLook());
        var kind = menu.Items.Add("", null, (_, _) => ChangeKind());
        var files = menu.Items.Add("Turn this language into XHTML files…", null, (_, _) => TurnIntoFiles());
        var check = menu.Items.Add("Check the XHTML files", null, (_, _) => CheckBook());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Show the folder", null, (_, _) => Ui.ShowInExplorer(Manual.Folder));
        menu.Opening += (_, _) =>
        {
            remove.Enabled = code != "";
            back.Visible = original is not null && !IsXhtml;
            back.Enabled = entry is not null && plan?.From is { } from && (entry.Title != from.Title || entry.Body.Trim() != from.Body.Trim());
            kind.Text = IsXhtml ? "Make it a normal e-manual" : "Make it an XHTML manual";
            files.Visible = IsXhtml && text is not null;
            check.Visible = IsBook;
        };
        var head = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 5, RowCount = 1, Margin = new Padding(0, 0, 0, 8) };
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        name.Dock = DockStyle.Fill;
        name.Margin = new Padding(10, 0, 0, 0);
        manual.Margin = new Padding(6, 2, 0, 2);
        var manuals = Ui.PlainButton("‹ Manuals", () => page.CloseEditor());
        tips.SetToolTip(manuals, "Back to the list of manuals. What you typed is saved as you go.");
        tips.SetToolTip(manual, "Add, import or remove languages, change the look, make it normal or XHTML, and more");
        tips.SetToolTip(language, "The language and region version you see and edit. The console shows the one of its own language and region.");
        head.Controls.Add(manuals, 0, 0);
        head.Controls.Add(name, 1, 0);
        head.Controls.Add(language, 2, 0);
        music.Margin = new Padding(6, 2, 0, 2);
        tips.SetToolTip(music, "The music that plays while the manual is open");
        head.Controls.Add(music, 3, 0);
        head.Controls.Add(manual, 4, 0);

        var middle = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        middle.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 200));
        middle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        middle.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var left = Ui.Card((SizeType.Percent, 100), (SizeType.AutoSize, 0));
        left.Padding = new Padding(10, 10, 8, 8);
        left.Margin = new Padding(0, 0, 8, 0);
        left.Controls.Add(tree, 0, 0);
        left.Controls.Add(treeTools, 0, 1);

        var center = Ui.Card((SizeType.AutoSize, 0), (SizeType.AutoSize, 0), (SizeType.Percent, 100), (SizeType.Absolute, 26));
        center.Padding = new Padding(12, 10, 12, 4);
        tools.Controls.Add(Tool("Heading", "Turns the selected lines into headings, or back into text", () => Mark("## ")));
        tools.Controls.Add(Tool("• Bullet", "Turns the selected lines into a bulleted list, or back into text", () => Mark("- ")));
        tools.Controls.Add(Tool("Picture…", "Adds a picture on a line of its own. You can also drop or paste one here", ChoosePicture));
        video = Tool("Video…", "Adds a video on a line of its own. You can also drop or paste one here.\nWrite full at the end of its line, as in [video: videos/x.mp4 640 full], for a button that shows it on the whole screen", ChooseVideo);
        tools.Controls.Add(video);
        web = Tool("Web link…", "Adds a button that opens a website in the console's browser", ChooseLink);
        tools.Controls.Add(web);
        var symbols = new ContextMenuStrip();
        symbols.ImageScalingSize = new Size(LogicalToDeviceUnits(20), LogicalToDeviceUnits(20));
        foreach (var symbol in ManualButtons.All) symbols.Items.Add($"{symbol.Label}    {{{symbol.Name}}}", symbol.Icon?.Picture(symbols.ImageScalingSize.Width, MainForm.Ink), (_, _) => Insert($"{{{symbol.Name}}}"));
        var buttons = Tool("Button ▾", "Adds the symbol of a controller button, such as A or the + button", () => { });
        buttons.Click += (_, _) => symbols.Show(buttons, new Point(0, buttons.Height));
        tools.Controls.Add(buttons);
        // The menus aren't controls of the editor, so they aren't disposed with it otherwise.
        Disposed += (_, _) =>
        {
            menu.Dispose();
            symbols.Dispose();
        };
        ShowTools();
        center.Controls.Add(titleBox, 0, 0);
        center.Controls.Add(tools, 0, 1);
        center.Controls.Add(body, 0, 2);
        center.Controls.Add(status, 0, 3);

        var right = Ui.Card((SizeType.AutoSize, 0), (SizeType.Percent, 100));
        right.Padding = new Padding(10, 8, 10, 10);
        var info = Ui.Info();
        info.Text = "Approximate";
        tips.SetToolTip(info, "The console's browser is older and has its own font.");
        tips.SetToolTip(internet, "Show the pages as on a console that is online, with pictures and videos from the internet.\nNintendo's manuals have other parts then.");
        tips.SetToolTip(playMusic, "Play the manual's background music while you work on it, as the console plays it while the manual is open");
        right.Controls.Add(Ui.Row("Preview", info, playMusic, internet, browse), 0, 0);
        var area = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 0), BorderStyle = BorderStyle.FixedSingle };
        area.Controls.AddRange([layoutView, bookView, pictureView]);
        right.Controls.Add(area, 0, 1);

        middle.Controls.Add(left, 0, 0);
        // The preview's width can be changed.
        var split = new SplitContainer { Dock = DockStyle.Fill, Margin = Padding.Empty, SplitterWidth = 8, TabStop = false };
        split.Panel1.Controls.Add(center);
        split.Panel2.Controls.Add(right);
        var started = false;
        split.SizeChanged += (_, _) =>
        {
            if (started || split.Width < 500) return;
            started = true;
            split.Panel1MinSize = split.Panel2MinSize = 200;
            split.SplitterDistance = split.Width * 48 / 100;
        };
        middle.Controls.Add(split, 1, 0);

        var ends = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false };
        saveAs.Anchor = AnchorStyles.Left;
        saveAs.Margin = new Padding(0, 0, 8, 0);
        put.Margin = Padding.Empty;
        ends.Controls.AddRange([saveAs, put]);
        tips.SetToolTip(saveAs, "Makes the Manual.bfma and saves it as a file of your choice, without putting it in the build");
        tips.SetToolTip(put, $"Makes the Manual.bfma and writes it to the build's meta folder; the old one is kept. Nintendo's tools take at most {Ui.ShowSize(ManualBuild.MostSize)}. Make a new image to see it on the console.");
        tips.SetToolTip(keep, "Also puts the Manual.bfma in the Unity project's WiiUMeta folder, which the project's WiiUMetaFiles.cs copies into each new build");
        tips.SetToolTip(titleBox, "The title of the page, or the name of the category, as the manual's list shows it");

        layout.Controls.Add(head, 0, 0);
        layout.Controls.Add(middle, 0, 1);
        layout.Controls.Add(Ui.Bottom(keep, message, ends), 0, 2);
        Controls.Add(layout);
    }

    private Button Tool(string label, string tip, Action click)
    {
        var button = Ui.PlainButton(label, click);
        button.Margin = new Padding(0, 0, 4, 4);
        button.Padding = new Padding(2, 0, 2, 0);
        button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        tips.SetToolTip(button, tip);
        return button;
    }

    // Files are edited as they are, except for the links.
    private void ShowTools()
    {
        foreach (Control tool in tools.Controls) tool.Visible = tool == web ? IsXhtml : !IsBook && (tool != video || IsXhtml);
    }

    // What can be done with the tree depends on what is in it.
    private void Tools()
    {
        ShowTools();
        foreach (var old in treeTools.Controls.Cast<Control>().ToArray()) old.Dispose();
        treeTools.Controls.Clear();
        if (code == "") return;
        if (IsBook)
        {
            treeTools.Controls.Add(Tool("Add files…", "Adds pages, styles, pictures or videos. You can also drop files here", () =>
            {
                using var dialog = new OpenFileDialog { Multiselect = true, Title = "Add files", Filter = "All files|*.*" };
                if (dialog.ShowDialog(this) == DialogResult.OK) AddFiles(dialog.FileNames);
            }));
            treeTools.Controls.Add(Tool("Remove", "Moves the selected file to the Recycle Bin", Remove));
            return;
        }
        if (text is null) return;
        treeTools.Controls.Add(Tool("+ Page", "Adds a new page after this one", AddPage));
        treeTools.Controls.Add(Tool("+ Category", "Adds a new category after this one", AddCategory));
        treeTools.Controls.Add(Tool("▲", "Move up", () => MoveBy(-1)));
        treeTools.Controls.Add(Tool("▼", "Move down", () => MoveBy(1)));
        treeTools.Controls.Add(Tool("Remove", "Removes the selected page or category", Remove));
    }
}
