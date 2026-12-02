using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;

namespace WiiUUnityTools;

/// <summary>
/// Plays a boot movie inside the app, as large as it fits in whole pixels: ffmpeg decodes it, from where it should start,
/// and the frames are shown at the movie's rate. A click plays or pauses it; a click on the bar below goes there.
/// </summary>
internal sealed class MoviePlayer : Control
{
    private const int BarHeight = 22;

    private string? file;
    private int width, height, frames;
    private double rate = 30000 / 1001.0;
    private Bitmap? shown;
    private int at;                 // the frame shown
    private Process? decoder;
    private Thread? reader;
    private volatile bool stopping;
    private int run;                // which playing the frames that arrive are from

    public MoviePlayer()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        Font = new Font("Segoe UI", 9);
        ForeColor = MainForm.Muted;
        Cursor = Cursors.Hand;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Empty { get; set; } = "";

    public bool Playing => decoder is not null;

    /// <summary>Shows a movie's first frame, or nothing.</summary>
    public void Show(string? movie, MovieInfo? info)
    {
        Stop();
        file = movie;
        (width, height, frames) = info is null ? (0, 0, 0) : (info.Width, info.Height, info.Frames);
        rate = info is { Rate: > 0 } ? info.Rate : 30000 / 1001.0;
        at = 0;
        SetFrame(null);
        if (file is not null && width > 0 && height > 0) Decode(0, play: false);
        Invalidate();
    }

    public void PlayOrPause()
    {
        if (file is null || width <= 0) return;
        if (Playing) Stop();
        else Decode(at >= frames - 1 ? 0 : at, play: true);
    }

    public void Stop()
    {
        run++;
        stopping = true;
        try { decoder?.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
        reader?.Join(1000);
        decoder?.Dispose();
        decoder = null;
        reader = null;
        stopping = false;
        Invalidate();
    }

    // From that frame on: all of them at the movie's rate, or only that one.
    private void Decode(int from, bool play)
    {
        Stop();
        if (AppPaths.Ffmpeg("ffmpeg") is not { } tool) return;
        var start = new ProcessStartInfo(tool) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = false };
        foreach (var argument in (string[])["-v", "quiet", "-nostdin", "-f", "h264", "-i", file!, "-vf", $"select=gte(n\\,{from})", "-fps_mode", "passthrough",
            .. play ? (string[])[] : ["-frames:v", "1"], "-pix_fmt", "bgra", "-f", "rawvideo", "-"]) start.ArgumentList.Add(argument);
        var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (Win32Exception)
        {
            process.Dispose();
            return;
        }
        var mine = run;
        if (play) decoder = process;
        var size = width * height * 4;
        var thread = new Thread(() =>
        {
            var output = process.StandardOutput.BaseStream;
            var clock = Stopwatch.StartNew();
            for (var n = 0; !stopping; n++)
            {
                var pixels = new byte[size];
                if (output.ReadAtLeast(pixels, size, throwOnEndOfStream: false) < size) break;
                if (play && TimeSpan.FromSeconds(n / rate) - clock.Elapsed is { Ticks: > 0 } wait) Thread.Sleep(wait);
                if (stopping) break;
                var frame = from + n;
                try { BeginInvoke(() => { if (run == mine) Show(pixels, frame); }); }
                catch (InvalidOperationException) { break; }
            }
            if (!play)
            {
                process.Dispose();
                return;
            }
            try { BeginInvoke(() => { if (run == mine) Stop(); }); }
            catch (InvalidOperationException) { }
        }) { IsBackground = true, Name = "Boot movie" };
        if (play) reader = thread;
        thread.Start();
        Invalidate();
    }

    private void Show(byte[] pixels, int frame)
    {
        var image = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        var locked = image.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        for (var y = 0; y < height; y++) Marshal.Copy(pixels, y * width * 4, locked.Scan0 + y * locked.Stride, width * 4);
        image.UnlockBits(locked);
        // Fully opaque, whatever ffmpeg put in the alpha.
        at = frame;
        SetFrame(image, opaque: true);
        Invalidate();
    }

    private void SetFrame(Bitmap? image, bool opaque = false)
    {
        var old = shown;
        shown = image;
        if (image is not null && opaque)
        {
            var locked = image.LockBits(new Rectangle(Point.Empty, image.Size), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            var bytes = new byte[locked.Stride * image.Height];
            Marshal.Copy(locked.Scan0, bytes, 0, bytes.Length);
            for (var i = 3; i < bytes.Length; i += 4) bytes[i] = 255;
            Marshal.Copy(bytes, 0, locked.Scan0, bytes.Length);
            image.UnlockBits(locked);
        }
        old?.Dispose();
    }

    private Rectangle Picture
    {
        get
        {
            var room = new Rectangle(0, 0, Width, Math.Max(1, Height - BarHeight));
            if (width <= 0 || height <= 0) return room;
            // Whole pixels when it fits at least once, so it stays sharp.
            double scale = Math.Min(room.Width / (double)width, room.Height / (double)height);
            if (scale >= 1) scale = Math.Floor(scale);
            int w = (int)(width * scale), h = (int)(height * scale);
            return new Rectangle((room.Width - w) / 2, (room.Height - h) / 2, w, h);
        }
    }

    private Rectangle Bar => new(0, Height - BarHeight, Width, BarHeight);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Pick(Color.FromArgb(241, 245, 249), Color.FromArgb(28, 31, 37)));
        if (file is null || shown is null)
        {
            TextRenderer.DrawText(g, file is null ? Empty : "", Font, ClientRectangle, ForeColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            return;
        }
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
        g.DrawImage(shown, Picture);
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Default;
        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Default;

        var bar = Bar;
        var line = new Rectangle(bar.X + 28, bar.Y + bar.Height / 2 - 2, Math.Max(1, bar.Width - 28 - 90), 4);
        using (var back = new SolidBrush(MainForm.Line)) g.FillRectangle(back, line);
        using (var done = new SolidBrush(MainForm.Blue)) g.FillRectangle(done, line with { Width = frames > 1 ? (int)(line.Width * at / (double)(frames - 1)) : 0 });
        // A triangle to play, two bars to pause.
        using (var sign = new SolidBrush(MainForm.Ink))
        {
            int x = bar.X + 8, y = bar.Y + bar.Height / 2;
            if (Playing)
            {
                g.FillRectangle(sign, x, y - 6, 4, 12);
                g.FillRectangle(sign, x + 7, y - 6, 4, 12);
            }
            else g.FillPolygon(sign, new Point[] { new(x, y - 6), new(x, y + 6), new(x + 11, y) });
        }
        var time = $"{(at / rate).ToString("0.0", CultureInfo.CurrentCulture)} / {(frames / rate).ToString("0.0", CultureInfo.CurrentCulture)} s";
        TextRenderer.DrawText(g, time, Font, new Rectangle(bar.Right - 86, bar.Y, 86, bar.Height), ForeColor, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (file is null || width <= 0) return;
        var line = new Rectangle(28, Height - BarHeight, Math.Max(1, Width - 28 - 90), BarHeight);
        if (!line.Contains(e.Location) || frames <= 1)
        {
            PlayOrPause();
            return;
        }
        var frame = (int)Math.Round(Math.Clamp((e.X - line.X) / (double)line.Width, 0, 1) * (frames - 1));
        Decode(frame, play: Playing);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Stop();
            shown?.Dispose();
            shown = null;
        }
        base.Dispose(disposing);
    }
}
