using System.Buffers.Binary;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace WiiUUnityTools;

/// <summary>A page of an imported normal manual as its own layout has it, for the preview.</summary>
internal sealed class OriginalView : IDisposable
{
    public delegate void DrawText(Graphics g, string text, float x, float y, float size, Color color);

    private readonly List<Action<Graphics, DrawText>> parts = [];
    private readonly Dictionary<string, Bitmap?> bitmaps = [];
    private readonly OriginalManual manual;
    private readonly OriginalManual.Page page;

    /// <exception cref="InvalidDataException">The layout is damaged.</exception>
    public OriginalView(OriginalManual manual, OriginalManual.Plan plan)
    {
        this.manual = manual;
        page = plan.From!;
        var layouts = manual.Own("middle");
        var texts = manual.Own("textset");
        try
        {
            for (var part = 0; layouts.TryGetValue($"blyt/Page_{page.Number:000}_middle_{part}.bflyt", out var data); part++)
            {
                var layout = Flyt.Read(data);
                Read(layout, Height, bin => plan.Changed.TryGetValue(bin, out var changed) ? changed : texts.GetValueOrDefault($"Page_{page.Number:000}_{bin}"));
                Height += BinaryPrimitives.ReadSingleBigEndian(layout.Sections[0].AsSpan(16));
            }
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException)
        {
            Dispose();
            throw new InvalidDataException("A layout of the manual is damaged.", e);
        }
    }

    public float Height { get; private set; }

    public void Paint(Graphics g, DrawText text)
    {
        foreach (var part in parts) part(g, text);
    }

    private static int U16(byte[] section, int at) => BinaryPrimitives.ReadUInt16BigEndian(section.AsSpan(at));
    private static int U32(byte[] section, int at) => BinaryPrimitives.ReadInt32BigEndian(section.AsSpan(at));

    private void Read(Flyt layout, float top, Func<string, byte[]?> text)
    {
        Flyt.Walk(layout, (section, at, data, _) =>
        {
            // Hidden.
            if ((section[8] & 1) == 0 || section[10] == 0) return;
            var size = Flyt.Size(section);
            var area = new RectangleF(at.X, top - at.Y, size.Width, size.Height);
            if (Flyt.Is(section, "txt1") && text($"middle_textset_{Flyt.Name(section)}.bin") is { } bin)
            {
                foreach (var run in TextRun.Drawn(bin))
                {
                    if (run.Text.Trim() == "") continue;
                    // Its place is that of a run of a page that has nothing else.
                    var place = new PointF(run.X + 1.9375f * run.Size / 31, run.Y + 6.7425f * run.Size / 31);
                    parts.Add((g, draw) => draw(g, run.Text, area.X + place.X, area.Y - place.Y, run.Size, run.Color));
                }
            }
            else if (Flyt.Is(section, "pic1"))
            {
                var jpeg = data.Find(d => d.Name == "JpegFileName").Value as string;
                var name = jpeg ?? layout.Texture(section);
                if (name is null || Bitmap(name, jpeg is not null) is not { } bitmap) return;
                var tint = Tint(layout, U16(section, 100));
                parts.Add((g, _) => Draw(g, bitmap, area, new RectangleF(0, 0, bitmap.Width, bitmap.Height), tint));
            }
            else if (Flyt.Is(section, "wnd1")) Window(layout, section, area);
        }, textsInParent: true);
    }

    private void Window(Flyt layout, byte[] section, RectangleF area)
    {
        var count = section[0x64];
        int content = U32(section, 0x68), table = U32(section, 0x6C);
        var fill = Color.FromArgb(section[content + 3], section[content], section[content + 1], section[content + 2]);
        if (fill.A > 0)
            parts.Add((g, _) =>
            {
                using var brush = new SolidBrush(fill);
                g.FillRectangle(brush, RectangleF.Inflate(area, -2, -2));
            });
        var frames = Enumerable.Range(0, count).Select(i => U32(section, table + 4 * i)).Select(f => (Material: U16(section, f), Flip: section[f + 2])).ToArray();
        // With one, the others are it turned around.
        if (frames.Length == 1) frames = [frames[0], (frames[0].Material, 1), (frames[0].Material, 2), (frames[0].Material, 4)];
        if (frames.Length != 4) return;
        var corners = new Bitmap?[4];
        for (var i = 0; i < 4; i++)
            if (layout.Texture(frames[i].Material) is { } name) corners[i] = Bitmap(name, false, frames[i].Flip);
        if (corners.Any(c => c is null)) return;
        var (leftTop, rightTop, leftBottom, rightBottom) = (corners[0]!, corners[1]!, corners[2]!, corners[3]!);
        var tints = frames.Select(f => Tint(layout, f.Material)).ToArray();
        // Each corner goes on to the next one, with its last pixels.
        parts.Add((g, _) =>
        {
            void Corner(Bitmap bitmap, ImageAttributes tint, RectangleF to, RectangleF rest, RectangleF restFrom)
            {
                Draw(g, bitmap, to, new RectangleF(0, 0, bitmap.Width, bitmap.Height), tint);
                if (rest.Width > 0 && rest.Height > 0) Draw(g, bitmap, rest, restFrom, tint);
            }
            var (l, t, r, b) = (area.X, area.Y, area.Right, area.Bottom);
            Corner(leftTop, tints[0], new(l, t, leftTop.Width, leftTop.Height), RectangleF.FromLTRB(l + leftTop.Width, t, r - rightTop.Width, t + leftTop.Height), new(leftTop.Width - 1, 0, 1, leftTop.Height));
            Corner(rightTop, tints[1], new(r - rightTop.Width, t, rightTop.Width, rightTop.Height), RectangleF.FromLTRB(r - rightTop.Width, t + rightTop.Height, r, b - rightBottom.Height), new(0, rightTop.Height - 1, rightTop.Width, 1));
            Corner(rightBottom, tints[3], new(r - rightBottom.Width, b - rightBottom.Height, rightBottom.Width, rightBottom.Height), RectangleF.FromLTRB(l + leftBottom.Width, b - rightBottom.Height, r - rightBottom.Width, b), new(0, 0, 1, rightBottom.Height));
            Corner(leftBottom, tints[2], new(l, b - leftBottom.Height, leftBottom.Width, leftBottom.Height), RectangleF.FromLTRB(l, t + leftTop.Height, l + leftBottom.Width, b - leftBottom.Height), new(0, 0, leftBottom.Width, 1));
        });
    }

    private static void Draw(Graphics g, Bitmap bitmap, RectangleF to, RectangleF from, ImageAttributes tint)
    {
        var (offset, mode) = (g.PixelOffsetMode, g.InterpolationMode);
        g.PixelOffsetMode = PixelOffsetMode.Half;
        // A row or column of pixels has nothing beside it.
        if (from.Width <= 1 || from.Height <= 1) g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.DrawImage(bitmap, [to.Location, new PointF(to.Right, to.Y), new PointF(to.X, to.Bottom)], from, GraphicsUnit.Pixel, tint);
        (g.PixelOffsetMode, g.InterpolationMode) = (offset, mode);
    }

    // A material's two colors: what black and white become.
    private ImageAttributes Tint(Flyt layout, int material)
    {
        var tint = new ImageAttributes();
        tinted.Add(tint);
        // Without it the edges get mixed with nothing.
        tint.SetWrapMode(WrapMode.TileFlipXY);
        if (layout.Colors(material) is not { } colors || colors.Black.ToArgb() == 0 && colors.White.ToArgb() == -1) return tint;
        float Scale(byte black, byte white) => (white - black) / 255f;
        tint.SetColorMatrix(new ColorMatrix([
            [Scale(colors.Black.R, colors.White.R), 0, 0, 0, 0],
            [0, Scale(colors.Black.G, colors.White.G), 0, 0, 0],
            [0, 0, Scale(colors.Black.B, colors.White.B), 0, 0],
            [0, 0, 0, Scale(colors.Black.A, colors.White.A), 0],
            [colors.Black.R / 255f, colors.Black.G / 255f, colors.Black.B / 255f, colors.Black.A / 255f, 1]]));
        return tint;
    }

    private readonly List<ImageAttributes> tinted = [];

    private Bitmap? Bitmap(string name, bool isJpeg, int flip = 0)
    {
        var key = $"{flip} {name}";
        if (bitmaps.TryGetValue(key, out var made)) return made;
        try
        {
            byte[]? data;
            if (isJpeg) data = manual.Own("jpeg").GetValueOrDefault(name) ?? manual.Arc("Common_jpeg.arc").GetValueOrDefault(name);
            else data = (manual.Own("texture").GetValueOrDefault("timg/" + name) ?? manual.Arc("Common_texture.arc").GetValueOrDefault("timg/" + name)) is { } texture ? Bflim.ToPng(texture) : null;
            if (data is null) return bitmaps[key] = null;
            using var stream = new MemoryStream(data);
            using var read = new Bitmap(stream);
            made = new Bitmap(read);
            made.RotateFlip(flip switch { 1 => RotateFlipType.RotateNoneFlipX, 2 => RotateFlipType.RotateNoneFlipY, 3 => RotateFlipType.Rotate90FlipNone, 4 => RotateFlipType.Rotate180FlipNone, 5 => RotateFlipType.Rotate270FlipNone, _ => RotateFlipType.RotateNoneFlipNone });
            return bitmaps[key] = made;
        }
        catch (ArgumentException) { return bitmaps[key] = null; }
    }

    public void Dispose()
    {
        foreach (var bitmap in bitmaps.Values) bitmap?.Dispose();
        foreach (var tint in tinted) tint.Dispose();
        bitmaps.Clear();
        parts.Clear();
    }
}
