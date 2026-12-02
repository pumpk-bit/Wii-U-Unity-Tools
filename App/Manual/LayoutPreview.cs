using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace WiiUUnityTools;

/// <summary>A page of a normal manual, about as the e-Manual app shows it.</summary>
internal sealed class LayoutPreview : ScrollableControl
{
    private const float TitleHeight = 84;
    private static readonly Color Paper = Color.FromArgb(250, 250, 248);
    private static readonly Color Body = Color.FromArgb(0x3C, 0x3C, 0x3C);

    private readonly PictureCache pictures;
    private readonly Dictionary<(string, int, DateTime), Bitmap?> loaded = [];
    private readonly CancellationTokenSource closing = new();
    private string title = "", category = "", folder = "";
    private IReadOnlyList<ManualLine> lines = [];
    private List<PlacedLine> placed = [];
    private Color accent;
    private OriginalView? original;

    public LayoutPreview(PictureCache pictures)
    {
        this.pictures = pictures;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        AutoScroll = true;
        Dock = DockStyle.Fill;
        BackColor = Paper;
        Margin = Padding.Empty;
    }

    /// <summary>The page's height on the console.</summary>
    public float PageHeight { get; private set; }
    public event Action? Arranged;

    /// <param name="original">The page's own layout, if it keeps it. It becomes the preview's.</param>
    public void Show(string folder, string category, ManualEntry? page, Color accent, OriginalView? original = null)
    {
        this.original?.Dispose();
        this.original = original;
        this.folder = folder;
        this.category = ManualButtons.ToGlyphs(category);
        this.accent = accent;
        title = ManualButtons.ToGlyphs(page?.Title ?? "");
        lines = page?.Lines ?? [];
        Arrange();
    }

    private void Arrange()
    {
        (placed, PageHeight) = original is null ? LayoutPage.Arrange(lines, l => Picture(l)?.Size) : ([], original.Height);
        Fit();
        Arranged?.Invoke();
        Invalidate();
    }

    private float Scaling => Math.Max(0.1f, (Width - SystemInformation.VerticalScrollBarWidth) / LayoutPage.Width);

    private void Fit() => AutoScrollMinSize = new Size(0, (int)((TitleHeight + PageHeight) * Scaling));

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        Fit();
    }

    // Null until it's read, and when it can't be.
    private Bitmap? Picture(ManualLine line)
    {
        string file;
        (string, int, DateTime) key;
        try
        {
            file = ManualProject.Inside(folder, line.Text);
            key = (file, line.Width, File.GetLastWriteTimeUtc(file));
        }
        catch (InvalidDataException) { return null; }
        if (loaded.TryGetValue(key, out var bitmap)) return bitmap;
        loaded[key] = null;
        Ui.Fire(LoadAsync(key), this);
        return null;
    }

    private async Task LoadAsync((string File, int Width, DateTime) key)
    {
        try
        {
            var bitmap = await Task.Run(() =>
            {
                using var stream = new MemoryStream(pictures.Jpeg(key.File, key.Width, LayoutPage.PictureWidth, closing.Token).Data);
                using var read = new Bitmap(stream);
                return new Bitmap(read);
            });
            if (IsDisposed)
            {
                bitmap.Dispose();
                return;
            }
            loaded[key] = bitmap;
            Arrange();
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or OperationCanceledException or ArgumentException) { }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(original is null ? Paper : Color.White);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        g.TranslateTransform(0, AutoScrollPosition.Y);
        g.ScaleTransform(Scaling, Scaling);
        using (var band = new SolidBrush(Color.FromArgb(236, 238, 240))) g.FillRectangle(band, 0, 0, Width / Scaling, TitleHeight);
        Draw(g, category, 32, 10, 22, MainForm.Muted);
        Draw(g, title, 32, 36, 34, Body);
        g.TranslateTransform(0, TitleHeight);
        original?.Paint(g, Draw);
        foreach (var line in placed)
        {
            if (line.Kind == LineKind.Picture)
            {
                if (Find(line) is { } picture) g.DrawImage(picture, line.X, line.Y, line.Area.Width, line.Area.Height);
            }
            else Draw(g, line.Text, line.X, line.Y, line.Size, line.Kind == LineKind.Heading ? accent : Body);
        }
        if (original is null && PageHeight > LayoutPage.MostHeight)
        {
            using var pen = new Pen(Ui.Warning, 3) { DashStyle = DashStyle.Dash };
            g.DrawLine(pen, 0, LayoutPage.MostHeight, LayoutPage.Width, LayoutPage.MostHeight);
        }
    }

    private Bitmap? Find(PlacedLine line)
    {
        foreach (var source in lines.Where(l => l.Kind == LineKind.Picture && l.Text == line.Text))
            if (Picture(source) is { } picture && picture.Width == (int)line.Area.Width && picture.Height == (int)line.Area.Height) return picture;
        return null;
    }

    private static void Draw(Graphics g, string text, float x, float y, float size, Color color)
    {
        using var font = new Font(LayoutPage.PcFont, size * LayoutPage.PcScale, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        using var format = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap };
        using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        var from = 0;
        void Plain(int to)
        {
            if (to <= from) return;
            g.DrawString(text[from..to], font, brush, x, y, format);
            x += g.MeasureString(text[from..to], font, PointF.Empty, format).Width;
        }
        for (var i = 0; i < text.Length; i++)
        {
            if (ManualButtons.Find(text[i]) is not { } symbol) continue;
            Plain(i);
            from = i + 1;
            if (symbol.Icon is { } icon)
            {
                var side = size * 1.1f * LayoutPage.PcScale;
                icon.Draw(g, new RectangleF(x, y + size * 0.62f - side / 2, side, side), color);
                x += side;
                continue;
            }
            using var sign = new Font(LayoutPage.PcFont, size * (symbol.Shown.Length > 2 ? 0.42f : 0.55f), FontStyle.Bold, GraphicsUnit.Pixel);
            var box = new RectangleF(x + 1, y + size * 0.16f, size * 1.1f * LayoutPage.PcScale - 2, size * 0.92f);
            using var pen = new Pen(color, 1.6f);
            using var path = new GraphicsPath();
            path.AddArc(box.X, box.Y, box.Height * 0.8f, box.Height, 90, 180);
            path.AddArc(box.Right - box.Height * 0.8f, box.Y, box.Height * 0.8f, box.Height, 270, 180);
            path.CloseFigure();
            g.DrawPath(pen, path);
            g.DrawString(symbol.Shown, sign, brush, box, center);
            x += size * 1.1f * LayoutPage.PcScale;
        }
        Plain(text.Length);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            closing.Cancel();
            original?.Dispose();
            foreach (var bitmap in loaded.Values) bitmap?.Dispose();
            loaded.Clear();
        }
        base.Dispose(disposing);
    }
}
