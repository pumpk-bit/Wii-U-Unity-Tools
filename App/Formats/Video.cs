using System.Globalization;
using System.Text.Json;

namespace WiiUUnityTools;

/// <summary>What is in a video file.</summary>
internal sealed record VideoInfo(string Format, string Codec, int Width, int Height, double Seconds, long Size, string? Audio)
{
    /// <summary>
    /// Why it must be converted, or null when it's as the videos of Nintendo's manuals, which are H.264 High 4.2 with 720 x 404
    /// and 60 frames, and AAC; nothing known to work is bigger.
    /// </summary>
    public string? Problem { get; init; }

    public bool IsReady => Problem is null;

    /// <summary>The transfer of an HDR video, whose colors a converted one would be gray with: smpte2084 (HDR10) or arib-std-b67 (HLG).</summary>
    public string? Hdr { get; init; }

    /// <summary>The colors are of a TV later than the Wii U's.</summary>
    public bool IsWide { get; init; }

    /// <summary>Its colors mean something only in Dolby's own way.</summary>
    public bool IsDolby { get; init; }

    public string Matrix { get; init; } = "";
    public bool IsFullRange { get; init; }

    public string Describe() => $"{(int)Seconds / 60}:{(int)Seconds % 60:00} · {Width} × {Height} · {Codec.ToUpperInvariant()}{(Audio is null ? ", no sound" : " + " + Audio.ToUpperInvariant())} · {Ui.ShowSize(Size)}";
}

/// <summary>Videos for XHTML manuals.</summary>
internal static class Video
{
    public const int MostWidth = 854, MostHeight = 480;
    private const int MadeWidth = 720;
    // Twice what converted ones have at most.
    private const long MostBits = 3_000_000;
    public static readonly string[] Types = [".mp4", ".m4v", ".mov", ".mkv", ".webm", ".avi", ".wmv", ".mpg", ".mpeg", ".flv", ".ts", ".3gp", ".ogv"];
    public const string Filter = "Videos|*.mp4;*.m4v;*.mov;*.mkv;*.webm;*.avi;*.wmv;*.mpg;*.mpeg;*.flv;*.ts;*.3gp;*.ogv|All files|*.*";

    public static bool IsVideo(string file) => Types.Contains(Path.GetExtension(file).ToLowerInvariant());

    /// <exception cref="InvalidDataException">It isn't a video, or ffprobe is missing; the message is for the user.</exception>
    public static VideoInfo Read(string file, CancellationToken cancel)
    {
        if (!File.Exists(file)) throw new InvalidDataException("The video isn't there.");
        var said = Ffmpeg.Probe(cancel, "-show_streams", "-show_format", "-of", "json", "-i", file);
        JsonDocument json;
        try { json = JsonDocument.Parse(said); }
        catch (JsonException e) { throw new InvalidDataException("ffprobe's description of the video can't be read.", e); }
        using var document = json;
        var root = document.RootElement;
        static string Text(JsonElement of, string name) => of.TryGetProperty(name, out var value) ? value.ToString() : "";
        static double Number(string text)
        {
            var parts = text.Split('/');
            return double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && (parts.Length < 2 || double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d != 0 && (n /= d) >= 0) ? n : 0;
        }
        var streams = root.TryGetProperty("streams", out var all) && all.ValueKind == JsonValueKind.Array ? all.EnumerateArray().ToArray() : [];
        // A cover picture isn't a video.
        var video = streams.FirstOrDefault(s => Text(s, "codec_type") == "video" && !(s.TryGetProperty("disposition", out var d) && Text(d, "attached_pic") == "1"));
        if (video.ValueKind == JsonValueKind.Undefined) throw new InvalidDataException("There is no video in this file.");
        var sound = streams.FirstOrDefault(s => Text(s, "codec_type") == "audio");
        if (!root.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.Object) throw new InvalidDataException("ffprobe can't tell what kind of file this is.");
        var sides = video.TryGetProperty("side_data_list", out var side) && side.ValueKind == JsonValueKind.Array ? side.EnumerateArray().ToArray() : [];
        var turned = sides.Any(s => s.TryGetProperty("rotation", out _));
        var brand = format.TryGetProperty("tags", out var tags) ? Text(tags, "major_brand").Trim() : "";
        var transfer = Text(video, "color_transfer");
        var hdr = transfer is "smpte2084" or "arib-std-b67" ? transfer : null;
        var wide = Text(video, "color_primaries") == "bt2020" || Text(video, "color_space").StartsWith("bt2020", StringComparison.Ordinal);
        var dolby = hdr is null && sides.Any(s => Text(s, "dv_profile") == "5");
        int width = (int)Number(Text(video, "width")), height = (int)Number(Text(video, "height"));
        double rate = Number(Text(video, "r_frame_rate")), seconds = Number(Text(format, "duration")), level = Number(Text(video, "level"));
        var size = new FileInfo(file).Length;
        var codec = Text(video, "codec_name");
        var audio = sound.ValueKind == JsonValueKind.Undefined ? null : Text(sound, "codec_name");
        var problem =
            hdr is not null || dolby ? "HDR" :
            codec != "h264" ? $"{codec.ToUpperInvariant()} instead of H.264" :
            !Text(format, "format_name").Contains("mp4", StringComparison.Ordinal) || brand == "qt" ? "not an MP4 file" :
            Text(video, "codec_tag_string") is not ("avc1" or "") ? "not an MP4 file as players expect it" :
            Text(video, "profile") is not ("Constrained Baseline" or "Baseline" or "Main" or "High") || level is <= 0 or > 42 ? "a profile or level that's too high" :
            Text(video, "pix_fmt") != "yuv420p" || Text(video, "color_range") == "pc" || wide ? "other colors than usual" :
            width > MostWidth || height > MostHeight ? $"more than {MostWidth} × {MostHeight}" :
            width % 2 != 0 || height % 2 != 0 ? "an odd size" :
            Text(video, "sample_aspect_ratio") is not ("1:1" or "0:1" or "") ? "pixels that aren't square" :
            turned ? "rotated" :
            Text(video, "field_order") is not ("progressive" or "unknown" or "") ? "interlaced" :
            rate is <= 0 or >= 61 ? "more than 60 frames a second" :
            audio is not (null or "aac") ? $"{audio.ToUpperInvariant()} sound instead of AAC" :
            audio is not null && Text(sound, "profile") is not ("LC" or "") ? "a kind of AAC other than LC" :
            audio is not null && Number(Text(sound, "channels")) is < 1 or > 2 ? "more than two sound channels" :
            audio is not null && Number(Text(sound, "sample_rate")) is < 8000 or > 48000 ? "a sound rate outside 8 to 48 kHz" :
            streams.Length > (audio is null ? 1 : 2) ? "more than one video and one sound track" :
            seconds > 0 && size * 8 / seconds > MostBits ? $"{size * 8 / seconds / 1e6:0.0} Mbit/s, more than {MostBits / 1_000_000}" :
            null;
        return new(Text(format, "format_name"), codec, width, height, seconds, size, audio) { Problem = problem, Hdr = hdr, IsWide = wide, IsDolby = dolby, Matrix = Text(video, "color_space"), IsFullRange = Text(video, "color_range") == "pc" };
    }

    /// <summary>Writes it as Nintendo's manuals have theirs.</summary>
    /// <exception cref="InvalidDataException">It can't be converted; the message is for the user.</exception>
    public static void Convert(string file, string to, CancellationToken cancel)
    {
        var info = Read(file, cancel);
        if (info.IsDolby) throw new InvalidDataException("This video has Dolby Vision colors (profile 5), which can't be converted. Use an SDR or HDR10 version of it.");
        // Smaller first: the colors are slow. Then HDR's light, as far as it goes, into the range of an SDR screen.
        var range = info.IsFullRange ? "full" : "limited";
        var colors = info.Hdr is { } hdr
            ? $",zscale=tin={hdr}:min={(info.Matrix.StartsWith("bt2020", StringComparison.Ordinal) ? info.Matrix : "bt2020nc")}:pin=bt2020:rin={range}:t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=limited,sidedata=mode=delete:type=MASTERING_DISPLAY_METADATA,sidedata=mode=delete:type=CONTENT_LIGHT_LEVEL"
            : info.IsWide ? $",zscale=min={(info.Matrix.StartsWith("bt2020", StringComparison.Ordinal) ? info.Matrix : "bt2020nc")}:pin=bt2020:tin=bt2020-10:rin={range}:p=bt709:t=bt709:m=bt709:r=limited"
            : "";
        try
        {
            Ffmpeg.Run("video", cancel,
                "-i", file, "-map", "0:V:0", "-map", "0:a:0?", "-vf", $"bwdif=mode=send_frame:deint=interlaced,fps=fps=min(60\\,source_fps),scale=w=min({MadeWidth}\\,iw*sar):h=min({MostHeight}\\,ih):force_original_aspect_ratio=decrease:force_divisible_by=2:flags=lanczos{(info.IsFullRange && colors == "" ? ":out_range=limited" : "")},setsar=1{colors},format=yuv420p",
                "-c:v", "libx264", "-profile:v", "high", "-level:v", "4.2", "-preset", "slow", "-crf", "22", "-maxrate", "1500k", "-bufsize", "3000k",
                "-c:a", "aac", "-b:a", "128k", "-ar", "48000", "-ac", "2", "-map_metadata", "-1", "-map_chapters", "-1", "-movflags", "+faststart", to);
        }
        catch (InvalidDataException e) when (colors != "" && e.Message.Contains("zscale", StringComparison.Ordinal)) { throw new InvalidDataException("This ffmpeg can't convert HDR videos, as it was built without zscale. The build that winget install Gyan.FFmpeg installs has it."); }
    }

    /// <summary>A picture of it for before it plays, not from the very beginning, which often is black.</summary>
    public static void Poster(string file, double seconds, string to, CancellationToken cancel) => Ffmpeg.Run("video", cancel,
        "-ss", Math.Min(2, seconds / 5).ToString("0.###", CultureInfo.InvariantCulture), "-i", file, "-frames:v", "1", "-vf", "format=yuvj420p", "-q:v", "3", "-map_metadata", "-1", to);

    /// <summary>Plays the videos of the editor's pages. For the console's browser, so old JavaScript; as in Nintendo's manuals, only one video exists at a time.</summary>
    public const string Player = """
        (function () {
            'use strict';
            var now = null;

            function add(to, name, className) {
                var element = document.createElement(name);
                if (className) element.className = className;
                to.appendChild(element);
                return element;
            }

            function stop() {
                if (!now) return;
                var old = now;
                now = null;
                clearInterval(old.timer);
                try { old.video.pause(); } catch (e) { }
                old.box.removeChild(old.video);
                old.box.removeChild(old.bar);
                old.box.className = 'video';
            }

            function toggle() {
                if (now.video.paused) now.video.play();
                else now.video.pause();
            }

            function start(box) {
                stop();
                // The console's browser crashes at load() and play() of a video without any attribute: it looks for data-youtube-id in a list that isn't there.
                var video = add(box, 'video', 'movie');
                var bar = add(box, 'div', 'controls');
                var sign = add(bar, 'span', 'sign');
                var line = add(bar, 'div', 'line');
                var done = add(line, 'div', 'done');
                // The console shows no controls of its own, so a video that may fill the screen has a button for it.
                // As in Super Mario Maker's and Paper Mario Color Splash's manuals, the console's browser shows the video
                // on its own and takes it back itself. Where that can't be done, the video fills the page instead.
                if (box.getAttribute('data-full')) {
                    var full = add(bar, 'span', 'full');
                    line.style.right = '62px';
                    full.addEventListener('click', function (e) {
                        e.stopPropagation();
                        if (box.className === 'video playing' && video.webkitRequestFullscreen) {
                            try { video.webkitRequestFullscreen(); return; } catch (x) { }
                        }
                        box.className = box.className === 'video playing' ? 'video playing whole-screen' : 'video playing';
                    }, false);
                }
                // On the console they're files beside the manual: which of the places has it depends on where the game is.
                var places = box.getAttribute('data-video').split(' ');
                var mine = now = { box: box, video: video, bar: bar, timer: 0 };
                function fail() {
                    if (now !== mine) return;
                    stop();
                    box.className = 'video failed';
                }
                function show() {
                    sign.className = video.paused ? 'sign' : 'sign pause';
                    if (video.duration) done.style.width = 100 * video.currentTime / video.duration + '%';
                }
                video.addEventListener('error', fail, false);
                video.addEventListener('ended', function () { if (now === mine) stop(); }, false);
                bar.addEventListener('click', function (e) {
                    e.stopPropagation();
                    var area = line.getBoundingClientRect();
                    if (e.clientX < area.left - 8 || !video.duration) toggle();
                    else try { video.currentTime = Math.max(0, Math.min(1, (e.clientX - area.left) / area.width)) * video.duration; } catch (x) { }
                    show();
                }, false);
                mine.timer = setInterval(show, 200);
                box.className = 'video playing';
                for (var i = 0; i < places.length; i++) {
                    var source = add(video, 'source');
                    if (i === places.length - 1) source.addEventListener('error', fail, false);
                    source.src = places[i];
                }
                video.load();
                video.play();
            }

            function ready(box) {
                function press() {
                    if (now && now.box === box) toggle();
                    else start(box);
                }
                box.addEventListener('click', press, false);
                box.addEventListener('keyup', function (e) { if (e.keyCode === 13) press(); }, false);
            }

            document.addEventListener('DOMContentLoaded', function () {
                var boxes = document.querySelectorAll('.video');
                for (var i = 0; i < boxes.length; i++) ready(boxes[i]);
            }, false);
        })();

        """;
}
