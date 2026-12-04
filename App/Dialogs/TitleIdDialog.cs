using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace WiiUUnityTools;

/// <summary>Asks for a title ID of the range: a new one, or one the user picks. Sets it when it's accepted.</summary>
internal sealed class TitleIdDialog : Form
{
    private readonly UnityGame game;
    private readonly UnityBuild build;
    private readonly Dictionary<string, string> used;
    private readonly RadioButton useProject = new() { AutoSize = true, Visible = false, Margin = new Padding(0, 2, 0, 2) };
    private readonly RadioButton generate = new() { Text = "Generate a new one", AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
    private readonly RadioButton pick = new() { Text = "Pick from the range", AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
    private readonly Label generated = Mono();
    private readonly Button another;
    private readonly TextBox digits = new() { MaxLength = 3, Width = 46, CharacterCasing = CharacterCasing.Upper, Font = new Font("Consolas", 10.5f), AccessibleName = "The three digits that can be chosen", Margin = new Padding(0, 1, 0, 0) };
    private readonly Label pickInfo = new() { AutoSize = true, MaximumSize = new Size(470, 0), Margin = new Padding(20, 2, 0, 0), UseMnemonic = false };
    private readonly CheckBox inProject = new() { Text = "Also in the Unity project, for new builds", AutoSize = true, Checked = true, Margin = new Padding(0, 4, 0, 0) };
    private readonly Label problem = new() { AutoSize = true, MaximumSize = new Size(470, 0), ForeColor = Ui.Warning, Margin = new Padding(0, 6, 0, 0), UseMnemonic = false };
    private readonly Button change;
    private readonly ToolTip tips = new() { AutoPopDelay = 20000 };
    private string newId = "";

    public TitleIdDialog(UnityGame game, UnityBuild build)
    {
        this.game = game;
        this.build = build;
        used = TitleId.Used(game);
        Text = "Title ID";
        Font = new Font("Segoe UI", 9.5f);
        BackColor = MainForm.Surface;
        ForeColor = MainForm.Ink;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        Icon = AppLogo.Icon;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        another = Ui.PlainButton("Another", Another);
        change = MainForm.PrimaryButton("Change title ID", 0, 0, (_, _) => Change());
        change.Margin = new Padding(8, 0, 0, 0);
        var cancel = Ui.PlainButton("Not now", () => DialogResult = DialogResult.Cancel);
        cancel.Margin = new Padding(0, 2, 0, 0);
        CancelButton = cancel;

        var all = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(20, 16, 20, 16) };
        all.Controls.Add(new Label { Text = "The console opens an XHTML manual only for title IDs from 000500001F600000 to 000500001F6FFF00. For all others it shows error 150-1021 instead.", AutoSize = true, MaximumSize = new Size(490, 0), Margin = new Padding(0, 0, 0, 10) });

        var now = new TableLayoutPanel { AutoSize = true, ColumnCount = 3, Margin = new Padding(0, 0, 0, 8) };
        void Now(string where, string? id)
        {
            var good = id is not null && TitleId.OpensXhtml(id);
            now.Controls.Add(new Label { Text = where, AutoSize = true, ForeColor = MainForm.Muted, Margin = new Padding(0, 2, 12, 0) });
            now.Controls.Add(Mono(id ?? "can't be read"));
            now.Controls.Add(new Label { Text = good ? "in the range" : "not in the range", AutoSize = true, ForeColor = good ? MainForm.Muted : Ui.Warning, Margin = new Padding(10, 2, 0, 0) });
        }
        var project = TitleId.Project(game.Folder);
        Now("Unity project", project);
        Now("code/app.xml", Read("code", "app.xml"));
        Now("meta/meta.xml", Read("meta", "meta.xml"));
        all.Controls.Add(now);

        if (project is not null && TitleId.OpensXhtml(project))
        {
            useProject.Text = $"Use the Unity project's:  {project}";
            useProject.Tag = project;
            useProject.Visible = useProject.Checked = true;
        }
        else generate.Checked = true;
        all.Controls.Add(useProject);
        all.Controls.Add(Line(generate, generated, another));
        all.Controls.Add(Line(pick, Mono("000500001F6"), digits, Mono("00")));
        all.Controls.Add(pickInfo);
        all.Controls.Add(inProject);
        all.Controls.Add(new Label { Text = "A new ID makes it another title: it's installed beside the old one and has its own save data, and updates of the old one aren't for it.", AutoSize = true, MaximumSize = new Size(490, 0), ForeColor = MainForm.Muted, Margin = new Padding(0, 8, 0, 0) });
        all.Controls.Add(problem);
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, Margin = new Padding(0, 14, 0, 0) };
        buttons.Controls.AddRange([cancel, change]);
        all.Controls.Add(buttons);
        Controls.Add(all);

        Another();
        // The project's own, if it's one of them; otherwise one that is free.
        digits.Text = (TitleId.Unique(project is not null && TitleId.OpensXhtml(project) && Convert.ToUInt64(project, 16) >> 20 == 0x5000_01F6 ? project : generated.Text) & 0xFFF).ToString("X3", CultureInfo.InvariantCulture);
        foreach (var choice in new[] { useProject, generate, pick }) choice.CheckedChanged += (_, _) => Show(choice);
        digits.TextChanged += (_, _) => { pick.Checked = true; Check(); };
        digits.Enter += (_, _) => pick.Checked = true;
        inProject.CheckedChanged += (_, _) => Check();
        tips.SetToolTip(generate, "A title ID of the XHTML range that no game in this folder and no known retail game has");
        tips.SetToolTip(another, "Generates another free one");
        tips.SetToolTip(pick, "Choose the three digits yourself. Another game with the same ID would replace this one on the console.");
        tips.SetToolTip(digits, "Three hex digits, 0 to 9 and A to F");
        tips.SetToolTip(inProject, "Also writes the ID into the Unity project's ProjectSettings.asset, so that Unity's next builds have it too");
        tips.SetToolTip(change, "Writes the new title ID into the build's app.xml and meta.xml; the files before are kept");
        Check();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) tips.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>The new title ID.</summary>
    public string NewId => newId;

    private string? Read(params string[] path)
    {
        try { return Regex.Match(File.ReadAllText(Path.Combine([build.Folder, .. path])), TitleId.InXml) is { Success: true } m ? m.Groups[1].Value.ToUpperInvariant() : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    // Each is in a panel of its own, so they don't know of each other.
    private void Show(RadioButton chosen)
    {
        if (!chosen.Checked) return;
        foreach (var other in new[] { useProject, generate, pick }) if (other != chosen) other.Checked = false;
        Check();
    }

    private void Another()
    {
        generated.Text = TitleId.Generate(used);
        generate.Checked = true;
        Check();
    }

    private void Check()
    {
        var typed = digits.Text.Length == 3 && digits.Text.All(char.IsAsciiHexDigit);
        newId = useProject.Checked ? (string)useProject.Tag! : generate.Checked ? generated.Text : typed ? $"000500001F6{digits.Text}00" : "";
        var other = newId != "" && used.TryGetValue(newId, out var who) ? who : null;
        pickInfo.Text = !pick.Checked ? "" : newId == "" ? "Enter three digits: 0 to 9 and A to F." : other is null ? "No game in this folder has it, and no known retail game." : $"{other} has it.";
        pickInfo.ForeColor = pick.Checked && (newId == "" || other is not null) ? Ui.Warning : MainForm.Muted;
        var open = inProject.Checked && TitleId.IsOpenInUnity(game.Folder);
        problem.Text = open ? "Unity has this project open and would write the old ID back. Close it first, or don't change the project." : "";
        change.Enabled = newId != "" && !open;
    }

    private void Change()
    {
        Check();
        if (!change.Enabled) return;
        try
        {
            Set(game, build, newId, inProject.Checked);
            DialogResult = DialogResult.OK;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { problem.Text = e.Message; }
    }

    /// <summary>Writes the ID into the build's two XML files, and into the Unity project when asked to. The files before are kept.</summary>
    internal static void Set(UnityGame game, UnityBuild build, string id, bool project)
    {
        var xml = BuildXml.Read(build.Folder);
        // The project first: it's what can be refused.
        if (project && TitleId.Project(game.Folder) != id) TitleId.SetProject(game.Folder, id, BuildFiles.NewBackup(build.Folder, BuildXml.XmlBackupFolder));
        xml.Set(new TitleOptions { TitleId = id });
        xml.Save();
    }

    private static Label Mono(string text = "") => new() { Text = text, AutoSize = true, Font = new Font("Consolas", 10.5f), Margin = new Padding(0, 3, 0, 0), UseMnemonic = false };

    private static FlowLayoutPanel Line(params Control[] controls)
    {
        var line = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        controls[0].MinimumSize = new Size(170, 0);
        line.Controls.AddRange(controls);
        return line;
    }
}
