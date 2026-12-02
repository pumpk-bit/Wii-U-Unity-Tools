using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WiiUUnityTools;

/// <summary>Pictures as ffmpeg makes them for a manual, each only once.</summary>
internal sealed class PictureCache : IDisposable
{
    /// <param name="File">A GIF isn't kept in memory: it's that file as it is.</param>
    public sealed record Made(byte[] Data, Size Size, string Extension, string? File = null)
    {
        /// <param name="link">No copy: it must only be read.</param>
        public void Write(string to, bool link = false)
        {
            if (File is null) System.IO.File.WriteAllBytes(to, Data);
            else Place(File, to, link);
        }
    }

    /// <summary>A copy of a file, or another name of it on the disk, which takes no time.</summary>
    /// <param name="link">No copy: it must only be read.</param>
    public static void Place(string file, string to, bool link)
    {
        // A read-only one couldn't be deleted afterwards, and its other name has the same attributes.
        var locked = (File.GetAttributes(file) & FileAttributes.ReadOnly) != 0;
        if (link && !locked && CreateHardLink(to, file, 0)) return;
        File.Copy(file, to, overwrite: true);
        if (locked) File.SetAttributes(to, FileAttributes.Normal);
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string to, string file, nint security);

    private readonly TempFolder folder = new();
    private readonly Dictionary<(string, DateTime, int, int, bool), Made> made = [];
    private readonly Lock gate = new();

    /// <summary>A JPEG as the e-Manual app's: baseline, 4:2:0, with even sizes.</summary>
    /// <param name="width">0: the picture's own, if it isn't more than the most.</param>
    public Made Jpeg(string file, int width, int most, CancellationToken cancel) => Make(file, width, most, jpeg: true, cancel);

    /// <summary>A JPEG, or a PNG when the file can have transparent parts.</summary>
    public Made Web(string file, int width, int most, CancellationToken cancel) =>
        Path.GetExtension(file).Equals(".gif", StringComparison.OrdinalIgnoreCase) ? Gif(file, width, most, cancel) : Make(file, width, most, Path.GetExtension(file).ToLowerInvariant() is ".jpg" or ".jpeg", cancel);

    /// <summary>As it is: it may be animated, and the browser scales it.</summary>
    private Made Gif(string file, int width, int most, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (!File.Exists(file)) throw new InvalidDataException("The picture isn't there.");
        var key = (file, File.GetLastWriteTimeUtc(file), width, most, false);
        lock (gate)
        {
            if (made.TryGetValue(key, out var old)) return old;
            try
            {
                using var image = Image.FromStream(new MemoryStream(File.ReadAllBytes(file)));
                var wide = Math.Min(width > 0 ? width : image.Width, most);
                return made[key] = new([], new Size(wide, Math.Max(1, (int)Math.Round(image.Height * (double)wide / image.Width))), ".gif", file);
            }
            catch (ArgumentException) { throw new InvalidDataException("The picture can't be read."); }
        }
    }

    private Made Make(string file, int width, int most, bool jpeg, CancellationToken cancel)
    {
        if (!File.Exists(file)) throw new InvalidDataException("The picture isn't there.");
        var key = (file, File.GetLastWriteTimeUtc(file), width, most, jpeg);
        // One after the other: several languages often have the same pictures.
        lock (gate)
        {
            if (made.TryGetValue(key, out var old)) return old;
            var output = folder.NewFile(jpeg ? ".jpg" : ".png");
            try
            {
                var wide = width > 0 ? Math.Min(width, most).ToString(CultureInfo.InvariantCulture) : $"min({most}\\,iw)";
                var scale = jpeg ? $"scale=w=trunc({wide}/2)*2:h=-2:flags=lanczos" : $"scale=w={wide}:h=-1:flags=lanczos";
                // What is transparent gets white: a JPEG can't have it.
                if (jpeg) Ffmpeg.Run("picture", cancel, "-i", file, "-frames:v", "1", "-filter_complex", $"[0:v]{scale},format=rgba,split[a][b];[b]drawbox=c=white:t=fill:replace=1[w];[w][a]overlay=format=auto,format=yuvj420p", "-q:v", "2", "-map_metadata", "-1", output);
                else Ffmpeg.Run("picture", cancel, "-i", file, "-frames:v", "1", "-vf", scale, "-pix_fmt", "rgba", output);
                var data = File.ReadAllBytes(output);
                using var image = Image.FromStream(new MemoryStream(data));
                return made[key] = new(data, image.Size, jpeg ? ".jpg" : ".png");
            }
            catch (ArgumentException) { throw new InvalidDataException("ffmpeg made a picture that can't be read."); }
            finally { TempFolder.Delete(output); }
        }
    }

    public void Dispose() => folder.Dispose();
}
