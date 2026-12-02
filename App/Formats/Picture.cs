using System.Buffers.Binary;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace WiiUUnityTools;

internal enum PictureFit { Fill, Fit, Stretch }

/// <summary>How a picture is put into a frame: how large, and how far from the middle (in the frame's pixels).</summary>
internal sealed record PicturePlace(PictureFit Fit, double Zoom, double X, double Y)
{
    /// <summary>Where the whole picture lands. It always covers the frame, or is inside it, in each direction.</summary>
    public Rectangle In(Size picture, Size frame)
    {
        double wide = frame.Width / (double)picture.Width, high = frame.Height / (double)picture.Height;
        var (scaleX, scaleY) = Fit switch { PictureFit.Fill => (Math.Max(wide, high), Math.Max(wide, high)), PictureFit.Fit => (Math.Min(wide, high), Math.Min(wide, high)), _ => (wide, high) };
        var width = Math.Max(1, (int)Math.Round(picture.Width * scaleX * Zoom));
        var height = Math.Max(1, (int)Math.Round(picture.Height * scaleY * Zoom));
        return new Rectangle(At(frame.Width, width, X), At(frame.Height, height, Y), width, height);

        static int At(int frame, int size, double offset)
        {
            var free = frame - size;
            return Math.Clamp((int)Math.Floor(free / 2.0 + offset), Math.Min(0, free), Math.Max(0, free));
        }
    }
}

/// <summary>Reads pictures and fits them into a frame with ffmpeg, in a temporary folder of its own.</summary>
internal sealed class PictureConverter : IDisposable
{
    private const int MaxSide = 4096;
    private readonly TempFolder temp = new();
    private (string File, Size Size, bool Alpha)? source;

    internal string Folder => temp.Folder;

    /// <summary>Converts a picture (or a video's first one) to a PNG. Later cuts are made from it.</summary>
    /// <exception cref="InvalidDataException">There is no picture that can be read.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public Bitmap Load(string path, CancellationToken cancel)
    {
        var png = temp.NewFile(".png");
        string? unpacked = null;
        Bitmap? picture = null;
        try
        {
            var from = Path.GetFullPath(path);
            if (Path.GetExtension(path).Equals(".ico", StringComparison.OrdinalIgnoreCase)) from = unpacked = Unpack(from);
            // Larger ones only cost time here.
            Ffmpeg.Run("picture", cancel, "-i", from, "-map", "0:v:0", "-frames:v", "1",
                "-vf", $"scale=w='min({MaxSide},iw)':h='min({MaxSide},ih)':force_original_aspect_ratio=decrease:flags=lanczos", "-pix_fmt", "rgba", "-update", "1", png);
            if (!File.Exists(png)) throw new InvalidDataException("There is no picture in this file.");
            using (var read = new MemoryStream(File.ReadAllBytes(png)))
            using (var image = new Bitmap(read))
                picture = image.Clone(new Rectangle(Point.Empty, image.Size), PixelFormat.Format32bppArgb);
            cancel.ThrowIfCancellationRequested();
            if (source is { } old) TempFolder.Delete(old.File);
            source = (png, picture.Size, HasAlpha(picture));
            return picture;
        }
        catch (Exception e)
        {
            picture?.Dispose();
            TempFolder.Delete(png);
            if (e is ArgumentException or ExternalException) throw new InvalidDataException("The picture can't be read.");
            throw;
        }
        finally { if (unpacked is not null) TempFolder.Delete(unpacked); }
    }

    /// <summary>Scales the loaded picture and cuts the frame out of it. Transparent where there is no picture, unless there is a background.</summary>
    public Bitmap Cut(PicturePlace place, Size frame, Color? background, CancellationToken cancel)
    {
        var from = source ?? throw new InvalidOperationException();
        var all = place.In(from.Size, frame);
        var part = Rectangle.Intersect(all, new Rectangle(Point.Empty, frame));
        var filters = new List<string> { "format=gbrap16" };
        if (all.Size != from.Size)
        {
            // Otherwise the hidden color of transparent pixels would show at the edges.
            if (from.Alpha) filters.Add("premultiply=inplace=1");
            filters.Add($"scale={all.Width}:{all.Height}:flags=lanczos+accurate_rnd+full_chroma_int");
            if (from.Alpha) filters.Add("unpremultiply=inplace=1");
        }
        else filters[0] = "format=gbrap";
        filters.Add($"crop={part.Width}:{part.Height}:{part.X - all.X}:{part.Y - all.Y}:exact=1");
        var raw = temp.NewFile(".bgra");
        try
        {
            Ffmpeg.Run("picture", cancel, "-i", from.File, "-vf", string.Join(',', filters), "-frames:v", "1", "-pix_fmt", "bgra", "-f", "rawvideo", raw);
            var pixels = File.ReadAllBytes(raw);
            if (pixels.Length != part.Width * part.Height * 4) throw new InvalidDataException("ffmpeg made a picture of another size.");
            var result = new Bitmap(frame.Width, frame.Height, PixelFormat.Format32bppArgb);
            try
            {
                var locked = result.LockBits(new Rectangle(Point.Empty, frame), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
                try
                {
                    for (var y = 0; y < part.Height; y++) Marshal.Copy(pixels, y * part.Width * 4, locked.Scan0 + (part.Y + y) * locked.Stride + part.X * 4, part.Width * 4);
                    if (background is { } color) Flatten(locked, frame, color);
                }
                finally { result.UnlockBits(locked); }
                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
        }
        finally { TempFolder.Delete(raw); }
    }

    // Puts the picture on a background color, so that nothing of it is transparent.
    private static void Flatten(BitmapData locked, Size frame, Color color)
    {
        var row = new byte[frame.Width * 4];
        byte[] under = [color.B, color.G, color.R];
        for (var y = 0; y < frame.Height; y++)
        {
            Marshal.Copy(locked.Scan0 + y * locked.Stride, row, 0, row.Length);
            for (var x = 0; x < row.Length; x += 4)
            {
                int alpha = row[x + 3];
                for (var c = 0; c < 3; c++) row[x + c] = (byte)((row[x + c] * alpha + under[c] * (255 - alpha) + 127) / 255);
                row[x + 3] = 255;
            }
            Marshal.Copy(row, 0, locked.Scan0 + y * locked.Stride, row.Length);
        }
    }

    public static bool HasAlpha(Bitmap picture)
    {
        var locked = picture.LockBits(new Rectangle(Point.Empty, picture.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var row = new int[picture.Width];
            for (var y = 0; y < picture.Height; y++)
            {
                Marshal.Copy(locked.Scan0 + y * locked.Stride, row, 0, row.Length);
                foreach (var pixel in row) if (pixel >>> 24 != 255) return true;
            }
            return false;
        }
        finally { picture.UnlockBits(locked); }
    }

    // An icon file has several sizes, and ffmpeg ignores the mask older ones have. Windows takes care of that.
    private string Unpack(string path)
    {
        var data = File.ReadAllBytes(path);
        var best = (Index: -1, Side: 0, Bits: 0);
        var count = data.Length < 6 || BinaryPrimitives.ReadUInt32LittleEndian(data) != 0x00010000 ? 0 : BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4));
        for (var i = 0; i < count && 22 + i * 16 <= data.Length; i++)
        {
            var entry = data.AsSpan(6 + i * 16, 16);
            var side = entry[0] == 0 ? 256 : entry[0];
            int bits = BinaryPrimitives.ReadUInt16LittleEndian(entry[6..]);
            // The icon's own size is best, then the next larger one, then the largest.
            static int Rank(int s) => s == 128 ? int.MaxValue : s > 128 ? 100000 - s : s;
            if (best.Index < 0 || (Rank(side), bits).CompareTo((Rank(best.Side), best.Bits)) > 0) best = (i, side, bits);
        }
        if (best.Index < 0) throw new InvalidDataException("This isn't an icon file.");
        var chosen = data.AsSpan(6 + best.Index * 16, 16);
        long length = BinaryPrimitives.ReadUInt32LittleEndian(chosen[8..]), offset = BinaryPrimitives.ReadUInt32LittleEndian(chosen[12..]);
        if (length < 8 || offset + length > data.Length) throw new InvalidDataException("The icon file is damaged.");
        var image = data.AsSpan((int)offset, (int)length);
        var png = temp.NewFile(".png");
        if (image[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10]))
        {
            File.WriteAllBytes(png, image);
            return png;
        }
        byte[] single = [0, 0, 1, 0, 1, 0, .. chosen[..12], 22, 0, 0, 0, .. image];
        using var icon = new Icon(new MemoryStream(single));
        using var bitmap = icon.ToBitmap();
        bitmap.Save(png, ImageFormat.Png);
        return png;
    }

    public void Dispose() => temp.Dispose();
}
