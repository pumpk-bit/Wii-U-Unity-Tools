using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Reflection;

namespace WiiUUnityTools;

/// <summary>The app's logo (Images/WiiUToolsLogo), as the windows' icon and as the picture at the top of the sidebar.</summary>
internal static class AppLogo
{
    private static Icon? icon;
    private static Bitmap? logo;

    /// <summary>The icon of every window. Each form gets its own copy, which it disposes with itself.</summary>
    public static Icon Icon => (Icon)(icon ??= new Icon(Open("Logo.ico"))).Clone();

    /// <summary>
    /// The logo without the see-through space around it, drawn at this size with smooth edges: a picture box would
    /// scale it roughly.
    /// </summary>
    public static Bitmap Picture(Size size)
    {
        logo ??= Trimmed(new Bitmap(Open("Logo.png")));
        var picture = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
        // As large as fits, without changing its shape.
        var scale = Math.Min((float)size.Width / logo.Width, (float)size.Height / logo.Height);
        var drawn = new SizeF(logo.Width * scale, logo.Height * scale);
        using var graphics = Graphics.FromImage(picture);
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.CompositingQuality = CompositingQuality.HighQuality;
        using var edges = new ImageAttributes();
        edges.SetWrapMode(WrapMode.TileFlipXY);
        graphics.DrawImage(logo, Rectangle.Round(new RectangleF((size.Width - drawn.Width) / 2, (size.Height - drawn.Height) / 2, drawn.Width, drawn.Height)),
            0, 0, logo.Width, logo.Height, GraphicsUnit.Pixel, edges);
        return picture;
    }

    private static Stream Open(string name) =>
        Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new InvalidOperationException($"{name} isn't in the program.");

    // The logo is square with space above and below the shape; the sidebar has room for the shape only.
    private static Bitmap Trimmed(Bitmap whole)
    {
        using (whole)
        {
            var data = whole.LockBits(new Rectangle(Point.Empty, whole.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var pixels = new int[whole.Width * whole.Height];
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            whole.UnlockBits(data);
            int left = whole.Width, top = whole.Height, right = -1, bottom = -1;
            for (var y = 0; y < whole.Height; y++)
                for (var x = 0; x < whole.Width; x++)
                {
                    if ((pixels[y * whole.Width + x] >>> 24) < 16) continue;
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                    top = Math.Min(top, y);
                    bottom = Math.Max(bottom, y);
                }
            var bounds = right < 0 ? new Rectangle(Point.Empty, whole.Size) : Rectangle.FromLTRB(left, top, right + 1, bottom + 1);
            return whole.Clone(bounds, PixelFormat.Format32bppArgb);
        }
    }
}
