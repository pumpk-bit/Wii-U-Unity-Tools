using System.Collections.Concurrent;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace WiiUUnityTools;

/// <summary>
/// The picture of a button, from Kenney's Input Prompts (kenney.nl). They're shapes, white ones with a part in another color
/// on some: the white becomes the color of the text around it.
/// </summary>
internal sealed partial class ButtonIcon
{
    /// <summary>What isn't empty of a file's 64 x 64.</summary>
    public const int From = 7, Size = 50;

    private static readonly ConcurrentDictionary<string, ButtonIcon?> Loaded = new();

    /// <param name="Color">Null is the text's.</param>
    public sealed record Shape(string Path, Color? Color);

    public IReadOnlyList<Shape> Shapes { get; }

    private ButtonIcon(IReadOnlyList<Shape> shapes) => Shapes = shapes;

    /// <summary>Null when the app has none of that name.</summary>
    public static ButtonIcon? Find(string name) => name == "" ? null : Loaded.GetOrAdd(name, static n =>
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"Buttons/{n}.svg");
        if (stream is null) return null;
        return new(XDocument.Load(stream).Descendants().Where(e => e.Name.LocalName == "path").Select(e =>
        {
            var fill = e.Attribute("fill")?.Value ?? "";
            return new Shape(e.Attribute("d")!.Value, fill.Equals("#FFFFFF", StringComparison.OrdinalIgnoreCase) ? null : ColorTranslator.FromHtml(fill));
        }).ToArray());
    });

    public void Draw(Graphics g, RectangleF area, Color color)
    {
        var before = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TranslateTransform(area.X, area.Y);
        g.ScaleTransform(area.Width / Size, area.Height / Size);
        g.TranslateTransform(-From, -From);
        foreach (var shape in Shapes)
        {
            using var path = Outline(shape.Path);
            using var brush = new SolidBrush(shape.Color ?? color);
            g.FillPath(brush, path);
        }
        g.Restore(before);
    }

    public Bitmap Picture(int size, Color color)
    {
        var picture = new Bitmap(size, size);
        using var g = Graphics.FromImage(picture);
        Draw(g, new RectangleF(0, 0, size, size), color);
        return picture;
    }

    /// <summary>The files only have M, L and Q, each with absolute places.</summary>
    private static GraphicsPath Outline(string text)
    {
        var path = new GraphicsPath(FillMode.Winding);
        var (command, at, parts) = ('M', PointF.Empty, Parts().Matches(text));
        var n = 0;
        float Number() => float.Parse(parts[n++].ValueSpan, CultureInfo.InvariantCulture);
        PointF Point() => new(Number(), Number());
        while (n < parts.Count)
        {
            if (char.IsAsciiLetter(parts[n].ValueSpan[0])) command = parts[n++].ValueSpan[0];
            var to = Point();
            if (command == 'M')
            {
                path.StartFigure();
                command = 'L';
            }
            else if (command == 'L') path.AddLine(at, to);
            else
            {
                var bend = to;
                to = Point();
                path.AddBezier(at, new(at.X + (bend.X - at.X) * 2 / 3, at.Y + (bend.Y - at.Y) * 2 / 3), new(to.X + (bend.X - to.X) * 2 / 3, to.Y + (bend.Y - to.Y) * 2 / 3), to);
            }
            at = to;
        }
        return path;
    }

    [GeneratedRegex(@"[MLQ]|-?[0-9.]+")]
    private static partial Regex Parts();
}
