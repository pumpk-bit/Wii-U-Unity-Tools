using System.Drawing.Imaging;

namespace WiiUUnityTools;

/// <summary>A picture of the meta folder that the Icon page makes: the game's icon, or the boot logo.</summary>
internal sealed record PictureKind(string Noun, string FileName, Size Size, bool CanKeep, string Missing)
{
    public static readonly PictureKind Icon = new("icon", "iconTex.tga", new(128, 128), true, "None: the console shows the SDK's DUMMY icon");
    public static readonly PictureKind BootLogo = new("boot logo", "bootLogoTex.tga", new(BootMovie.LogoWidth, BootMovie.LogoHeight), false, "None");

    /// <summary>Why the console wouldn't show it, or null.</summary>
    public string? Problem(byte[] data, Bitmap image, int bits) => this == BootLogo
        ? BootMovie.LogoProblem(data, image.Width, image.Height)
        : image.Size == Size && bits == 32 ? null : $"should be {Size.Width}×{Size.Height}, 32-bit";
}

/// <summary>Shows the build's icon or boot logo, and makes a new one from any picture.</summary>
internal sealed class IconPage : UserControl
{
    private const string Filter = "Pictures|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif;*.tga;*.ico;*.tif;*.tiff;*.avif;*.psd;*.dds|All files|*.*";
    private readonly PictureKind kind;
    private readonly Size pictureSize;
    private const int ZoomMax = 800;

    private readonly UnityGame game;
    private readonly UnityBuild build;
    private readonly PictureConverter converter = new();
    private readonly PictureCanvas currentView;
    private readonly FrameCanvas canvas;
    private readonly PictureCanvas resultView;
    private readonly Label currentInfo = new() { AutoSize = true, MaximumSize = new Size(150, 0), ForeColor = MainForm.Muted, Font = new Font("Segoe UI", 9), Margin = new Padding(0, 0, 0, 10), UseMnemonic = false };
    private readonly Label fileName = Ui.Info();
    private readonly Label newInfo = Ui.Info();
    private readonly Label message = Ui.Info();
    private readonly Button currentSave;
    private readonly Button newSave;
    private readonly Button reset;
    private readonly Button put;
    private readonly RadioButton fill;
    private readonly RadioButton fit;
    private readonly RadioButton stretch;
    private readonly TrackBar zoom = new() { Minimum = 100, Maximum = ZoomMax, TickStyle = TickStyle.None, AutoSize = false, Height = 26, Width = 176, Value = 100, LargeChange = 50, SmallChange = 5, BackColor = MainForm.Surface, Margin = new Padding(0, 0, 0, 4) };
    private readonly Label zoomText = new() { AutoSize = true, ForeColor = MainForm.Muted, Margin = new Padding(0, 8, 0, 0) };
    private readonly CheckBox useBackground = new() { Text = "Background", AutoSize = true, ForeColor = MainForm.Ink, Margin = new Padding(0, 4, 8, 0) };
    private readonly Button background = new() { Size = new Size(48, 24), FlatStyle = FlatStyle.Flat, BackColor = Color.White, Cursor = Cursors.Hand, Margin = new Padding(0, 2, 0, 0), AccessibleName = "Background color" };
    private readonly CheckBox keep = new() { Text = "Also for new builds (WiiUMeta in the Unity project)", AutoSize = true, ForeColor = MainForm.Ink, Font = new Font("Segoe UI", 8.5f), UseMnemonic = false };
    private readonly ToolTip tips = new() { AutoPopDelay = 20000 };
    private readonly System.Windows.Forms.Timer settling = new() { Interval = 150 };

    private Bitmap? current;
    private Bitmap? source;     // to show; it can be smaller than the real one
    private Size sourceSize;
    private Bitmap? made;
    private double x, y;
    private bool filling;
    private CancellationTokenSource? loading;
    private CancellationTokenSource? cutting;
    private readonly BackgroundWork working = new();

    public IconPage(UnityGame game, UnityBuild build, PictureKind? kind = null)
    {
        this.game = game;
        this.build = build;
        this.kind = kind ??= PictureKind.Icon;
        pictureSize = kind.Size;
        // The canvas is as large as twice the picture, within 256 × 256 or 360 wide.
        var scale = Math.Min(256.0 / Math.Max(pictureSize.Width, pictureSize.Height), 360.0 / pictureSize.Width);
        scale = Math.Max(scale, 2);
        currentView = new() { Size = pictureSize, Empty = $"No {kind.Noun}", Margin = new Padding(0, 8, 0, 8) };
        canvas = new(pictureSize) { Size = new Size((int)(pictureSize.Width * scale), (int)(pictureSize.Height * scale)), Empty = "Choose a picture, or drop one here", Margin = new Padding(0, 8, 16, 8) };
        resultView = new() { Size = pictureSize, Margin = new Padding(0, 0, 0, 2) };
        fill = Choice("Fill and crop", $"The picture covers the {kind.Noun}; what is too much is cut off");
        fit = Choice("Whole picture", $"The whole picture is in the {kind.Noun}, with space around it");
        stretch = Choice("Stretch", $"The picture gets the {kind.Noun}'s shape");
        Dock = DockStyle.Fill;
        BackColor = MainForm.Canvas;
        AllowDrop = true;
        DragEnter += (_, e) => { if (Ui.Dropped(e) is not null) e.Effect = DragDropEffects.Copy; };
        DragDrop += (_, e) => { if (Ui.Dropped(e) is { } file) Ui.Fire(LoadAsync(file), this); };

        currentSave = Ui.PlainButton("Save as…", () => SaveAs(current));
        newSave = Ui.PlainButton("Save as…", () => SaveAs(made));
        reset = Ui.PlainButton("Reset", Reset);
        put = MainForm.PrimaryButton("Put in build", 0, 0, (_, _) => Put());
        ChooseFile = OpenDialog;
        BuildLayout();

        fill.Checked = true;
        foreach (var choice in new[] { fill, fit, stretch }) choice.CheckedChanged += (_, _) => { if (choice.Checked && !filling) Recenter(); };
        zoom.ValueChanged += (_, _) => { if (!filling) Changed(); };
        useBackground.CheckedChanged += (_, _) => Changed();
        background.Click += (_, _) => ChooseBackground();
        canvas.EmptyClicked += Choose;
        canvas.Dragged += (dx, dy) => MoveBy(dx, dy);
        canvas.Zoomed += steps => zoom.Value = Math.Clamp((int)Math.Round(zoom.Value * Math.Pow(1.1, steps)), zoom.Minimum, zoom.Maximum);
        settling.Tick += (_, _) => { settling.Stop(); Ui.Fire(CutAsync(), this); };
        // The project's WiiUMetaFiles.cs copies it into each new build.
        keep.Visible = kind.CanKeep && File.Exists(Path.Combine(game.Folder, "Assets", "Editor", "WiiUMetaFiles.cs"));
        ReadCurrent();
        Changed();
        Say($"The build's {kind.Noun} is kept in its {BuildFiles.MetaBackupFolder} folder when it is replaced.");
    }

    internal Action<string> Refuse = text => MessageBox.Show(text, "Picture", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private string BuildFile => Path.Combine(build.Folder, "meta", kind.FileName);
    private string ProjectFolder => Path.Combine(game.Folder, "WiiUMeta");

    // ------------------------------------------------------------ the pictures

    private void ReadCurrent()
    {
        var old = current;
        current = null;
        var good = false;
        try
        {
            var data = File.ReadAllBytes(BuildFile);
            var (image, bits) = Tga.Read(data);
            current = image;
            var problem = kind.Problem(data, image, bits);
            good = problem is null;
            currentInfo.Text = $"{image.Width}×{image.Height}, {bits}-bit" + (good ? "" : $"; {problem}");
            if (kind == PictureKind.Icon && IsSdkDefault(data))
            {
                good = false;
                currentInfo.Text = "The SDK's DUMMY icon: the build has no icon of its own";
            }
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { currentInfo.Text = kind.Missing; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { currentInfo.Text = e.Message; }
        currentInfo.ForeColor = good ? MainForm.Muted : Ui.Warning;
        currentView.Picture = current;
        currentSave.Enabled = current is not null;
        old?.Dispose();
    }

    private static bool IsSdkDefault(byte[] data)
    {
        if (AppPaths.SdkFile([.. AppPaths.SdkMeta, "iconTex.tga"]) is not { } sdk) return false;
        try
        {
            var file = new FileInfo(sdk);
            return file.Exists && file.Length == data.Length && File.ReadAllBytes(file.FullName).AsSpan().SequenceEqual(data);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    internal async Task LoadAsync(string file)
    {
        loading?.Cancel();
        cutting?.Cancel();
        settling.Stop();
        var token = (loading = new CancellationTokenSource()).Token;
        Say($"Reading {Path.GetFileName(file)}…");
        UseWaitCursor = true;
        SetUsable(false);
        try
        {
            var (read, size) = await Work(() => LoadIcon(file, token));
            if (token.IsCancellationRequested || IsDisposed)
            {
                read.Dispose();
                return;
            }
            canvas.Picture = read;
            source?.Dispose();
            source = read;
            sourceSize = size;
            fileName.Text = $"{Path.GetFileName(file)}  ·  {size.Width}×{size.Height}";
            tips.SetToolTip(fileName, file);
            Reset();
            Say(size.Width < pictureSize.Width || size.Height < pictureSize.Height ? $"The picture is smaller than the {kind.Noun}, so it gets blurry." : "");
        }
        catch (OperationCanceledException) { return; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or OutOfMemoryException or ArgumentException or System.Runtime.InteropServices.ExternalException)
        {
            if (token.IsCancellationRequested || IsDisposed) return;
            Say("");
            Refuse($"{Path.GetFileName(file)}\n\n{e.Message}");
        }
        finally { if (!IsDisposed && loading?.Token == token) UseWaitCursor = false; }
        Changed();
        settling.Stop();
        await CutAsync();
    }

    private (Bitmap Preview, Size Size) LoadIcon(string file, CancellationToken token)
    {
        const int most = 1024;
        var read = converter.Load(file, token);
        if (Math.Max(read.Width, read.Height) <= most) return (read, read.Size);
        using (read)
        {
            // Drawing the whole one again and again while it is dragged would be slow.
            var scale = most / (double)Math.Max(read.Width, read.Height);
            var small = new Bitmap(Math.Max(1, (int)(read.Width * scale)), Math.Max(1, (int)(read.Height * scale)), PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(small);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            g.DrawImage(read, new Rectangle(Point.Empty, small.Size));
            return (small, read.Size);
        }
    }

    private PicturePlace Place => new(stretch.Checked ? PictureFit.Stretch : fit.Checked ? PictureFit.Fit : PictureFit.Fill, zoom.Value / 100.0, x, y);

    private void Reset()
    {
        filling = true;
        fill.Checked = true;
        filling = false;
        Recenter();
    }

    private void Recenter()
    {
        x = y = 0;
        filling = true;
        zoom.Value = 100;
        filling = false;
        Changed();
    }

    private void MoveBy(double dx, double dy)
    {
        if (source is null || !zoom.Enabled) return;
        x += dx;
        y += dy;
        // Not further than it can be seen to move, or dragging back would seem to do nothing.
        var at = Place.In(sourceSize, pictureSize);
        x = Math.Clamp(x, -Math.Abs(pictureSize.Width - at.Width) / 2.0, Math.Abs(pictureSize.Width - at.Width) / 2.0);
        y = Math.Clamp(y, -Math.Abs(pictureSize.Height - at.Height) / 2.0, Math.Abs(pictureSize.Height - at.Height) / 2.0);
        Changed();
    }

    /// <summary>Something was changed: the new icon no longer fits it.</summary>
    private void Changed()
    {
        settling.Stop();
        cutting?.Cancel();
        resultView.Picture = null;
        made?.Dispose();
        made = null;
        zoomText.Text = $"Zoom {zoom.Value} %";
        canvas.Place = Place;
        canvas.Background = useBackground.Checked ? background.BackColor : null;
        canvas.Invalidate();
        SetUsable(source is not null);
        newInfo.Text = "";
        if (source is not null) settling.Start();
    }

    private void SetUsable(bool usable)
    {
        newSave.Enabled = put.Enabled = usable && made is not null;
        foreach (var control in new Control[] { fill, fit, stretch, zoom, useBackground, reset }) control.Enabled = usable;
        background.Enabled = usable && useBackground.Checked;
    }

    private async Task CutAsync()
    {
        if (source is null) return;
        cutting?.Cancel();
        var token = (cutting = new CancellationTokenSource()).Token;
        var place = Place;
        Color? under = useBackground.Checked ? background.BackColor : null;
        try
        {
            var result = await Work(() => converter.Cut(place, pictureSize, under, token));
            if (token.IsCancellationRequested || IsDisposed)
            {
                result.Dispose();
                return;
            }
            made = result;
            resultView.Picture = result;
            newInfo.Text = PictureConverter.HasAlpha(result) ? "Has transparent parts" : "No transparent parts";
            newInfo.ForeColor = MainForm.Muted;
            SetUsable(true);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (token.IsCancellationRequested || IsDisposed) return;
            newInfo.Text = e.Message.ReplaceLineEndings(" ");
            newInfo.ForeColor = Ui.Warning;
        }
    }

    // The temporary folder is only deleted after the last one.
    private Task<T> Work<T>(Func<T> job) => working.Run(job);

    private void ChooseBackground()
    {
        using var dialog = new ColorDialog { Color = background.BackColor, FullOpen = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        background.BackColor = dialog.Color;
        Changed();
    }

    // ------------------------------------------------------------ saving

    private void Put()
    {
        if (made is null) return;
        var data = Tga.Write(made, alpha: true);
        var backup = new BuildBackup(build.Folder);
        try
        {
            var text = BuildFiles.Replace(build.Folder, BuildFile, data, backup: backup) ? "Saved in the build. Make a new image to use it." : $"The build already has this {kind.Noun}.";
            if (keep is { Checked: true, Visible: true })
            {
                Directory.CreateDirectory(ProjectFolder);
                BuildFiles.Replace(build.Folder, Path.Combine(ProjectFolder, kind.FileName), data, "WiiUMeta", backup);
                text += " Also saved in the Unity project.";
            }
            Say(text);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Refuse(e.Message);
        }
        ReadCurrent();
    }

    private void SaveAs(Bitmap? picture)
    {
        if (picture is null) return;
        using var dialog = new SaveFileDialog { Filter = "TGA|*.tga|PNG|*.png", FileName = Path.GetFileNameWithoutExtension(kind.FileName), AddExtension = true };
        if (dialog.ShowDialog(this) == DialogResult.OK) SaveTo(picture, dialog.FileName);
    }

    internal void SaveTo(Bitmap picture, string file)
    {
        try
        {
            using var png = new MemoryStream();
            if (Path.GetExtension(file).Equals(".png", StringComparison.OrdinalIgnoreCase)) picture.Save(png, ImageFormat.Png);
            File.WriteAllBytes(file, png.Length > 0 ? png.ToArray() : Tga.Write(picture, alpha: true));
            Say($"Saved {Path.GetFileName(file)}");
        }
        // GDI+ reports a PNG it can't write as an ExternalException.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException) { Refuse(e.Message); }
        if (Path.GetFullPath(file).Equals(Path.GetFullPath(BuildFile), StringComparison.OrdinalIgnoreCase)) ReadCurrent();
    }

    private void Choose() => ChooseFile();

    internal Action ChooseFile;

    private void OpenDialog()
    {
        using var dialog = new OpenFileDialog { Filter = Filter, Title = "Choose a picture" };
        if (dialog.ShowDialog(this) == DialogResult.OK) Ui.Fire(LoadAsync(dialog.FileName), this);
    }

    private void Say(string text)
    {
        message.Text = text;
        message.ForeColor = MainForm.Muted;
    }

    // ------------------------------------------------------------ the layout

    private void BuildLayout()
    {
        var layout = Ui.Table((SizeType.Percent, 100), (SizeType.Absolute, 56));
        var cards = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        cards.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 198));
        cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        cards.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var left = Ui.Card((SizeType.AutoSize, 0), (SizeType.AutoSize, 0), (SizeType.AutoSize, 0), (SizeType.AutoSize, 0), (SizeType.Percent, 100));
        left.Margin = new Padding(0, 0, 10, 0);
        left.Controls.Add(new Label { Text = "In this build", AutoSize = true, ForeColor = MainForm.Ink, Font = new Font("Segoe UI Semibold", 11, FontStyle.Bold), Margin = new Padding(0, 5, 0, 5) }, 0, 0);
        left.Controls.Add(currentView, 0, 1);
        left.Controls.Add(currentInfo, 0, 2);
        left.Controls.Add(currentSave, 0, 3);

        var right = Ui.Card((SizeType.AutoSize, 0), (SizeType.Percent, 100));
        var choose = Ui.PlainButton("Choose file…", Choose);
        tips.SetToolTip(choose, "A PNG, JPEG, TGA or other picture, of any size. Transparent parts stay transparent.");
        right.Controls.Add(Ui.Row($"New {kind.Noun}", fileName, choose, newSave), 0, 0);
        var body = new TableLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        // In a narrow window the result goes below the settings.
        var tools = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(0, 4, 0, 0) };
        var settings = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 0, 20, 0) };
        var colors = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 2) };
        colors.Controls.AddRange([useBackground, background]);
        var zoomRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        zoomText.AutoSize = false;
        zoomText.Size = new Size(82, 22);
        zoomRow.Controls.AddRange([zoomText, reset]);
        settings.Controls.AddRange([fill, fit, stretch, zoomRow, zoom, colors]);
        var result = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
        newInfo.Dock = DockStyle.None;
        newInfo.Width = 150;
        newInfo.Height = 18;
        result.Controls.AddRange([new Label { Text = "Result", AutoSize = true, ForeColor = MainForm.Muted, Margin = new Padding(0, 2, 0, 2) }, resultView, newInfo]);
        tools.Controls.AddRange([settings, result]);
        body.Controls.Add(canvas, 0, 0);
        body.Controls.Add(tools, 1, 0);
        right.Controls.Add(body, 0, 1);
        tips.SetToolTip(canvas, "Drag to move it, turn the wheel to zoom");
        tips.SetToolTip(useBackground, "A color under the transparent parts and around the picture");
        foreach (var choice in new[] { fill, fit, stretch }) tips.SetToolTip(choice, (string)choice.Tag!);
        tips.SetToolTip(zoom, "Makes the picture larger in the frame; drag it on the left to choose the part");
        tips.SetToolTip(reset, "Back to Fill and crop, centered, at 100 %");
        tips.SetToolTip(background, "The background color. Click to choose another.");
        tips.SetToolTip(currentView, kind == PictureKind.Icon
            ? "The build's iconTex.tga, which the Wii U Menu and HOME Menu show: 128×128, 32-bit with transparency"
            : $"The build's bootLogoTex.tga, shown at the top of the GamePad while the game starts: at most {BootMovie.LogoWidth}×{BootMovie.LogoHeight} and {BootMovie.LogoMostBytes:N0} bytes, not RLE-compressed");
        tips.SetToolTip(resultView, $"What goes in the build, at its real size: {pictureSize.Width}×{pictureSize.Height}, 32-bit TGA");
        tips.SetToolTip(currentSave, $"Saves the build's {kind.Noun} as a TGA, or as a PNG");
        tips.SetToolTip(newSave, $"Saves the new {kind.Noun} as a TGA, or as a PNG, without putting it in the build");
        tips.SetToolTip(put, $"Writes it to the build's {kind.FileName} (in meta); the old one is kept in {BuildFiles.MetaBackupFolder}. Make a new image to see it on the console.");
        tips.SetToolTip(keep, $"Also puts it in the Unity project's WiiUMeta folder, which the project's WiiUMetaFiles.cs copies into each new build");

        cards.Controls.Add(left, 0, 0);
        cards.Controls.Add(right, 1, 0);
        layout.Controls.Add(cards, 0, 0);
        layout.Controls.Add(Ui.Bottom(keep, message, put), 0, 1);
        Controls.Add(layout);
    }

    private static RadioButton Choice(string text, string tip) => new() { Text = text, Tag = tip, AutoSize = true, ForeColor = MainForm.Ink, Margin = new Padding(0, 4, 0, 0) };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            loading?.Cancel();
            cutting?.Cancel();
            settling.Dispose();
            tips.Dispose();
            currentView.Picture = resultView.Picture = canvas.Picture = null;
            current?.Dispose();
            source?.Dispose();
            made?.Dispose();
            working.WhenIdle(converter.Dispose);
        }
        base.Dispose(disposing);
    }
}
