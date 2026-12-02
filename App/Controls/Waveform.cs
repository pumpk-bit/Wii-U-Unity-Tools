using System.ComponentModel;

namespace WiiUUnityTools;

/// <summary>Draws a sound, with the used part, the loop point and where it is playing.</summary>
internal sealed class Waveform : Control
{
    private const int Buckets = 2048;
    private static Color Back => Theme.Pick(Color.FromArgb(241, 245, 249), Color.FromArgb(28, 31, 37));
    private static Color Used => Theme.Pick(Color.FromArgb(219, 234, 254), Color.FromArgb(30, 52, 96));
    private static Color Dim => Theme.Pick(Color.FromArgb(176, 187, 203), Color.FromArgb(92, 102, 118));
    private static Color LoopColor => Ui.Warning;

    private (short Low, short High)[] peaks = [];
    private int frames;
    private (int Start, int Length) part;
    private int loop = -1;
    private int cursor = -1;

    public Waveform()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        Dock = DockStyle.Fill;
        Margin = new Padding(0, 4, 0, 6);
        Font = new Font("Segoe UI", 9);
        ForeColor = MainForm.Muted;
        menu.Opening += (_, e) => e.Cancel = !FillMenu();
    }

    /// <summary>What the right button can do where it was clicked.</summary>
    private bool FillMenu()
    {
        menu.Items.Clear();
        if (frames == 0) return false;
        var at = menuFrame;
        if (Seeked is not null) menu.Items.Add("Play from here", null, (_, _) => Seeked?.Invoke(at));
        if (CanPick)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new ToolStripSeparator());
            var end = part.Start + part.Length;
            menu.Items.Add("Start here", null, (_, _) => Trimmed?.Invoke(at, Math.Max(end, at + 1), true)).Enabled = Trimmed is not null;
            menu.Items.Add("End here", null, (_, _) => Trimmed?.Invoke(part.Start, at, false)).Enabled = Trimmed is not null && at > part.Start;
            menu.Items.Add("Loop from here", null, (_, _) => LoopPicked?.Invoke(at)).Enabled = LoopPicked is not null && at >= part.Start && at < end;
        }
        return menu.Items.Count > 0;
    }

    /// <summary>Shown when there is no sound.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Empty { get; set; } = "";

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool CanPick { get; set { field = value; ShowCursor(); } }

    /// <summary>Whether it can be clicked while there is no sound.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool CanChoose { get; set { field = value; ShowCursor(); } }

    /// <summary>It was clicked while there was no sound.</summary>
    public event Action? EmptyClicked;
    /// <summary>The user clicked or dragged to this frame.</summary>
    public event Action<int>? Picked;
    /// <summary>Clicked where it should play from: anywhere while it plays, and always when nothing can be picked. In frames of the whole sound.</summary>
    public event Action<int>? Seeked;
    /// <summary>Double-clicked where the loop should start, its line dragged, or chosen in the menu. In frames of the whole sound.</summary>
    public event Action<int>? LoopPicked;
    /// <summary>An edge of the used part was dragged, or set in the menu: its start and end, and whether the start is what moved.</summary>
    public event Action<int, int, bool>? Trimmed;

    private enum Drag { None, Seek, Pick, Body, StartEdge, EndEdge, Loop }
    private const int Grip = 6;     // pixels from an edge or the loop line that take hold of it
    private Drag dragging;
    private int downX, startAtDown, endAtDown;
    private readonly ContextMenuStrip menu = new();
    private int menuFrame;

    public void Show(Sound? sound)
    {
        frames = sound?.Frames ?? 0;
        peaks = new (short, short)[Math.Min(Buckets, frames)];
        for (var b = 0; b < peaks.Length; b++)
        {
            short low = short.MaxValue, high = short.MinValue;
            var end = (int)((b + 1L) * frames / peaks.Length) * 2;
            for (var i = (int)((long)b * frames / peaks.Length) * 2; i < end; i++)
            {
                low = Math.Min(low, sound!.Samples[i]);
                high = Math.Max(high, sound.Samples[i]);
            }
            peaks[b] = (low, high);
        }
        part = (0, frames);
        loop = cursor = -1;
        ShowCursor();
        Invalidate();
    }

    private void ShowCursor(int x = -1) => Cursor = frames == 0 ? CanChoose ? Cursors.Hand : Cursors.Default
        : (dragging == Drag.None ? Under(x) : dragging) switch
        {
            Drag.StartEdge or Drag.EndEdge or Drag.Loop => Cursors.SizeWE,
            Drag.Body => Cursors.SizeAll,
            Drag.Seek => Cursors.Hand,
            Drag.Pick => Cursors.IBeam,
            _ => Cursors.Default,
        };

    /// <summary>What a press at x would take hold of.</summary>
    private Drag Under(int x)
    {
        if (frames == 0 || x < 0) return CanPick ? Drag.Pick : Seeked is not null ? Drag.Seek : Drag.None;
        if (CanPick)
        {
            float left = X(part.Start), right = X(part.Start + part.Length);
            // The nearest of the lines that are close enough.
            var near = new List<(float Distance, Drag What)>();
            if (loop >= 0 && LoopPicked is not null) near.Add((Math.Abs(x - X(loop)), Drag.Loop));
            if (Trimmed is not null) { near.Add((Math.Abs(x - left), Drag.StartEdge)); near.Add((Math.Abs(x - right), Drag.EndEdge)); }
            if (near.Where(n => n.Distance <= Grip).OrderBy(n => n.Distance).FirstOrDefault() is { What: not Drag.None } line) return line.What;
            var inside = x > left && x < right;
            if (cursor >= 0 && Seeked is not null) return Drag.Seek;
            return inside ? Drag.Body : Drag.Pick;
        }
        return Seeked is not null ? Drag.Seek : Drag.None;
    }

    /// <param name="loopAt">In frames of the whole sound; -1 for none.</param>
    public void Mark(int start, int length, int loopAt)
    {
        part = (start, length);
        loop = loopAt;
        Invalidate();
    }

    public void Play(int frame)
    {
        if (cursor == frame) return;
        var started = cursor < 0 != frame < 0;
        cursor = frame;
        if (started) ShowCursor();
        Invalidate();
    }

    private float X(int frame) => frames == 0 ? 0 : frame / (float)frames * Width;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Back);
        if (frames == 0)
        {
            TextRenderer.DrawText(g, Empty, Font, ClientRectangle, ForeColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            return;
        }
        float left = X(part.Start), right = X(part.Start + part.Length);
        using (var used = new SolidBrush(Used)) g.FillRectangle(used, left, 0, Math.Max(1, right - left), Height);
        var middle = Height / 2f;
        using (var on = new Pen(MainForm.Blue))
        using (var off = new Pen(Dim))
        {
            for (var x = 0; x < Width; x++)
            {
                var first = Math.Min(peaks.Length - 1, (int)((long)x * peaks.Length / Width));
                var last = Math.Clamp((int)((x + 1L) * peaks.Length / Width) - 1, first, peaks.Length - 1);
                short low = short.MaxValue, high = short.MinValue;
                for (var b = first; b <= last; b++)
                {
                    low = Math.Min(low, peaks[b].Low);
                    high = Math.Max(high, peaks[b].High);
                }
                g.DrawLine(x >= left && x < right ? on : off, x, middle - high / 32768f * (middle - 2), x, middle - low / 32768f * (middle - 2) + 1);
            }
        }
        if (loop >= 0)
        {
            using var pen = new Pen(LoopColor) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
            var x = Math.Min(X(loop), Width - 1);
            g.DrawLine(pen, x, 0, x, Height);
            var size = TextRenderer.MeasureText("loop", Font);
            TextRenderer.DrawText(g, "loop", Font, new Point((int)(x + size.Width > Width ? x - size.Width : x + 1), 1), LoopColor);
        }
        if (cursor >= 0)
        {
            using var pen = new Pen(MainForm.Ink);
            g.DrawLine(pen, X(cursor), 0, X(cursor), Height);
        }
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button == MouseButtons.Left && frames == 0 && CanChoose) EmptyClicked?.Invoke();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Right)
        {
            menuFrame = FrameAt(e.X);
            menu.Show(this, e.Location);
            return;
        }
        dragging = Drag.None;
        // The second press of a double-click only sets the loop.
        if (e.Button != MouseButtons.Left || frames == 0 || e.Clicks > 1) return;
        dragging = Under(e.X);
        (downX, startAtDown, endAtDown) = (e.X, part.Start, part.Start + part.Length);
        switch (dragging)
        {
            case Drag.Seek: Seeked?.Invoke(FrameAt(e.X)); break;
            case Drag.Pick: Picked?.Invoke(FrameAt(e.X)); break;
        }
        ShowCursor(e.X);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!Capture || dragging == Drag.None)
        {
            if (dragging == Drag.None) ShowCursor(e.X);
            return;
        }
        var frame = FrameAt(e.X);
        var moved = (int)((e.X - downX) / (double)Math.Max(1, Width) * frames);
        switch (dragging)
        {
            case Drag.Pick: Picked?.Invoke(frame); break;
            case Drag.Body: if (e.X != downX) Picked?.Invoke(Math.Clamp(startAtDown + moved, 0, Math.Max(0, frames - (endAtDown - startAtDown)))); break;
            case Drag.StartEdge: Trimmed?.Invoke(Math.Min(frame, endAtDown - 1), endAtDown, true); break;
            case Drag.EndEdge: Trimmed?.Invoke(startAtDown, Math.Max(frame, startAtDown + 1), false); break;
            case Drag.Loop: LoopPicked?.Invoke(Math.Clamp(frame, part.Start, Math.Max(part.Start, part.Start + part.Length - 1))); break;
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        dragging = Drag.None;
        ShowCursor(e.X);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (dragging == Drag.None) ShowCursor();
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        // Inside the used part only: outside, the first click has moved the part.
        if (CanPick && frames > 0 && e.Button == MouseButtons.Left && FrameAt(e.X) is var at && at >= part.Start && at < part.Start + part.Length) LoopPicked?.Invoke(at);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) menu.Dispose();
        base.Dispose(disposing);
    }

    private int FrameAt(int x) => (int)(Math.Clamp(x / (double)Math.Max(1, Width), 0, 1) * frames);
}
