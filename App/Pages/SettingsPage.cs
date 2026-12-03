using System.Diagnostics;

namespace WiiUUnityTools;

/// <summary>The app's own settings: where its files are, and the programs it uses.</summary>
internal sealed class SettingsPage : UserControl
{
    private const int CaptionWidth = 130, ToolsWidth = 262;

    private readonly Func<string?> busy;
    private readonly string? gameFolder;
    private readonly ToolTip tips = new() { AutoPopDelay = 20000 };
    private readonly Label message = new() { AutoSize = false, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, ForeColor = MainForm.Muted, Font = new Font("Segoe UI", 8.5f), UseMnemonic = false };
    private readonly List<Item> items = [];
    private CancellationTokenSource? checking;
    private bool copying;

    /// <summary>A row: what it is, where, its buttons and what was found there.</summary>
    private sealed class Item
    {
        public required string Name { get; init; }
        public required TextBox Path { get; init; }
        public required Label Status { get; init; }
        public required Func<string> Current { get; init; }
        public required Func<(string Text, bool Bad)> Check { get; init; }
        public Button? Reset { get; init; }
        public Func<bool>? CanReset { get; init; }
    }

    /// <param name="busy">What uses the files and programs now, so that they can't be changed; null when nothing does.</param>
    /// <param name="gameFolder">The open game, whose CafeSDKDeluxe folder is used unless another is chosen.</param>
    public SettingsPage(Func<string?> busy, string? gameFolder = null)
    {
        this.busy = busy;
        this.gameFolder = gameFolder;
        Dock = DockStyle.Fill;
        BackColor = MainForm.Canvas;
        BuildLayout();
        ShowAll();
    }

    internal Action<string> Refuse = text => MessageBox.Show(text, "Settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    internal Func<string, DialogResult> AskCopy = text => MessageBox.Show(text, "Settings", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
    internal Func<string, string?> ChooseFolder = (string start) =>
    {
        using var dialog = new FolderBrowserDialog { UseDescriptionForTitle = true, Description = "Choose a folder", InitialDirectory = Directory.Exists(start) ? start : AppPaths.DataFolder };
        return dialog.ShowDialog() == DialogResult.OK ? dialog.SelectedPath : null;
    };
    internal Func<string, string, string?> ChooseFile = (filter, start) =>
    {
        using var dialog = new OpenFileDialog { Filter = filter, InitialDirectory = Directory.Exists(start) ? start : "" };
        return dialog.ShowDialog() == DialogResult.OK ? dialog.FileName : null;
    };
    internal Action<string> OpenPath = path => Ui.ShowInExplorer(path);
    /// <summary>Asks for the common key; null when not given.</summary>
    internal Func<string?> AskKey = () =>
    {
        using var form = new KeyForm();
        return form.ShowDialog() == DialogResult.OK ? form.Key : null;
    };
    /// <summary>The first line of ffmpeg -version.</summary>
    internal static Func<string, string?> FfmpegVersion = tool =>
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(tool, "-hide_banner -version") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
            if (process is null) return null;
            var line = process.StandardOutput.ReadLine();
            if (!process.WaitForExit(5000)) process.Kill();
            return line;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return null; }
    };

    // ------------------------------------------------------------ what is shown

    private void ShowAll()
    {
        foreach (var item in items)
        {
            item.Path.Text = item.Current();
            item.Reset?.Enabled = item.CanReset!();
            var (text, bad) = item.Check();
            Show(item, text, bad);
        }
        Ui.Fire(CheckFfmpegAsync(), this);
    }

    private void Show(Item item, string text, bool bad)
    {
        item.Status.Text = text;
        item.Status.ForeColor = bad ? Ui.Warning : MainForm.Muted;
        tips.SetToolTip(item.Status, text);
        tips.SetToolTip(item.Path, item.Path.Text);
    }

    private Item Find(string name) => items.First(i => i.Name == name);

    /// <summary>The version takes a moment, so it comes afterwards.</summary>
    private async Task CheckFfmpegAsync()
    {
        checking?.Cancel();
        var mine = checking = new CancellationTokenSource();
        if (AppPaths.Ffmpeg("ffmpeg") is not { } tool) return;
        var line = await Task.Run(() => FfmpegVersion(tool));
        if (mine.IsCancellationRequested || IsDisposed) return;
        var item = Find("ffmpeg");
        var (text, bad) = item.Check();
        if (!bad && line is not null) Show(item, $"{text} · {line.Replace("ffmpeg version ", "Version ").Split(" Copyright")[0]}", false);
    }

    private static (string, bool) FolderState(string folder, string name, string what, string nothing)
    {
        if (AppPaths.IsNextToApp(folder)) return ($"Next to the program, where updating or replacing the app can delete them. Default copies them to {AppPaths.DataFolder}.", true);
        if ((name == AppPaths.ManualsName ? AppPaths.Now.ManualsFolder : AppPaths.Now.Profiling.Folder) is not { Length: > 0 } && AppPaths.IsOld(folder, name))
            return ($"Where earlier versions kept them. Default copies them to {AppPaths.NewFolder(name)}.", false);
        try
        {
            if (!Directory.Exists(folder)) return ($"Not there yet: it's made when the first {nothing} is saved.", false);
            var count = Directory.EnumerateDirectories(folder).Count();
            return ($"{count} {what}{(count == 1 ? "" : "s")}", false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (e.Message, true); }
    }

    private static (string, bool) SdkState()
    {
        if (AppPaths.CafeSdk is not { } root) return ("Not found. Make Image and normal manuals need it.", true);
        var from = AppPaths.Now.CafeSdk is { Length: > 0 } ? "Chosen" : "From CAFE_ROOT";
        if (!Directory.Exists(root)) return ($"{from}, but the folder isn't there.", true);
        var missing = new List<string>();
        if (!File.Exists(AppPaths.SdkFile(AppPaths.Makecfmaster))) missing.Add("makecfmaster (Make Image)");
        if (!File.Exists(AppPaths.SdkFile([.. AppPaths.SdkMeta, "Manual.bfma"]))) missing.Add("default manual (normal manuals)");
        if (missing.Count > 0) return ($"{from}, but it has no {string.Join(" and no ", missing)}.", true);
        if (root.Contains(' ')) return ($"{from}. Its path has a space in it, which its tools can't handle.", true);
        return ($"{from}. It has makecfmaster and the default manual.", false);
    }

    private static (string, bool) FfmpegState()
    {
        var from = AppPaths.Now.FfmpegFolder is { Length: > 0 } ? "Chosen" : "From PATH";
        var missing = new[] { "ffmpeg", "ffprobe" }.Where(n => AppPaths.Ffmpeg(n) is null).ToArray();
        if (missing.Length == 2) return (AppPaths.Now.FfmpegFolder is { Length: > 0 } ? "ffmpeg.exe isn't in this folder." : "Not found. Pictures, sounds, music and videos need it: winget install Gyan.FFmpeg", true);
        if (missing.Length == 1) return ($"{from}, but {missing[0]}.exe isn't next to the other.", true);
        return (from, false);
    }

    private static (string, bool) BrowserState()
    {
        if (AppPaths.Browser is not { } browser) return (AppPaths.Now.Browser is { Length: > 0 } ? "It isn't there any more." : "Neither Edge nor Chrome was found. The preview of XHTML manuals needs one.", true);
        var from = AppPaths.Now.Browser is { Length: > 0 } ? "Chosen" : "The one Windows knows";
        try
        {
            var info = FileVersionInfo.GetVersionInfo(browser);
            return ($"{from}: {info.ProductName} {info.ProductVersion}".TrimEnd(), false);
        }
        catch (FileNotFoundException) { return ($"{from}, but it isn't there.", true); }
    }

    internal static (string, bool) DeluxeState(string? gameFolder)
    {
        var found = AppPaths.Deluxe(gameFolder);
        if (AppPaths.Now.CafeSdkDeluxe is { Length: > 0 } chosen)
            return found is null ? ($"Chosen, but it has no {string.Join(" or no ", RetailPacker.Tools.Where(t => !File.Exists(Path.Combine(chosen, t))))}.", true) : ("Chosen. It has cdecrypt and cnuspacker.", false);
        if (found is not null) return ("The game's own. Retail images use its cdecrypt and cnuspacker.", false);
        return ($"Not found{(gameFolder is null ? "" : $" in the game's {RetailPacker.DeluxeName} folder")}. Retail images need its cdecrypt.exe and cnuspacker.exe.", true);
    }

    private static string Shown(string? path, string none) => path ?? none;

    // ------------------------------------------------------------ changing

    private bool Free()
    {
        if (copying) return false;
        if (busy() is not { } what) return true;
        Refuse($"{what}, so this can't be changed now.");
        return false;
    }

    private void Change(Action<AppSettings> change)
    {
        var settings = AppSettings.Load();
        change(settings);
        if (!settings.Save()) Refuse($"The settings can't be saved in {AppSettings.FilePath}.");
        ShowAll();
    }

    /// <summary>Another folder for manuals or recordings, with what was in the one before if wanted.</summary>
    internal async Task MoveFolderAsync(string name, string to, Action<AppSettings, string?> set, string? chosen)
    {
        var from = name == AppPaths.ManualsName ? AppPaths.Manuals : AppPaths.Recordings;
        if (string.Equals(Path.GetFullPath(from).TrimEnd('\\'), Path.GetFullPath(to).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            Change(s => set(s, chosen));
            return;
        }
        if (Path.GetFullPath(to).TrimEnd('\\').StartsWith(Path.GetFullPath(from).TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase))
        {
            Refuse($"{to} is inside the current folder,\n{from}.\nChoose a folder outside it.");
            return;
        }
        if (AppPaths.Unusable(to) is { } why)
        {
            Refuse($"Nothing can be saved in {to}: {why}");
            return;
        }
        var what = name == AppPaths.ManualsName ? "manuals" : "recordings";
        string[] there;
        try { there = Directory.Exists(from) ? [.. Directory.EnumerateDirectories(from)] : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { there = []; }
        if (there.Length > 0)
        {
            var answer = AskCopy($"Copy the {there.Length} {what} of\n{from}\nto\n{to}?\n\nThey stay where they are too. Those with a name that is there already are left out.");
            if (answer == DialogResult.Cancel) return;
            if (answer == DialogResult.Yes)
            {
                copying = true;
                UseWaitCursor = true;
                Say($"Copying the {what}…");
                try
                {
                    var (copied, skipped) = await Task.Run(() => CopyFolders(there, to));
                    Say($"Copied {copied} {what} to {to}." + (skipped.Count > 0 ? $" Left out, as they're there already: {string.Join(", ", skipped)}" : ""));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Refuse($"The {what} couldn't all be copied, so the folder stays as it was: {e.Message}");
                    return;
                }
                finally
                {
                    copying = false;
                    if (!IsDisposed) UseWaitCursor = false;
                }
                if (IsDisposed) return;
            }
        }
        Change(s => set(s, chosen));
    }

    internal static (int Copied, List<string> Skipped) CopyFolders(IEnumerable<string> folders, string to)
    {
        var (copied, skipped) = (0, new List<string>());
        foreach (var folder in folders)
        {
            var target = Path.Combine(to, Path.GetFileName(folder));
            if (Directory.Exists(target) || File.Exists(target))
            {
                skipped.Add(Path.GetFileName(folder));
                continue;
            }
            // In a folder of its own first, so that a half one isn't left under its name.
            var part = target + ".copying";
            if (Directory.Exists(part)) Directory.Delete(part, recursive: true);
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                var into = Path.Combine(part, Path.GetRelativePath(folder, file));
                Directory.CreateDirectory(Path.GetDirectoryName(into)!);
                File.Copy(file, into);
            }
            Directory.CreateDirectory(part);
            Directory.Move(part, target);
            copied++;
        }
        return (copied, skipped);
    }

    private void ChooseDataFolder(string name, Action<AppSettings, string?> set)
    {
        if (!Free()) return;
        var current = name == AppPaths.ManualsName ? AppPaths.Manuals : AppPaths.Recordings;
        if (ChooseFolder(current) is not { } chosen) return;
        // The default one is remembered as such, so that it follows the user's app data.
        var isDefault = string.Equals(chosen.TrimEnd('\\'), AppPaths.NewFolder(name), StringComparison.OrdinalIgnoreCase);
        Ui.Fire(MoveFolderAsync(name, chosen, set, isDefault ? null : chosen), this);
    }

    private void DefaultDataFolder(string name, Action<AppSettings, string?> set)
    {
        if (!Free()) return;
        Ui.Fire(MoveFolderAsync(name, AppPaths.NewFolder(name), set, null), this);
    }

    private void ChooseSdk()
    {
        if (!Free() || ChooseFolder(AppPaths.CafeSdk ?? "") is not { } chosen) return;
        if (!File.Exists(Path.Combine([chosen, .. AppPaths.Makecfmaster])) && !Directory.Exists(Path.Combine([chosen, .. AppPaths.SdkMeta])))
        {
            Refuse($"This isn't the Cafe SDK's folder: it has no {Path.Combine(AppPaths.Makecfmaster)}.");
            return;
        }
        Change(s => s.CafeSdk = chosen);
    }

    private void ChooseFfmpeg()
    {
        if (!Free() || ChooseFile("ffmpeg|ffmpeg.exe|Programs|*.exe", Path.GetDirectoryName(AppPaths.Ffmpeg("ffmpeg") ?? "") ?? "") is not { } chosen) return;
        if (!Path.GetFileName(chosen).Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(chosen).Equals("ffprobe.exe", StringComparison.OrdinalIgnoreCase))
        {
            Refuse("Choose ffmpeg.exe. ffprobe.exe must be next to it.");
            return;
        }
        Change(s => s.FfmpegFolder = Path.GetDirectoryName(chosen));
    }

    private void ChooseDeluxe()
    {
        if (!Free() || ChooseFolder(AppPaths.Deluxe(gameFolder) ?? gameFolder ?? "") is not { } chosen) return;
        if (!RetailPacker.HasTools(chosen))
        {
            Refuse($"This isn't CafeSDKDeluxe's folder: it has no {string.Join(" and no ", RetailPacker.Tools.Where(t => !File.Exists(Path.Combine(chosen, t))))}.");
            return;
        }
        Change(s => s.CafeSdkDeluxe = chosen);
    }

    private void EnterKey()
    {
        if (!Free() || AskKey() is not { } key) return;
        if (!RetailPacker.IsCommonKey(key))
        {
            Refuse("That isn't the Wii U common key.");
            return;
        }
        Change(s => s.CommonKey = RetailPacker.Protect(key));
        Say("The common key is saved.");
    }

    private void ChooseBrowser()
    {
        if (!Free() || ChooseFile("Edge or Chrome|msedge.exe;chrome.exe|Programs|*.exe", Path.GetDirectoryName(AppPaths.Browser ?? "") ?? "") is not { } chosen) return;
        Change(s => s.Browser = chosen);
    }

    private void Say(string text)
    {
        if (IsDisposed) return;
        message.Text = text;
        tips.SetToolTip(message, text);
    }

    // ------------------------------------------------------------ the layout

    private void BuildLayout()
    {
        var folders = Card("Folders", "The default is the app's own folder, %APPDATA%\\WiiU-Unity-Tools.");
        Add(folders, new Item
        {
            Name = AppPaths.ManualsName, Path = PathBox(), Status = StatusLabel(), Current = () => AppPaths.Manuals,
            Check = () => FolderState(AppPaths.Manuals, AppPaths.ManualsName, "manual", "manual"),
            Reset = Ui.PlainButton("Default", () => DefaultDataFolder(AppPaths.ManualsName, (s, f) => s.ManualsFolder = f)),
            CanReset = () => !string.Equals(AppPaths.Manuals, AppPaths.NewFolder(AppPaths.ManualsName), StringComparison.OrdinalIgnoreCase),
        }, "Manuals", Ui.PlainButton("Change…", () => ChooseDataFolder(AppPaths.ManualsName, (s, f) => s.ManualsFolder = f)), Opener(() => AppPaths.Manuals));
        Add(folders, new Item
        {
            Name = AppPaths.RecordingsName, Path = PathBox(), Status = StatusLabel(), Current = () => AppPaths.Recordings,
            Check = () => FolderState(AppPaths.Recordings, AppPaths.RecordingsName, "recording", "recording"),
            Reset = Ui.PlainButton("Default", () => DefaultDataFolder(AppPaths.RecordingsName, (s, f) => s.Profiling.Folder = f)),
            CanReset = () => !string.Equals(AppPaths.Recordings, AppPaths.NewFolder(AppPaths.RecordingsName), StringComparison.OrdinalIgnoreCase),
        }, "Profiler recordings", Ui.PlainButton("Change…", () => ChooseDataFolder(AppPaths.RecordingsName, (s, f) => s.Profiling.Folder = f)), Opener(() => AppPaths.Recordings));

        var programs = Card("Programs", "Found by themselves, unless one is chosen here.");
        Add(programs, new Item
        {
            Name = "sdk", Path = PathBox(), Status = StatusLabel(), Current = () => Shown(AppPaths.CafeSdk, "—"), Check = SdkState,
            Reset = Ui.PlainButton("Automatic", () => { if (Free()) Change(s => s.CafeSdk = null); }), CanReset = () => AppPaths.Now.CafeSdk is { Length: > 0 },
        }, "Cafe SDK", Ui.PlainButton("Change…", ChooseSdk));
        Add(programs, new Item
        {
            Name = "ffmpeg", Path = PathBox(), Status = StatusLabel(), Current = () => Shown(AppPaths.Ffmpeg("ffmpeg") is { } f ? Path.GetDirectoryName(f) : AppPaths.Now.FfmpegFolder, "—"), Check = FfmpegState,
            Reset = Ui.PlainButton("Automatic", () => { if (Free()) Change(s => s.FfmpegFolder = null); }), CanReset = () => AppPaths.Now.FfmpegFolder is { Length: > 0 },
        }, "ffmpeg", Ui.PlainButton("Change…", ChooseFfmpeg));
        Add(programs, new Item
        {
            Name = "browser", Path = PathBox(), Status = StatusLabel(), Current = () => Shown(AppPaths.Browser ?? AppPaths.Now.Browser, "—"), Check = BrowserState,
            Reset = Ui.PlainButton("Automatic", () => { if (Free()) Change(s => s.Browser = null); }), CanReset = () => AppPaths.Now.Browser is { Length: > 0 },
        }, "Preview browser", Ui.PlainButton("Change…", ChooseBrowser));

        var retail = Card("Retail images", "For a Wii U without the devkit key, made with CafeSDKDeluxe's tools.");
        Add(retail, new Item
        {
            Name = "deluxe", Path = PathBox(), Status = StatusLabel(),
            Current = () => Shown(AppPaths.Deluxe(gameFolder) ?? AppPaths.Now.CafeSdkDeluxe, "—"), Check = () => DeluxeState(gameFolder),
            Reset = Ui.PlainButton("Automatic", () => { if (Free()) Change(s => s.CafeSdkDeluxe = null); }), CanReset = () => AppPaths.Now.CafeSdkDeluxe is { Length: > 0 },
        }, "CafeSDKDeluxe", Ui.PlainButton("Change…", ChooseDeluxe));
        Add(retail, new Item
        {
            Name = "key", Path = PathBox(), Status = StatusLabel(),
            Current = () => AppPaths.CommonKey is null ? "—" : new string('•', 32), Check = () => (AppPaths.CommonKeyState, AppPaths.CommonKey is null),
            Reset = Ui.PlainButton("Remove", () => { if (Free()) Change(s => s.CommonKey = null); }), CanReset = () => AppPaths.Now.CommonKey is { Length: > 0 },
        }, "Common key", Ui.PlainButton("Enter…", EnterKey));

        var app = Card("This app", "");
        AddTheme(app);
        AddRegionWarning(app);
        Add(app, new Item
        {
            Name = "settings", Path = PathBox(), Status = StatusLabel(), Current = () => AppSettings.FilePath,
            Check = () => ("The game, its builds and what is chosen on this page.", false),
        }, "Settings file", Opener(() => Path.GetDirectoryName(AppSettings.FilePath)!));
        Add(app, new Item
        {
            Name = "temp", Path = PathBox(), Status = StatusLabel(), Current = () => TempFolder.RootFolder,
            Check = () => ("What ffmpeg and the preview make. Deleted when it's no longer used.", false),
        }, "Temporary files", Opener(() => TempFolder.RootFolder));

        // The cards scroll in a small window; the message stays below them.
        var cards = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, RowCount = 4, Margin = Padding.Empty };
        cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var card in new[] { folders, programs, retail, app })
        {
            cards.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            cards.Controls.Add(card, 0, cards.Controls.Count);
        }
        var scroller = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
        scroller.Controls.Add(cards);
        message.Dock = DockStyle.Bottom;
        message.Height = 26;
        Controls.Add(scroller);
        Controls.Add(message);
    }

    private static TableLayoutPanel Card(string title, string about)
    {
        var card = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, BackColor = MainForm.Surface, ColumnCount = 3, RowCount = 1, Padding = new Padding(18, 10, 18, 10), Margin = new Padding(0, 0, 0, 10) };
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, CaptionWidth));
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ToolsWidth));
        var info = Ui.Info();
        info.Text = about;
        var head = Ui.Row(title, info);
        head.Margin = new Padding(0, 0, 0, 6);
        card.Controls.Add(head, 0, 0);
        card.SetColumnSpan(head, 3);
        return card;
    }

    private void Add(TableLayoutPanel card, Item item, string caption, params Button[] buttons)
    {
        items.Add(item);
        var row = card.RowCount;
        card.RowCount += 2;
        item.Path.AccessibleName = caption;
        card.Controls.Add(Ui.FieldLabel(caption), 0, row);
        card.Controls.Add(item.Path, 1, row);
        var tools = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(8, 0, 0, 0), Anchor = AnchorStyles.Right };
        foreach (var button in buttons.Concat(item.Reset is { } reset ? [reset] : []))
        {
            button.Margin = new Padding(6, 2, 0, 2);
            tools.Controls.Add(button);
            if (ButtonTip(button.Text, item.Name) is { } tip) tips.SetToolTip(button, tip);
        }
        card.Controls.Add(tools, 2, row);
        card.Controls.Add(item.Status, 1, row + 1);
        card.SetColumnSpan(item.Status, 2);
    }

    private static string? ButtonTip(string button, string item) => (button, item) switch
    {
        ("Change…", AppPaths.ManualsName) => "Choose another folder for the manuals made here. Those in the old folder can be copied to it.",
        ("Change…", AppPaths.RecordingsName) => "Choose another folder for Profiler recordings. Those in the old folder can be copied to it.",
        ("Change…", "sdk") => "Choose the Cafe SDK's own folder, the one cafe.bat is in. Make Image and normal manuals need it; its path can't have spaces.",
        ("Change…", "ffmpeg") => "Choose ffmpeg.exe; ffprobe.exe must be next to it. Pictures, sounds, music and videos need them.",
        ("Change…", "browser") => "Choose msedge.exe or chrome.exe, for the preview of XHTML manuals",
        ("Change…", "deluxe") => "Choose CafeSDKDeluxe's folder, the one with cdecrypt.exe and cnuspacker.exe. Retail images need them.",
        ("Enter…", _) => "Enter the Wii U common key, which retail images need. It is checked, and kept encrypted for your Windows user only.",
        ("Default", _) => "Back to the default folder, in the app's own data folder",
        ("Automatic", _) => "Forgets the chosen one and finds it by itself again",
        ("Remove", _) => "Forgets the saved common key",
        ("Open", _) => "Opens the folder in Explorer",
        _ => null,
    };

    /// <summary>Light, dark or as Windows has it. The colours are chosen when the app starts.</summary>
    private void AddTheme(TableLayoutPanel card)
    {
        var row = card.RowCount;
        card.RowCount += 2;
        var box = Ui.Quick(new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200, Margin = new Padding(0, 4, 0, 2), Font = new Font("Segoe UI", 9), AccessibleName = "Theme" });
        box.Items.AddRange(Theme.Choices);
        box.SelectedItem = Theme.Choices.Contains(AppPaths.Now.Theme) ? AppPaths.Now.Theme : Theme.System;
        var status = StatusLabel();
        var restart = Ui.PlainButton("Restart now", () => Restart());
        void Show()
        {
            var chosen = box.SelectedItem as string ?? Theme.System;
            var dark = chosen == Theme.Dark || chosen == Theme.System && Theme.WindowsIsDark();
            var now = dark == Theme.IsDark;
            status.Text = (chosen == Theme.System ? $"As Windows has it: {(Theme.WindowsIsDark() ? "dark" : "light")}. " : "") + (now ? "" : "Used when the app starts again.");
            restart.Enabled = !now;
        }
        box.SelectedIndexChanged += (_, _) =>
        {
            var chosen = box.SelectedItem as string;
            if (chosen != (AppPaths.Now.Theme ?? Theme.System)) Change(s => s.Theme = chosen == Theme.System ? null : chosen);
            Show();
        };
        tips.SetToolTip(box, "Light, dark, or as Windows has it. The colors change when the app starts again.");
        tips.SetToolTip(restart, "Closes the app and starts it again with the new theme. Anything not saved is asked about first.");
        card.Controls.Add(Ui.FieldLabel("Theme"), 0, row);
        card.Controls.Add(box, 1, row);
        var tools = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(8, 0, 0, 0), Anchor = AnchorStyles.Right };
        restart.Margin = new Padding(6, 2, 0, 2);
        tools.Controls.Add(restart);
        card.Controls.Add(tools, 2, row);
        card.Controls.Add(status, 1, row + 1);
        card.SetColumnSpan(status, 2);
        Show();
    }

    /// <summary>Whether Put in build warns about regions a manual has no language for, which its "Don't show this again" turns off.</summary>
    private void AddRegionWarning(TableLayoutPanel card)
    {
        var row = card.RowCount;
        card.RowCount += 1;
        var box = new CheckBox { Text = "Warn when a manual has no language for a region", AutoSize = true, Margin = new Padding(0, 6, 0, 2), Font = new Font("Segoe UI", 9), ForeColor = MainForm.Ink };
        void Show() => box.Checked = !AppSettings.Load().NoRegionWarning;
        Show();
        box.CheckedChanged += (_, _) => { if (box.Checked == AppSettings.Load().NoRegionWarning) Change(s => s.NoRegionWarning = !box.Checked); };
        // It can be turned off in the manual editor meanwhile.
        VisibleChanged += (_, _) => { if (Visible) Show(); };
        tips.SetToolTip(box, "Put in build warns when the manual has no language for Japan, the Americas or Europe:\na console of that region crashes (XHTML manual) or shows error 150-1021 (normal manual) when it opens it.\nThe warning's \"Don't show this again\" turns this off.");
        card.Controls.Add(Ui.FieldLabel("Manuals"), 0, row);
        card.Controls.Add(box, 1, row);
        card.SetColumnSpan(box, 2);
    }

    /// <summary>Starts the app again, after the main window has asked about anything unsaved.</summary>
    internal Action Restart = () =>
    {
        if (Application.OpenForms.OfType<MainForm>().FirstOrDefault() is { } main)
        {
            main.RestartWhenClosed = true;
            main.Close();
        }
    };

    private Button Opener(Func<string> folder) => Ui.PlainButton("Open", () =>
    {
        var path = folder();
        if (Directory.Exists(path)) OpenPath(path);
        else Say($"{path} isn't there yet.");
    });

    private static TextBox PathBox() => new() { Dock = DockStyle.Fill, ReadOnly = true, BackColor = MainForm.Surface, Margin = new Padding(0, 4, 0, 2), Font = new Font("Segoe UI", 9) };

    private static Label StatusLabel() => new() { AutoSize = false, Dock = DockStyle.Fill, Height = 22, AutoEllipsis = true, ForeColor = MainForm.Muted, Font = new Font("Segoe UI", 8.5f), Margin = new Padding(0, 0, 0, 6), UseMnemonic = false };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            checking?.Cancel();
            tips.Dispose();
        }
        base.Dispose(disposing);
    }
}
