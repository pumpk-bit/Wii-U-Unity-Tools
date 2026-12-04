namespace WiiUUnityTools;

/// <summary>
/// Shown the first time the app starts: the Cafe SDK, CafeSDKDeluxe and the common key. All can be left for later, and
/// changed on the Settings page.
/// </summary>
internal sealed class SetupForm : Form
{
    private readonly TextBox sdk = PathBox(), deluxe = PathBox();
    private readonly Label sdkState = State(), deluxeState = State();
    private readonly KeyBox key = new();
    private readonly ToolTip tips = new() { AutoPopDelay = 20000 };
    private string? sdkChosen, deluxeChosen;

    public SetupForm()
    {
        Text = "Welcome to WiiU-Unity-Tools";
        StartPosition = FormStartPosition.CenterScreen;
        Icon = AppLogo.Icon;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        BackColor = MainForm.Canvas;
        Font = new Font("Segoe UI", 9.5f);
        ClientSize = new Size(760, 420);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(28, 22, 28, 18) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(new Label { Text = "Before you start", AutoSize = true, Font = new Font("Segoe UI Semibold", 19, FontStyle.Bold), ForeColor = MainForm.Ink, Margin = Padding.Empty }, 0, 0);
        layout.Controls.Add(new Label { Text = "What the app uses to make images. Anything can be left for later and changed on the Settings page.", AutoSize = true, ForeColor = MainForm.Muted, Margin = new Padding(2, 2, 0, 14) }, 0, 1);

        var card = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, BackColor = MainForm.Surface, ColumnCount = 3, Padding = new Padding(18, 14, 18, 10), Margin = Padding.Empty };
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        card.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        void Row(string caption, Control field, Control? button, Label? state)
        {
            var row = card.RowCount++;
            card.Controls.Add(Ui.FieldLabel(caption), 0, row);
            card.Controls.Add(field, 1, row);
            if (button is not null) { button.Margin = new Padding(8, 2, 0, 2); card.Controls.Add(button, 2, row); }
            else card.SetColumnSpan(field, 2);
            if (state is null) return;
            card.Controls.Add(state, 1, card.RowCount++);
            card.SetColumnSpan(state, 2);
        }
        card.RowCount = 0;
        var sdkButton = Ui.PlainButton("Change…", () => Choose(true));
        var deluxeButton = Ui.PlainButton("Change…", () => Choose(false));
        tips.SetToolTip(sdkButton, "Choose the Cafe SDK's own folder, the one cafe.bat is in. Make Image and normal manuals need it; its path can't have spaces.");
        tips.SetToolTip(deluxeButton, "Choose CafeSDKDeluxe's folder, the one with cdecrypt.exe and cnuspacker.exe. Only retail images need it.");
        Row("Cafe SDK", sdk, sdkButton, sdkState);
        Row("CafeSDKDeluxe", deluxe, deluxeButton, deluxeState);
        Row("Common key", key, null, null);
        var about = new Label { Text = "Devkit images (CAT-R, CAT-DEV) need only the Cafe SDK. Retail images, for any Wii U with signature patches, also need CafeSDKDeluxe's cdecrypt and cnuspacker and the Wii U common key.", AutoSize = true, MaximumSize = new Size(660, 0), ForeColor = MainForm.Muted, Font = new Font("Segoe UI", 8.5f), Margin = new Padding(0, 8, 0, 0) };
        card.Controls.Add(about, 0, card.RowCount++);
        card.SetColumnSpan(about, 3);
        layout.Controls.Add(card, 0, 2);

        var save = MainForm.PrimaryButton("Save", 0, 0, (_, _) => Finish(true));
        var later = Ui.PlainButton("Later", () => Finish(false));
        later.Height = save.Height;
        tips.SetToolTip(later, "Starts without these. They can be set on the Settings page at any time.");
        save.Margin = new Padding(8, 0, 0, 0);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = new Padding(0, 12, 0, 0) };
        buttons.Controls.AddRange([save, later]);
        layout.Controls.Add(buttons, 0, 3);
        Controls.Add(layout);
        AcceptButton = save;
        CancelButton = later;
        if (AppPaths.CommonKey is not null) key.EmptyText = $"Found in {RetailPacker.KeyVariable}, so this can stay empty.";
        Shown += (_, _) => ActiveControl = key;
        FormClosing += (_, _) => { if (DialogResult != DialogResult.OK) Seen(); };
        ShowFound();
    }

    private void ShowFound()
    {
        sdk.Text = sdkChosen ?? AppPaths.CafeSdk ?? "";
        sdkState.Text = sdk.Text.Length == 0 ? "Not found. Choose the folder with system\\bin\\tool\\mastering\\makecfmaster.exe."
            : File.Exists(Path.Combine([sdk.Text, .. AppPaths.Makecfmaster])) ? (sdkChosen is null ? "Found from CAFE_ROOT." : "It has makecfmaster.") : "It has no makecfmaster.";
        deluxe.Text = deluxeChosen ?? AppPaths.Now.CafeSdkDeluxe ?? "";
        deluxeState.Text = deluxe.Text.Length == 0 ? $"Optional. Left empty, each game's own {RetailPacker.DeluxeName} folder is used." : "It has cdecrypt and cnuspacker.";
    }

    private string? ChooseFolder(string title, string start)
    {
        using var dialog = new FolderBrowserDialog { UseDescriptionForTitle = true, Description = title, InitialDirectory = Directory.Exists(start) ? start : "" };
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedPath : null;
    }

    private void Choose(bool isSdk)
    {
        var box = isSdk ? sdk : deluxe;
        if (ChooseFolder(isSdk ? "Choose the Cafe SDK's folder" : "Choose CafeSDKDeluxe's folder", box.Text) is not { } chosen) return;
        if (isSdk ? !File.Exists(Path.Combine([chosen, .. AppPaths.Makecfmaster])) : !RetailPacker.HasTools(chosen))
        {
            MessageBox.Show(this, isSdk ? $"This isn't the Cafe SDK's folder: it has no {Path.Combine(AppPaths.Makecfmaster)}." : $"This isn't CafeSDKDeluxe's folder: it needs {string.Join(" and ", RetailPacker.Tools)}.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (isSdk) sdkChosen = chosen; else deluxeChosen = chosen;
        ShowFound();
    }

    private void Finish(bool keep)
    {
        if (keep && !key.Empty && key.Key is null)
        {
            MessageBox.Show(this, "That isn't the Wii U common key. Correct it, or empty the box to enter it later.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var settings = AppSettings.Load();
        if (keep)
        {
            if (sdkChosen is not null) settings.CafeSdk = sdkChosen;
            if (deluxeChosen is not null) settings.CafeSdkDeluxe = deluxeChosen;
            if (key.Key is { } k) settings.CommonKey = RetailPacker.Protect(k);
        }
        settings.SetupSeen = true;
        settings.Save();
        DialogResult = DialogResult.OK;
    }

    private static void Seen()
    {
        var settings = AppSettings.Load();
        settings.SetupSeen = true;
        settings.Save();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) tips.Dispose();
        base.Dispose(disposing);
    }

    private static TextBox PathBox() => new() { Dock = DockStyle.Fill, ReadOnly = true, BackColor = MainForm.Surface, Margin = new Padding(0, 4, 0, 2), Font = new Font("Segoe UI", 9) };
    private static Label State() => new() { AutoSize = false, Dock = DockStyle.Fill, Height = 22, AutoEllipsis = true, ForeColor = MainForm.Muted, Font = new Font("Segoe UI", 8.5f), Margin = new Padding(0, 0, 0, 6), UseMnemonic = false };
}
