namespace WiiUUnityTools;

/// <summary>What each page does, and answers to common questions. The topics can be searched.</summary>
internal sealed class HelpPage : UserControl
{
    /// <summary>A topic. Lines that begin with "# " are headings, "- " bullets.</summary>
    internal sealed record Topic(string Title, string? Page, string Text);

    internal static readonly Topic[] Topics =
    [
        new("Getting started", null, """
            The app works on one Wii U build of a Unity game at a time: the folder Unity made, with code, content and meta in it.
            # The first steps
            - Choose the Unity game's folder (the one with Assets and ProjectSettings). The app finds its Builds folder, or asks where the builds are.
            - Open a build. Change build… at the bottom of the sidebar switches to another.
            - On the first start the app asks for the Cafe SDK, CafeSDKDeluxe and the Wii U common key. All three can be left for later, on the Settings page.
            # What goes where
            - Build Settings: the title ID, names, region, save data and the rest of app.xml, meta.xml and cos.xml.
            - Icon, Boot Sound, Boot Logo, Boot Movie and Wii U Manual: the build's meta files.
            - Make Image: an image to install on the console.
            - Profiling Tools and Logging: a running title on the console.
            Each page changes the open build only, and keeps what was there before in the build's _XmlBackup or _MetaBackup folder. Make a new image after a change.
            """),
        new("Overview", "Overview", """
            The open build at a glance: its icon, names, version, size and boot images, and whether each meta file is there.
            - Check: a picture with the wrong size, a boot sound that is too long, or a file that is still the Cafe SDK's placeholder, which Unity puts in every build (the icon, the boot images, the boot sound and the manual; the boot movie is left alone).
            - Title ID: the build still has Unity's default, 0005000011000000. Every game that keeps it is the same title on the console, so one overwrites the other.
            - Unity project: the project's title ID, group ID or save sizes aren't the build's. The next build gets the project's.
            """),
        new("Make Image", "Make Image", """
            Makes an installable image with the Cafe SDK. Copy its folder to sd:/install/ and install it with a title installer.
            # Download or update
            - Download Image: the whole game.
            - Update Image: the changes since a released build (the Base). Keep the base's Unity-master.wumad after a release.
            # Devkit or retail
            - Devkit: for a CAT-R or CAT-DEV.
            - Retail: for a retail Wii U with signature patches. It needs CafeSDKDeluxe (cdecrypt and cnuspacker) and the Wii U common key, entered on the Settings page. The retail image goes to RetailBuilds next to the builds.
            In the image lists what else goes in, with notes such as a default title ID or placeholder meta files. The tools' output is in the build's temp/make-image.log.
            """),
        new("Build Settings", "Build Settings", """
            Changes app.xml, meta.xml and cos.xml. Nothing is written before Save. Hover over a field for what it is.
            # Title
            - Title ID: which title it is on the console. Unity's default, 0005000011000000, is the same for every game: give each its own.
            - Group ID: the title ID's unique ID with zeros in front (000500001F6FF000 gives 000F6FF0), as the SDK says to set it. Add-on content (DLC) is only seen by the game of its group ID. Unity puts 00010000.
            - Product code: Nintendo's code for the game, WUP-P-xxxx for a standard game and WUP-N-xxxx for a download-only one. The last letter is the region (E Americas, P Europe, J Japan).
            - Company code: the publisher's four-character code from Nintendo (0001 is Nintendo's).
            # Names and region
            - Long name: the full name, on the Wii U Menu, in the Wara Wara Plaza and in the HOME Menu, cut short where it doesn't fit; up to two lines.
            - Short name: a shorter form of the name, for where there is less room.
            - Region: where the title starts. A console of another region doesn't start it (without patches).
            # The Unity project
            Also in the Unity project (on by default) writes the title ID, group ID and save sizes into ProjectSettings.asset, so the next build has them too. Unity must be closed. When the project's values differ from the build's, the page says so, and Save copies the build's values into the project.
            # Memory and SD card
            - overlay_arena: Unity doesn't use that memory, so the game doesn't get more RAM from it; only your own code can read and write there. Turn the HOME Menu off while you use it: the Wii U clears that memory as soon as the HOME Menu opens.
            - SD card: the file system permission only lets the title open it; reading and writing the SD card from Unity also needs an SD card plug-in in the build's code folder.
            """),
        new("Icon", "Icon", """
            The game's icon on the Wii U Menu, 128×128. Choose or drop a picture, fit it, and press Put in build.
            - Fill and crop, Whole picture or Stretch. Drag to move; the wheel zooms.
            - Save as… writes a TGA or PNG. It can also go in the project's WiiUMeta folder, for new builds.
            The Overview and Make Image say when the build still has the SDK's DUMMY icon.
            """),
        new("Boot Sound", "Boot Sound", """
            The sound while the title starts: at most 20 seconds, 48 kHz stereo, with a loop point.
            - Choose or drop any sound or video file; ffmpeg converts it.
            - In the lower picture, the blue part is what is used. Drag its edges to trim it, drag inside it to move it, and click outside it to move it there.
            - Double-click inside the blue part to put the loop point there, or drag the loop line.
            - Right-click for Play from here, Start here, End here and Loop from here.
            - While it plays, click either picture to jump to that point.
            - Play plays it with the looped part once more. Put in build saves it.
            """),
        new("Boot Logo", "Boot Logo", """
            The logo the Wii U Menu shows at the top of the GamePad while the title starts.
            - It must be an uncompressed TGA of at most 28,604 bytes: 170 × 42 at 32 bits, which this page makes. A larger one gives error 157-9999; an RLE-compressed one crashes the Wii U Menu.
            - It works as the Icon page: choose or drop a picture, drag it, zoom with the wheel, and choose how it fits.
            """),
        new("Boot Movie", "Boot Movie", """
            The movie the Wii U Menu plays at the top of the GamePad while the title starts. The SDK doesn't document its limits; these are the ones known to matter:
            - It must be 256 × 128 and at most 80,696 bytes (the size of the SDK's own movie). A larger file gives error 157-9999; a larger picture size crashes the Wii U Menu.
            - The game only starts when the movie is over, so keep it short. Movies up to 60 seconds work, but longer ones look rougher, as they must fit in the same number of bytes.
            - Choose or drop a video and set the start and length; ffmpeg converts it to fit. Click a movie to play or pause it, or its bar to go there.
            - On a console, an update's meta folder is used when there is one: put it there too.
            """),
        new("Wii U Manual", "Wii U Manual", """
            The e-manual of the HOME Menu, normal or XHTML. Manuals are kept in the Manuals folder (Settings).
            - New…, Import… and Demo ▾ start one. The text is in the middle, the preview on the right.
            - Music (XHTML manuals): plays the manual's background music while you edit, as the console does while it's open.
            - Internet: the preview acts as if it's online, as on the console.
            - Music…: makes the music from any sound file. The pictures work as on the Boot Sound page: drag the edges, double-click for the loop, right-click for more.
            - XHTML manuals need a title ID from 000500001F600000 to 000500001F6FFF00; the app asks when the build's isn't.
            - Put in build makes meta/Manual.bfma.
            """),
        new("Profiling Tools", "Profiling Tools", """
            Connects the Unity Profiler to the console, which writes the messages' IDs in another byte order.
            - Build a Development Build, without Autoconnect Profiler. Only Unity 2017.1.3p3 (Unity for Wii U 4.0.2) works.
            - Press Start, start the title, then connect the Editor's Profiler to 127.0.0.1.
            - Save the files keeps every message; Report reads a recording.
            It goes on while other pages are shown.
            """),
        new("Logging", "Logging", """
            What the console writes to its log, shown as it comes and written to a file for each session (the Logs folder of the app's data folder).
            # USB serial
            For a CAT-R or CAT-DEV with its USB serial cable. When the CAT-R tools are installed (%APPDATA%\catr), their port and speed are used, and their serial service when it runs; otherwise choose the COM port here (57600 baud is usual).
            # Network
            For a console with Aroma: turn on Aroma Base Plugin > Debug > Enables logging and shell access via TCP. The app calls out on UDP 4445 so that the console finds this PC, and the console then connects to TCP 7965; let the app through the Windows firewall.
            # Commands
            The box at the bottom sends a line: a COS shell command over USB, or what the plugin understands over the network.
            Filter, Follow, Save… and Open folder work on what has arrived. It goes on while other pages are shown.
            """),
        new("Settings", "Settings", """
            Where the app keeps its files and the programs it uses.
            - Folders: manuals and profiler recordings are in %APPDATA%\WiiU-Unity-Tools unless another folder is chosen.
            - Programs: the Cafe SDK, ffmpeg and the browser for the preview.
            - Retail images: CafeSDKDeluxe and the Wii U common key (kept encrypted for this Windows user).
            - Look: System, Light or Dark. The app starts again to change it.
            """),
        new("Questions", null, """
            # The game shows up as another game, or replaces one.
            It still has Unity's default title ID. Give it its own on Build Settings and make the image again.
            # My icon or boot sound didn't change.
            Make a new image after Put in build; the old image has the old files. Or Unity put the SDK's placeholder back in a new build: save yours in the project's WiiUMeta folder too.
            # A setting in Unity isn't what the build has.
            Unity writes the project's settings into each new build. Save on Build Settings with Also in the Unity project on.
            # The retail image doesn't install.
            The console needs signature patches. Check that the key was accepted on the Settings page and that the title ID starts with 00050000.
            # Nothing arrives on Logging or Profiling Tools.
            Let the app through the Windows firewall (private networks), and check that the PC and the console are on the same network. Over USB, check the COM port in Device Manager and that no other program has it open.
            # Where is everything?
            Settings > This app has the settings file and the temporary files; the data folder holds Manuals, Profiles and Logs.
            """),
    ];

    private readonly TextBox search = new() { Dock = DockStyle.Top, PlaceholderText = "Search help", AccessibleName = "Search help", Margin = Padding.Empty };
    private readonly ListBox list = new() { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, IntegralHeight = false, BackColor = MainForm.Surface, ForeColor = MainForm.Ink, Font = new Font("Segoe UI", 10), ItemHeight = 26, DrawMode = DrawMode.OwnerDrawFixed };
    private readonly RichTextBox text = new() { Dock = DockStyle.Fill, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = MainForm.Surface, ForeColor = MainForm.Ink, Font = new Font("Segoe UI", 10), DetectUrls = false, ScrollBars = RichTextBoxScrollBars.Vertical };
    private readonly LinkLabel open = new() { AutoSize = true, LinkColor = MainForm.Blue, ActiveLinkColor = MainForm.Blue, LinkBehavior = LinkBehavior.HoverUnderline, Font = new Font("Segoe UI", 9), Margin = new Padding(0, 8, 0, 0) };

    public HelpPage(Action<string> showPage)
    {
        Dock = DockStyle.Fill;
        BackColor = MainForm.Canvas;

        var left = new Panel { Dock = DockStyle.Left, Width = 220, BackColor = MainForm.Surface, Padding = new Padding(10) };
        left.Controls.Add(list);
        left.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 8 });
        left.Controls.Add(search);
        var right = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = MainForm.Surface, Padding = new Padding(22, 16, 22, 16), ColumnCount = 1, RowCount = 2 };
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        right.Controls.Add(text, 0, 0);
        right.Controls.Add(open, 0, 1);
        var gap = new Panel { Dock = DockStyle.Left, Width = 10 };
        Controls.Add(right);
        Controls.Add(gap);
        Controls.Add(left);

        list.DrawItem += DrawTopic;
        list.SelectedIndexChanged += (_, _) => Show(list.SelectedItem as Topic);
        search.TextChanged += (_, _) => Fill();
        open.LinkClicked += (_, _) => { if (list.SelectedItem is Topic { Page: { } page }) showPage(page); };
        Fill();
    }

    /// <summary>The topics that have every word searched for.</summary>
    internal static IEnumerable<Topic> Find(string query)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return Topics.Where(t => words.All(w => t.Title.Contains(w, StringComparison.OrdinalIgnoreCase) || t.Text.Contains(w, StringComparison.OrdinalIgnoreCase)));
    }

    private void Fill()
    {
        var was = list.SelectedItem as Topic;
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var topic in Find(search.Text)) list.Items.Add(topic);
        list.EndUpdate();
        if (list.Items.Count == 0) Show(null);
        else list.SelectedItem = was is not null && list.Items.Contains(was) ? was : list.Items[0];
    }

    private void Show(Topic? topic)
    {
        text.Clear();
        open.Visible = topic?.Page is not null;
        if (topic is null)
        {
            text.SelectionColor = MainForm.Muted;
            text.AppendText("Nothing found. Try fewer or other words.");
            return;
        }
        open.Text = $"Open {topic.Page} →";
        Append(topic.Title, TitleFont, MainForm.Ink, after: 6);
        var words = search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var raw in topic.Text.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("# ")) Append(line[2..], HeadingFont, MainForm.Ink, before: 8, after: 2);
            else if (line.StartsWith("- ")) Append(line[2..], text.Font, MainForm.Ink, bullet: true, after: 3);
            else Append(line, text.Font, MainForm.Ink, after: 4);
        }
        // What was searched for stands out.
        foreach (var word in words)
            for (var at = text.Find(word, 0, RichTextBoxFinds.None); at >= 0 && at < text.TextLength; at = text.Find(word, at + word.Length, RichTextBoxFinds.None))
            {
                text.Select(at, word.Length);
                text.SelectionBackColor = MainForm.BlueSoft;
            }
        text.Select(0, 0);
    }

    private void Append(string line, Font font, Color color, bool bullet = false, int before = 0, int after = 0)
    {
        if (text.TextLength > 0) text.AppendText("\n");
        text.Select(text.TextLength, 0);
        text.SelectionFont = font;
        text.SelectionColor = color;
        text.SelectionBullet = false;
        text.SelectionIndent = bullet ? 10 : 0;
        text.SelectionHangingIndent = bullet ? 13 : 0;
        text.SelectionBackColor = MainForm.Surface;
        // Room above and below, as a line height can't be set.
        if (before > 0) { text.SelectionFont = Spacer(font, before); text.AppendText("\n"); text.SelectionFont = font; }
        text.AppendText(bullet ? "•  " + line : line);
        if (after > 0)
        {
            text.SelectionBullet = false;
            text.AppendText("\n");
            text.Select(text.TextLength, 0);
            text.SelectionFont = Spacer(font, after);
        }
    }

    // The box only copies a font into its text, so these can be shared, rather than a new GDI font for every line shown.
    private static readonly Font TitleFont = new("Segoe UI Semibold", 15, FontStyle.Bold);
    private static readonly Font HeadingFont = new("Segoe UI Semibold", 11, FontStyle.Bold);
    private static readonly Dictionary<(string, int), Font> Spacers = [];

    /// <summary>A small font of the same family, for the room above or below a line.</summary>
    private static Font Spacer(Font like, int size)
    {
        var key = (like.FontFamily.Name, size);
        if (!Spacers.TryGetValue(key, out var spacer)) Spacers[key] = spacer = new Font(like.FontFamily, size);
        return spacer;
    }

    private void DrawTopic(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        var selected = (e.State & DrawItemState.Selected) != 0;
        using (var back = new SolidBrush(selected ? MainForm.BlueSoft : MainForm.Surface)) e.Graphics.FillRectangle(back, e.Bounds);
        var topic = (Topic)list.Items[e.Index];
        var bounds = e.Bounds with { X = e.Bounds.X + 8, Width = e.Bounds.Width - 8 };
        TextRenderer.DrawText(e.Graphics, topic.Title, list.Font, bounds, selected ? MainForm.Blue : MainForm.Ink, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
    }
}
