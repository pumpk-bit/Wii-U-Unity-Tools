using System.Globalization;
using System.Text.Json;

namespace WiiUUnityTools;

/// <summary>What is in a bootMovie.h264.</summary>
internal sealed record MovieInfo(int Width, int Height, int Frames, double Rate, long Size)
{
    public double Seconds => Rate > 0 ? Frames / Rate : 0;

    /// <summary>Why the Wii U Menu would refuse it or crash, or null.</summary>
    public string? Problem =>
        Size > BootMovie.MostBytes ? $"{Size:N0} bytes; at most {BootMovie.MostBytes:N0} fit (error 157-9999)" :
        Width != BootMovie.Width || Height != BootMovie.Height ? $"{Width} × {Height}; only {BootMovie.Width} × {BootMovie.Height} plays, others crash the Wii U Menu" :
        null;

    /// <summary>Worth knowing, but it works.</summary>
    public string? Note => Seconds > BootMovie.LongSeconds ? $"the game only starts when it's over, after {Seconds:0} s" : null;

    public string Describe() => $"{Width} × {Height} · {Seconds.ToString("0.#", CultureInfo.CurrentCulture)} s · {Size:N0} bytes";
}

/// <summary>
/// The boot movie (on the TV) and logo (at the top of the GamePad) the Wii U Menu shows while the game starts. The SDK doesn't document
/// the limits: the Wii U Menu reads each into a buffer as large as the SDK's own file, so a larger one gives error 157-9999;
/// a movie of another size than the SDK's, or an RLE-compressed logo, crashes the Wii U Menu. It waits for the movie to end.
/// </summary>
internal static class BootMovie
{
    public const int Width = 256, Height = 128;
    public const long MostBytes = 80_696;
    public const int LogoWidth = 170, LogoHeight = 42;
    public const long LogoMostBytes = 28_604;
    public const double LongSeconds = 10, MostSeconds = 60;
    // As the SDK's: 29.97 frames a second.
    private const string Rate = "30000/1001";
    // Some room below the limit.
    private const long Aim = 78_000;

    /// <summary>Why the Wii U Menu would refuse a logo or crash, or null.</summary>
    public static string? LogoProblem(byte[] data, int width, int height) =>
        data.Length > 2 && data[2] == 10 ? "RLE-compressed, which crashes the Wii U Menu" :
        data.Length > LogoMostBytes ? $"{data.Length:N0} bytes; at most {LogoMostBytes:N0} fit (error 157-9999)" :
        width > LogoWidth || height > LogoHeight ? $"larger than {LogoWidth} × {LogoHeight}" :
        null;

    /// <exception cref="InvalidDataException">It isn't an H.264 movie, or ffprobe is missing; the message is for the user.</exception>
    public static MovieInfo Read(string file, CancellationToken cancel)
    {
        var size = new FileInfo(file).Length;
        var said = Ffmpeg.Probe(cancel, "-f", "h264", "-count_packets", "-select_streams", "v:0", "-show_entries", "stream=codec_name,width,height,nb_read_packets,r_frame_rate", "-of", "json", "-i", file);
        using var json = Parse(said);
        var root = json.RootElement;
        var streams = root.TryGetProperty("streams", out var all) && all.ValueKind == JsonValueKind.Array ? all.EnumerateArray().ToArray() : [];
        if (streams.Length == 0 || Text(streams[0], "codec_name") != "h264") throw new InvalidDataException("Not an H.264 movie");
        var video = streams[0];
        var parts = Text(video, "r_frame_rate").Split('/');
        // A raw stream's rate is its timing's ticks, two a frame; without timing ffprobe says 25, and the SDK's is 29.97.
        var ticks = parts.Length == 2 && double.TryParse(parts[0], CultureInfo.InvariantCulture, out var n) && double.TryParse(parts[1], CultureInfo.InvariantCulture, out var d) && d > 0 ? n / d : 0;
        var rate = ticks is 0 or 25 ? 30000 / 1001.0 : ticks / 2;
        return new((int)Number(video, "width"), (int)Number(video, "height"), (int)Number(video, "nb_read_packets"), rate, size);

        static JsonDocument Parse(string text)
        {
            try { return JsonDocument.Parse(text); }
            catch (JsonException e) { throw new InvalidDataException("ffprobe's description of the movie can't be read.", e); }
        }
        static string Text(JsonElement of, string name) => of.TryGetProperty(name, out var value) ? value.ToString() : "";
        static double Number(JsonElement of, string name) => double.TryParse(Text(of, name), CultureInfo.InvariantCulture, out var value) ? value : 0;
    }

    /// <summary>
    /// Makes a boot movie of a part of any video: 256 × 128 at 29.97 frames a second, H.264 High as the SDK's, without sound,
    /// in two passes at the bitrate that fits it in the buffer. Longer ones look rougher.
    /// </summary>
    /// <param name="fill">Fills the frame and cuts off what is too much; otherwise the whole picture, with black around it.</param>
    /// <exception cref="InvalidDataException">It can't be converted; the message is for the user.</exception>
    public static byte[] Convert(string file, double start, double seconds, bool fill, TempFolder temp, CancellationToken cancel)
    {
        if (seconds is <= 0 or > MostSeconds) throw new InvalidDataException($"The length must be at most {MostSeconds} s.");
        var frames = Math.Max(1, (int)Math.Round(seconds * 30000 / 1001));
        var scale = fill
            ? $"scale={Width}:{Height}:force_original_aspect_ratio=increase:flags=lanczos,crop={Width}:{Height}"
            : $"scale={Width}:{Height}:force_original_aspect_ratio=decrease:flags=lanczos,pad={Width}:{Height}:-1:-1:black";
        var log = temp.NewFile("");
        var to = temp.NewFile(".h264");
        var kbps = Aim * 8 / seconds / 1000 * 0.9;
        try
        {
            var smallest = Array.Empty<byte>();
            for (var attempt = 0; attempt < 6; attempt++)
            {
                string[] common =
                [
                    "-ss", Number(start), "-i", file, "-map", "0:V:0", "-frames:v", frames.ToString(CultureInfo.InvariantCulture),
                    "-vf", $"fps={Rate},{scale},setsar=1,format=yuv420p",
                    "-c:v", "libx264", "-profile:v", "high", "-b:v", Number(kbps) + "k",
                    "-x264-params", "ref=3:bframes=3:b-pyramid=normal:keyint=300:min-keyint=25", "-passlogfile", log, "-an", "-map_metadata", "-1",
                ];
                Ffmpeg.Run("video", cancel, [.. common, "-pass", "1", "-f", "null", "-"]);
                Ffmpeg.Run("video", cancel, [.. common, "-pass", "2", "-f", "h264", to]);
                var data = File.ReadAllBytes(to);
                if (data.Length <= Aim) return data;
                if (smallest.Length == 0 || data.Length < smallest.Length) smallest = data;
                kbps *= Aim / (double)data.Length * 0.9;
            }
            // Above the aim but still within the limit is good enough.
            if (smallest.Length is > 0 and <= (int)MostBytes) return smallest;
            throw new InvalidDataException($"The movie can't be made smaller than {MostBytes:N0} bytes. Make it shorter.");
        }
        finally
        {
            TempFolder.Delete(to);
            foreach (var pass in Directory.EnumerateFiles(temp.Folder, Path.GetFileName(log) + "-*")) TempFolder.Delete(pass);
        }
    }

    /// <summary>One picture of it, from the middle.</summary>
    public static Bitmap Poster(string file, double seconds, TempFolder temp, CancellationToken cancel)
    {
        var png = temp.NewFile(".png");
        try
        {
            Ffmpeg.Run("video", cancel, "-f", "h264", "-i", file, "-vf", $"select=gte(t\\,{Number(seconds / 2)}),scale={Width * 2}:{Height * 2}:flags=neighbor", "-frames:v", "1", "-update", "1", png);
            if (!File.Exists(png)) throw new InvalidDataException("There is no picture in the movie.");
            using var read = new MemoryStream(File.ReadAllBytes(png));
            using var image = new Bitmap(read);
            return new Bitmap(image);
        }
        finally { TempFolder.Delete(png); }
    }

    /// <summary>An MP4 of it, which Windows' players play.</summary>
    public static void Playable(string file, string to, CancellationToken cancel) =>
        Ffmpeg.Run("video", cancel, "-r", Rate, "-f", "h264", "-i", file, "-c", "copy", "-movflags", "+faststart", to);

    private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
