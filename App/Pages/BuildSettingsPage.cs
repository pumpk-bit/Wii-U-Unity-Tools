using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace WiiUUnityTools;

/// <summary>The settings in a build's app.xml, meta.xml and cos.xml. Only what was changed is written, and only on Save.</summary>
internal sealed class BuildSettingsPage : UserControl
{
    private static readonly string[] LanguageNames = ["Japanese", "English", "French", "German", "Italian", "Spanish", "Simplified Chinese", "Korean", "Dutch", "Portuguese", "Russian", "Traditional Chinese"];
    private static readonly string[] Kinds = ["longname", "shortname", "publisher"];
    private static readonly (string Name, string Tag)[] Ratings =
    [
        ("CERO (Japan)", "pc_cero"), ("ESRB (America)", "pc_esrb"), ("USK (Germany)", "pc_usk"), ("PEGI (Europe)", "pc_pegi_gen"), ("PEGI (Portugal)", "pc_pegi_prt"),
        ("PEGI (UK)", "pc_pegi_bbfc"), ("PEGI (Finland)", "pc_pegi_fin"), ("COB (Australia)", "pc_cob"), ("OFLC (New Zealand)", "pc_oflc"), ("GRB (Korea)", "pc_grb"), ("CGSRR (Taiwan)", "pc_cgsrr"),
    ];
    private static readonly string[] Ages = ["0", "3", "4", "6", "7", "8", "10", "12", "13", "15", "16", "17", "18"];
    // Retail games have these two: for an organization of a region they aren't for, and where there is none.
    private const string NoRating = "Not rated", Unused = "Not used";
    private static readonly string[] GamePadUses = ["Not used", "Can be used", "Needed"];

    private readonly UnityGame game;
    private readonly UnityBuild build;
    private readonly Func<bool> canChange;
    private readonly Action changed;
    private readonly ToolTip tips = new() { AutoPopDelay = 20000 };

    private readonly TextBox titleId = Mono(16);
    private readonly TextBox groupId = Mono(8);
    private readonly Label idInfo = Hint();
    private readonly Label groupInfo = Hint();
    private readonly Label sdInfo = Hint();
    private readonly Label overlayInfo = Hint();
    private readonly TextBox productCode = Ui.Field(32);
    private readonly TextBox companyCode = Ui.Field(8);
    private readonly TextBox osVersion = Mono(16);
    private readonly ComboBox language = Box();
    private readonly TextBox longName = new() { Dock = DockStyle.Fill, Multiline = true, Height = 44, AcceptsReturn = true, Margin = new Padding(0, 3, 0, 3), Font = new Font("Segoe UI", 9) };
    private readonly TextBox shortName = Ui.Field();
    private readonly TextBox publisher = Ui.Field();
    private readonly List<(CheckBox Box, uint Bit)> regions = [];
    private readonly TextBox commonSave = Ui.Field(9);      // in MB
    private readonly TextBox accountSave = Ui.Field(9);
    private readonly ComboBox gamePad = Box();
    private readonly CheckBox manual = Check("Has a manual");
    private readonly CheckBox network = Check("Uses the internet");
    private readonly CheckBox accounts = Check("Uses Nintendo Network accounts");
    private readonly CheckBox sdCard = Check("Can use the SD card");
    private readonly CheckBox overlay = Check("Can use the overlay arena");
    private readonly TextBox codeSize = Ui.Field(9);
    private readonly List<(ComboBox Box, string Tag)> ratings = [];
    private readonly CheckBox inProject = new() { Text = "Also in the Unity project, for new builds", AutoSize = true, Checked = true };
    private readonly Label message = new() { AutoSize = false, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, ForeColor = MainForm.Muted, Font = new Font("Segoe UI", 8.5f), UseMnemonic = false };
    private readonly Button save;
    private readonly Button undo;
    private readonly Panel fields = new() { Dock = DockStyle.Fill, AutoScroll = true, BackColor = MainForm.Surface, Padding = new Padding(18, 10, 18, 12), Margin = Padding.Empty };

    private BuildXml? xml;
    private readonly Dictionary<string, string> names = [];     // by tag, as they are typed
    private string shown = "";      // everything as it was read
    private bool filling;
    private bool groupTyped;
    private List<string> projectDiffers = [];

    /// <param name="canChange">False while the build's files are in use.</param>
    /// <param name="changed">The build's files are different now.</param>
    public BuildSettingsPage(UnityGame game, UnityBuild build, Func<bool> canChange, Action changed)
    {
        this.game = game;
        this.build = build;
        this.canChange = canChange;
        this.changed = changed;
        Dock = DockStyle.Fill;
        BackColor = MainForm.Canvas;
        save = MainForm.PrimaryButton("Save", 0, 0, (_, _) => SaveAll());
        // Cleared first, so that Read can still say when the Unity project differs.
        undo = Ui.PlainButton("Undo changes", () => { Say(""); Read(); });
        BuildLayout();
        Read();
    }

    /// <summary>Whether something was changed and not saved.</summary>
    public bool Changed => xml is not null && Snapshot() != shown;

    internal Action<string> Refuse = text => MessageBox.Show(text, "Build Settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    /// <summary>Whether to save what was changed; null stays here.</summary>
    internal Func<string, bool?> AskSave = text => MessageBox.Show(text, "Build Settings", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question) switch { DialogResult.Yes => true, DialogResult.No => false, _ => null };

    /// <summary>Asks what to do with changes that aren't saved. False when the page must stay.</summary>
    public bool CanLeave()
    {
        if (!Changed) return true;
        switch (AskSave($"Save the changed settings of {build.Name}?"))
        {
            case true: return SaveAll();
            case false: Read(); return true;
            default: return false;
        }
    }

    /// <summary>The page is shown again.</summary>
    public void Refreshed()
    {
        language.SelectedIndex = 0;
        inProject.Checked = true;
        fields.AutoScrollPosition = Point.Empty;
        Say("");
        Read();
    }

    // ------------------------------------------------------------ reading

    private void Read()
    {
        filling = true;
        try
        {
            var read = BuildXml.Read(build.Folder);
            titleId.Text = read.TitleId;
            groupId.Text = read.GroupId.ToString("X8", CultureInfo.InvariantCulture);
            productCode.Text = read.ProductCode;
            companyCode.Text = read.CompanyCode;
            osVersion.Text = read.OsVersion;
            names.Clear();
            foreach (var (tag, name) in Kinds.SelectMany(read.Names)) names[tag] = name.ReplaceLineEndings("\n");
            foreach (var (box, bit) in regions) box.Checked = (read.Region & bit) != 0;
            commonSave.Text = Megabytes(read.CommonSaveSize);
            accountSave.Text = Megabytes(read.AccountSaveSize);
            while (gamePad.Items.Count > GamePadUses.Length) gamePad.Items.RemoveAt(GamePadUses.Length);
            if (read.Number("drc_use") is { } use && use >= GamePadUses.Length) gamePad.Items.Add(use.ToString(CultureInfo.InvariantCulture));
            gamePad.Enabled = read.Number("drc_use") is not null;
            gamePad.SelectedIndex = read.Number("drc_use") is { } u ? (int)Math.Min(u, GamePadUses.Length) : -1;
            foreach (var (box, tag) in Switches())
            {
                box.Enabled = read.Number(tag) is not null;
                box.Checked = read.Number(tag) is > 0;
            }
            sdCard.Enabled = read.HasSdCard;
            sdCard.CheckState = read.SdCard switch { true => CheckState.Checked, false => CheckState.Unchecked, _ => CheckState.Indeterminate };
            overlay.Enabled = read.OverlayArena is not null;
            overlay.Checked = read.OverlayArena == true;
            codeSize.Enabled = read.MaxCodeSize is not null;
            codeSize.Text = read.MaxCodeSize is { } size ? Megabytes(size) : "";
            foreach (var (box, tag) in ratings)
            {
                box.Enabled = read.Number(tag) is not null;
                while (box.Items.Count > Ages.Length + 2) box.Items.RemoveAt(Ages.Length + 2);
                box.SelectedIndex = -1;
                if (read.Number(tag) is not { } age) continue;
                // Whatever the file has can stay.
                if (!box.Items.Contains(ShowAge(age))) box.Items.Add(ShowAge(age));
                box.SelectedItem = ShowAge(age);
            }
            xml = read;
            groupTyped = false;
            ShowNames();
            shown = Snapshot();
            projectDiffers = TitleId.Differences(game.Folder, read);
            if (projectDiffers.Count > 0) Say($"The Unity project has another {string.Join(", ", projectDiffers)}: Unity's next build would get that. Save puts these settings in the project too.", warn: true);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            xml = null;
            Say(e.Message, warn: true);
        }
        finally { filling = false; }
        fields.Enabled = xml is not null;
        Edited();
    }

    private IEnumerable<(CheckBox Box, string Tag)> Switches() => [(manual, "e_manual"), (network, "network_use"), (accounts, "online_account_use")];

    private string Snapshot() => string.Join('\u0001', new[] { titleId, groupId, productCode, companyCode, osVersion, commonSave, accountSave, codeSize }.Select(b => b.Text.Trim())
        .Concat(names.OrderBy(n => n.Key, StringComparer.Ordinal).Select(n => n.Value))
        .Concat(regions.Select(r => r.Box).Concat([manual, network, accounts, sdCard, overlay]).Select(b => b.CheckState.ToString()))
        .Concat(ratings.Select(r => r.Box.SelectedItem as string ?? "")).Append(gamePad.SelectedIndex.ToString(CultureInfo.InvariantCulture)));

    private IEnumerable<string> TagsOf(string kind) => language.SelectedIndex <= 0 ? BuildXml.Languages.Select(l => $"{kind}_{l}").Where(names.ContainsKey)
        : new[] { $"{kind}_{BuildXml.Languages[language.SelectedIndex - 1]}" }.Where(names.ContainsKey);

    private void ShowNames()
    {
        var before = filling;
        filling = true;
        foreach (var (box, kind) in NameBoxes())
        {
            var values = TagsOf(kind).Select(t => names[t]).Distinct().ToArray();
            box.Enabled = values.Length > 0;
            box.Text = values.Length == 1 ? values[0].ReplaceLineEndings() : "";
            box.PlaceholderText = values.Length > 1 ? "Differs by language" : "";
        }
        filling = before;
    }

    private IEnumerable<(TextBox Box, string Kind)> NameBoxes() => [(longName, "longname"), (shortName, "shortname"), (publisher, "publisher")];

    private void NameTyped(TextBox box, string kind)
    {
        if (filling) return;
        foreach (var tag in TagsOf(kind).ToArray()) names[tag] = box.Text.ReplaceLineEndings("\n");
        Edited();
    }

    private void IdTyped()
    {
        if (filling) return;
        // A title's group is its unique ID, as retail titles have it; the build's own ID keeps the build's group.
        var id = titleId.Text.Trim();
        if (!groupTyped && xml is not null && TitleId.IsId(id))
        {
            filling = true;
            groupId.Text = (id.Equals(xml.TitleId, StringComparison.OrdinalIgnoreCase) ? xml.GroupId : TitleId.Unique(id)).ToString("X8", CultureInfo.InvariantCulture);
            filling = false;
        }
        Edited();
    }

    private void Edited()
    {
        if (filling) return;
        var id = titleId.Text.Trim();
        var group = groupId.Text.Trim();
        idInfo.Text = !TitleId.IsId(id) ? "16 hex digits" : TitleId.OpensXhtml(id) ? "Manual: XHTML, opens in the browser" : "Manual: normal, opens in the e-Manual app";
        idInfo.ForeColor = MainForm.Muted;
        if (TitleId.KnownRetailTitles.TryGetValue(id, out var retail)) (idInfo.Text, idInfo.ForeColor) = ($"Taken: {retail}", Ui.Warning);
        if (TitleId.IsUnityDefault(id)) (idInfo.Text, idInfo.ForeColor) = ("Unity's default: other games have it too. Change it.", Ui.Warning);
        tips.SetToolTip(idInfo, TitleId.IsUnityDefault(id) ? TitleId.DefaultWarning : idInfo.Text);
        groupInfo.Text = TitleId.IsId(id) && !group.Equals(TitleId.Unique(id).ToString("X8", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            ? $"The title ID's own is {TitleId.Unique(id):X8}" : "";
        undo.Enabled = Changed;
        save.Enabled = Changed || inProject.Checked && projectDiffers.Count > 0;
        ShowSdPlugin();
        if (Changed) Say("Not saved yet.");
        else if (message.Text == "Not saved yet.") Say("");
    }

    // ------------------------------------------------------------ saving

    /// <summary>What was changed, or what is wrong with it. What wasn't stays as the files have it.</summary>
    private (TitleOptions Options, List<string> Problems) Typed()
    {
        var now = xml!;
        var problems = new List<string>();

        string? Text(TextBox box, string was, string pattern, string problem)
        {
            var text = box.Text.Trim();
            if (text.Equals(was, StringComparison.Ordinal)) return null;
            if (!Regex.IsMatch(text, pattern)) problems.Add(problem);
            return text;
        }
        string? Hex(TextBox box, string was, string pattern, string problem)
        {
            var text = box.Text.Trim().ToUpperInvariant();
            if (text == was.ToUpperInvariant()) return null;
            if (!Regex.IsMatch(text, pattern)) problems.Add(problem);
            return text;
        }
        // What the file has stays exact while the box shows it; a typed size is whole KB.
        ulong? Size(TextBox box, ulong was, ulong most, string problem)
        {
            if (box.Text.Trim() == Megabytes(was)) return null;
            if (Ui.ParseNumber(box) is { } megabytes && megabytes * (1 << 20) <= most)
            {
                var size = (ulong)Math.Round(megabytes * 1024) * 1024;
                return size == was ? null : size;
            }
            problems.Add(problem);
            return null;
        }

        var id = Hex(titleId, now.TitleId, "^0005000[02][0-9A-F]{8}$", "The title ID must be 16 hex digits that start with 00050000 (a game) or 00050002 (a demo).");
        var group = Hex(groupId, now.GroupId.ToString("X8", CultureInfo.InvariantCulture), "^[0-9A-F]{8}$", "The group ID must be 8 hex digits.");
        var os = Hex(osVersion, now.OsVersion, "^00050010[0-9A-F]{8}$", "The OS version must be 16 hex digits that start with 00050010.");
        var product = Text(productCode, now.ProductCode, "^WUP-[A-Z]-[A-Z0-9]{4}$", "The product code must look like WUP-P-ABCD.");
        var company = Text(companyCode, now.CompanyCode, "^[A-Z0-9]{4}$", "The company code must be 4 capital letters or digits.");

        var newNames = new Dictionary<string, string>();
        foreach (var kind in Kinds)
        {
            var what = kind switch { "longname" => "long name", "shortname" => "short name", _ => "publisher" };
            var wrong = new List<string>();
            foreach (var (tag, was) in now.Names(kind))
            {
                if (names[tag] == was.ReplaceLineEndings("\n")) continue;
                var name = newNames[tag] = names[tag].Trim();
                var which = LanguageNames[Array.IndexOf(BuildXml.Languages, tag[(kind.Length + 1)..])];
                if (name == "") wrong.Add($"The {what} is empty ({which}).");
                else if (Encoding.UTF8.GetByteCount(name) > now.NameLimit(kind)) wrong.Add($"The {what} is too long ({which}).");
                else if (name.Any(c => char.IsControl(c) && c != '\n' || char.IsSurrogate(c))) wrong.Add($"The {what} has a character that can't be used ({which}).");
            }
            // All of them, when it was typed for all.
            if (wrong.Count > 0) problems.Add(wrong.Count == 1 ? wrong[0] : wrong[0][..(wrong[0].LastIndexOf('(') - 1)] + ".");
        }

        var known = BuildXml.Regions.Aggregate(0u, (all, r) => all | r.Bit);
        var region = now.Region & ~known | regions.Where(r => r.Box.Checked).Aggregate(0u, (all, r) => all | r.Bit);
        if (region == 0) problems.Add("Choose at least one region.");

        var numbers = new Dictionary<string, uint>();
        if (gamePad.SelectedIndex >= 0 && gamePad.SelectedIndex < GamePadUses.Length && now.Number("drc_use") != gamePad.SelectedIndex) numbers["drc_use"] = (uint)gamePad.SelectedIndex;
        foreach (var (box, tag) in Switches())
            if (now.Number(tag) is { } number && number > 0 != box.Checked) numbers[tag] = box.Checked ? 1u : 0;
        foreach (var (box, tag) in ratings)
        {
            if (now.Number(tag) is { } was && box.SelectedItem is string chosen && chosen != ShowAge(was)) numbers[tag] = ReadAge(chosen);
        }

        var common = Size(commonSave, now.CommonSaveSize, MostSave, $"The common save size must be a number of MB, at most {MostSave >> 20}.");
        var account = Size(accountSave, now.AccountSaveSize, MostSave, $"The save size for each user must be a number of MB, at most {MostSave >> 20}.");
        var code = now.MaxCodeSize is { } was2 ? Size(codeSize, was2, BuildXml.MostCode, $"The memory for code must be a number of MB, at most {BuildXml.MostCode >> 20}.") : null;
        if (code == 0) problems.Add("The memory for code can't be 0.");

        return (new TitleOptions
        {
            TitleId = id, GroupId = problems.Count == 0 && group is not null ? Convert.ToUInt32(group, 16) : id is null ? null : problems.Count == 0 ? now.GroupId : null,
            OsVersion = os, ProductCode = product, CompanyCode = company, Names = newNames, Numbers = numbers, Region = region == now.Region ? null : region,
            CommonSaveSize = common, AccountSaveSize = account, MaxCodeSize = (uint?)code,
            SdCard = sdCard.CheckState == CheckState.Indeterminate || sdCard.Checked == now.SdCard || !now.HasSdCard ? null : sdCard.Checked,
            OverlayArena = now.OverlayArena is null || overlay.Checked == now.OverlayArena ? null : overlay.Checked,
        }, problems);
    }

    /// <summary>False when something is wrong, which was said then.</summary>
    internal bool SaveAll()
    {
        if (xml is null) return false;
        if (!canChange())
        {
            Refuse("An image is being made. Wait until it is done, or stop it first.");
            return false;
        }
        var (options, problems) = Typed();
        if (problems.Count == 0 && inProject.Checked && TitleId.IsOpenInUnity(game.Folder)) problems.Add("Unity has the project open and would write the old settings back. Close it first, or don't change the project.");
        if (problems.Count > 0)
        {
            Refuse(string.Join("\n\n", problems));
            return false;
        }
        try
        {
            // From the files as they are now: something else can have changed them.
            var fresh = BuildXml.Read(build.Folder);
            fresh.Set(options);
            var changes = fresh.Changes.ToArray();
            var project = false;
            if (inProject.Checked)
            {
                // The project first: it's what can be refused.
                TitleId.SetProject(game.Folder, fresh.TitleId, BuildFiles.NewBackup(build.Folder, BuildXml.XmlBackupFolder), fresh.GroupId, (fresh.CommonSaveSize / 1024, fresh.AccountSaveSize / 1024));
                project = true;
            }
            var backup = fresh.Save();
            Read();
            if (backup is not null) changed();
            Say(changes.Length == 0 ? project ? "The project is changed; the build has these settings already." : "The build has these settings already."
                : $"Saved ({(changes.Length == 1 ? "1 change" : $"{changes.Length} changes")}). Make a new image to use them. The files before are in {Path.GetRelativePath(build.Folder, backup!)}.");
            tips.SetToolTip(message, string.Join('\n', changes.Take(30)));
            return true;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Refuse(e.Message);
            return false;
        }
    }

    private const ulong MostSave = 1ul << 30;

    /// <summary>A size as the boxes show it: in MB, with at most three decimals.</summary>
    private static string Megabytes(ulong bytes) => (bytes / (double)(1 << 20)).ToString("0.###", CultureInfo.CurrentCulture);

    private IEnumerable<(TextBox Box, ulong Most)> SizeBoxes() => [(commonSave, MostSave), (accountSave, MostSave), (codeSize, BuildXml.MostCode)];

    /// <summary>A size above the most becomes the most.</summary>
    private static void Cap(TextBox box, ulong most)
    {
        if (Ui.ParseNumber(box) is { } megabytes && megabytes * (1 << 20) > most) box.Text = Megabytes(most);
    }

    private static string ShowAge(uint value) => value switch { 128 => NoRating, 192 => Unused, _ => value.ToString(CultureInfo.InvariantCulture) };

    private static uint ReadAge(string text) => text switch { NoRating => 128, Unused => 192, _ => uint.Parse(text, CultureInfo.InvariantCulture) };

    private void Say(string text, bool warn = false)
    {
        message.Text = text;
        message.ForeColor = warn ? Ui.Warning : MainForm.Muted;
        tips.SetToolTip(message, text);
    }

    // ------------------------------------------------------------ the layout

    private void BuildLayout()
    {
        language.Items.Add("All languages");
        language.Items.AddRange(LanguageNames);
        language.SelectedIndex = 0;
        gamePad.Items.AddRange(GamePadUses);

        foreach (var (name, bit) in BuildXml.Regions) regions.Add((Check(name), bit));
        foreach (var (_, tag) in Ratings)
        {
            var box = Box();
            box.Items.AddRange([NoRating, Unused, .. Ages]);
            ratings.Add((box, tag));
        }

        var sheet = new FieldSheet();
        sheet.SuspendLayout();
        sheet.Section(0, "Title");
        sheet.Field(0, "Title ID", titleId);
        sheet.Field(0, "", idInfo);
        sheet.Field(0, "Group ID", groupId);
        sheet.Field(0, "", groupInfo);
        sheet.Field(0, "Product code", productCode);
        sheet.Field(0, "Company code", companyCode);
        sheet.Field(0, "OS version", osVersion);
        sheet.Section(0, "Save data");
        sheet.Field(0, "Common (MB)", commonSave);
        sheet.Field(0, "Each user (MB)", accountSave);
        sheet.Section(0, "Console");
        sheet.Field(0, "GamePad", gamePad);
        foreach (var box in new[] { manual, network, accounts }) sheet.Field(0, "", box);

        sheet.Section(1, "Names");
        sheet.Field(1, "Language", language);
        sheet.Field(1, "Long name", longName);
        sheet.Field(1, "Short name", shortName);
        sheet.Field(1, "Publisher", publisher);
        sheet.Section(1, "Region");
        sheet.Choices(1, regions.Select(r => r.Box));
        sheet.Section(1, "Memory and SD card");
        sheet.Field(1, "Code (MB)", codeSize);
        sheet.Field(1, "", sdCard);
        sheet.Field(1, "", sdInfo);
        sheet.Field(1, "", overlay);
        sheet.Field(1, "", overlayInfo);

        sheet.Grid("Age ratings", Ratings.Zip(ratings, (r, box) => (r.Name, (Control)box.Box)));
        sheet.ResumeLayout(false);
        fields.Controls.Add(sheet);

        tips.SetToolTip(titleId, "The game's ID on the console. Two games with the same ID replace each other; another ID makes it another game, with its own save data.\n"
            + "16 hex digits: 00050000 for a game (00050002 for a demo), then 1, the five-digit unique ID, and 00.\n"
            + "Pick a unique ID that no other game uses. The SDK keeps F7C00 to F7FFF for testing.\n(title_id in app.xml and meta.xml)");
        tips.SetToolTip(groupId, "The title ID's unique ID (its five middle digits) with zeros in front, as the SDK says to set it: 000F7C01 for 000500001F7C0100.\n"
            + "Add-on content (DLC) is only seen by the game of its group ID. A new title ID typed here gets its own group ID too.\n"
            + "Unity puts 00010000 for every game.\n(group_id in app.xml)");
        tips.SetToolTip(productCode, "Nintendo's code for the game, such as WUP-P-ABCE: WUP, the kind (P a standard game, N download-only, T an eShop demo),\n"
            + "then four letters or digits, the last of them the region: E America, P Europe, J Japan, A all.\n"
            + "Your own game can have any code of this form; WUP-P-ABCD is the placeholder many have.\n(product_code in meta.xml)");
        tips.SetToolTip(companyCode, "The publisher's code from Nintendo: four capital letters or digits. 0001 is Nintendo's.\n"
            + "Your own game can have any code of this form; ZZZZ is the placeholder many have.\n(company_code in meta.xml)");
        tips.SetToolTip(osVersion, "The system software (Cafe OS) the game needs, as its title ID: 00050010 then 8 hex digits.\n"
            + "The SDK sets it for itself; leave it as it is. With a wrong one the game may not start.\n(os_version in app.xml)");
        tips.SetToolTip(commonSave, $"The most save data the game can keep for all users together, in MB, such as 4 or 0.5. At most {MostSave >> 20}.\n"
            + "The console keeps the old data until the game finishes saving, so leave room for both: too little and saving fails.\n(common_save_size in meta.xml)");
        tips.SetToolTip(accountSave, $"The most save data the game can keep for each user, in MB, such as 2 or 0.5. At most {MostSave >> 20}.\n"
            + "The console keeps the old data until the game finishes saving, so leave room for both: too little and saving fails.\n(account_save_size in meta.xml)");
        tips.SetToolTip(gamePad, "Whether the game needs the Wii U GamePad, can use it, or doesn't use it.\n(drc_use in meta.xml)");
        tips.SetToolTip(manual, "Whether the HOME Menu offers the game's e-manual. Make the manual itself on the Wii U Manual page.\n(e_manual in meta.xml)");
        tips.SetToolTip(network, "Whether the game goes online. Online games have it.\n(network_use in meta.xml)");
        tips.SetToolTip(accounts, "Whether the game uses the users' Nintendo Network IDs. Online games have it.\n(online_account_use in meta.xml)");
        tips.SetToolTip(language, "Whose names to show and change: one language, or all of them at once.\nThe console shows the names of its own language.");
        tips.SetToolTip(longName, "The game's full name, on the Wii U Menu, in the Wara Wara Plaza and in the HOME Menu, cut short with … where it doesn't fit.\n"
            + "Enter starts a second line.\n(longname in meta.xml)");
        tips.SetToolTip(shortName, "A shorter form of the name, for where there is less room. Where exactly the console shows it isn't documented.\n(shortname in meta.xml)");
        tips.SetToolTip(publisher, "The name of who publishes the game.\n(publisher in meta.xml)");
        foreach (var (box, _) in regions) tips.SetToolTip(box, "The consoles that start the game: a console doesn't start a game of another region. Check all of them for region-free.\n(region in meta.xml)");
        tips.SetToolTip(codeSize, $"The memory kept for the game's program, in MB, at most {BuildXml.MostCode >> 20} (the SDK's default). It is taken from the memory for data.\n"
            + "Too little and the game fails to load; leave it as it is unless the game needs more memory for data.\n(max_codesize in cos.xml)");
        tips.SetToolTip(sdCard, "Whether the game may read and write the SD card: all file system permissions, or the SDK's, which are without the SD card.\n"
            + "Unity can't use the SD card by itself: the game needs a plug-in for it, such as SdCardPlugin.\n(the permissions in cos.xml)");
        tips.SetToolTip(overlay, OverlayText);
        tips.SetToolTip(overlayInfo, OverlayText);
        overlayInfo.Text = "Not for Unity: only your own code can use it. Turn HOME off while it's in use.";
        foreach (var (box, _) in ratings) tips.SetToolTip(box, "The age from which this organization rates the game. The console's parental controls use it to keep the game from younger users.\n"
            + "Retail games have Not rated for organizations of other regions, and Not used where there is none.\n(pc_ values in meta.xml)");
        tips.SetToolTip(save, "Writes what was changed into the build's app.xml, meta.xml and cos.xml; the files before are kept. Make a new image to use them.\nEnter in a field does it too.");
        tips.SetToolTip(undo, "Reads the build's files again, throwing away what wasn't saved");
        tips.SetToolTip(inProject, "Title ID, group ID and save sizes in ProjectSettings.asset, so that the build and Unity agree");
        sheet.ShareTips(tips);
        inProject.CheckedChanged += (_, _) => Edited();

        foreach (var box in new[] { productCode, companyCode, osVersion, commonSave, accountSave, codeSize }) box.TextChanged += (_, _) => Edited();
        foreach (var (box, most) in SizeBoxes())
        {
            // Digits and one decimal point or comma.
            box.KeyPress += (_, e) => e.Handled = !char.IsControl(e.KeyChar) && !char.IsDigit(e.KeyChar) && (e.KeyChar is not ('.' or ',') || box.Text.Remove(box.SelectionStart, box.SelectionLength).IndexOfAny(['.', ',']) >= 0);
            box.Leave += (_, _) => Cap(box, most);
        }
        // Enter saves, instead of the beep of a box that has no use for it.
        foreach (Control box in new Control[] { titleId, groupId, productCode, companyCode, osVersion, shortName, publisher, commonSave, accountSave, codeSize, gamePad }.Concat(ratings.Select(r => r.Box)))
            box.KeyDown += (_, e) =>
            {
                if (e.KeyCode != Keys.Enter || e.Modifiers != Keys.None || box is ComboBox { DroppedDown: true }) return;
                e.SuppressKeyPress = true;
                foreach (var (size, most) in SizeBoxes()) Cap(size, most);
                if (save.Enabled) SaveAll();
            };
        titleId.TextChanged += (_, _) => IdTyped();
        groupId.TextChanged += (_, _) => { if (!filling) groupTyped = true; Edited(); };
        foreach (var (box, kind) in NameBoxes()) box.TextChanged += (_, _) => NameTyped(box, kind);
        language.SelectedIndexChanged += (_, _) => { if (!filling) ShowNames(); };
        gamePad.SelectedIndexChanged += (_, _) => Edited();
        foreach (var box in regions.Select(r => r.Box).Concat([manual, network, accounts, sdCard, overlay])) box.CheckStateChanged += (_, _) => Edited();
        foreach (var (box, _) in ratings) box.SelectedIndexChanged += (_, _) => Edited();
        // The wheel scrolls the page, and doesn't change what is under it.
        foreach (var box in ratings.Select(r => r.Box).Concat([language, gamePad])) box.MouseWheel += (_, e) => { if (!box.DroppedDown) ((HandledMouseEventArgs)e).Handled = true; };

        var ends = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false };
        undo.Anchor = AnchorStyles.Left;
        undo.Margin = new Padding(0, 0, 8, 0);
        save.Margin = Padding.Empty;
        ends.Controls.AddRange([undo, save]);
        var layout = Ui.Table((SizeType.Percent, 100), (SizeType.Absolute, 58));
        layout.Controls.Add(fields, 0, 0);
        layout.Controls.Add(Ui.Bottom(inProject, message, ends), 0, 1);
        Controls.Add(layout);
    }

    private const string OverlayText = "448 MB more memory, which the game must turn on itself.\n"
        + "Unity doesn't use it for anything, so Unity gets no more memory: only your own code can read and write there.\n"
        + "The console clears it without warning when the HOME Menu opens, so turn HOME off while it's in use.\n(overlay_arena in cos.xml)";

    /// <summary>Whether the build has an SD card plug-in.</summary>
    private void ShowSdPlugin()
    {
        string? plugin = null;
        try { plugin = Directory.EnumerateFiles(Path.Combine(build.Folder, "code"), "*.rpl").Select(Path.GetFileName).FirstOrDefault(f => f!.Contains("sd", StringComparison.OrdinalIgnoreCase) && f.Contains("card", StringComparison.OrdinalIgnoreCase)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        (sdInfo.Text, sdInfo.ForeColor) = plugin is not null ? ($"The build has {plugin}.", MainForm.Muted)
            : sdCard.Checked ? ("Needs a plug-in in the game (such as SdCardPlugin): this build has none.", Ui.Warning)
            : ("The game also needs a plug-in for it, such as SdCardPlugin.", MainForm.Muted);
        tips.SetToolTip(sdInfo, sdInfo.Text);
    }

    private static TextBox Mono(int length) => new() { Dock = DockStyle.Fill, MaxLength = length, CharacterCasing = CharacterCasing.Upper, Margin = new Padding(0, 3, 0, 3), Font = new Font("Consolas", 10) };

    private static Label Hint() => new() { AutoSize = false, Height = 17, AutoEllipsis = true, ForeColor = MainForm.Muted, Font = new Font("Segoe UI", 8.5f), Margin = new Padding(0, 0, 0, 3), UseMnemonic = false };

    private static ComboBox Box() => Ui.Quick(new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Font = new Font("Segoe UI", 9) });

    private static CheckBox Check(string text) => new() { Text = text, AutoSize = true, ForeColor = MainForm.Ink, Margin = new Padding(0, 3, 0, 1) };

    protected override void Dispose(bool disposing)
    {
        if (disposing) tips.Dispose();
        base.Dispose(disposing);
    }
}
