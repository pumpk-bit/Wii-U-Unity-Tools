using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace WiiUUnityTools;

/// <summary>Shows a picture on a checkerboard, so that transparent parts can be seen.</summary>
internal class PictureCanvas : Control
{
    private Image? picture;

    public PictureCanvas()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        Font = new Font("Segoe UI", 9);
        ForeColor = MainForm.Muted;
    }

    /// <summary>Not disposed here.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Image? Picture
    {
        get => picture;
        set { picture = value; PictureChanged(); Invalidate(); }
    }

    /// <summary>Shown when there is no picture.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Empty { get; set; } = "";

    protected virtual void PictureChanged() { }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (picture is null)
        {
            g.Clear(Theme.Pick(Color.FromArgb(241, 245, 249), Color.FromArgb(28, 31, 37)));
            TextRenderer.DrawText(g, Empty, Font, ClientRectangle, ForeColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            return;
        }
        g.Clear(Color.White);
        using (var gray = new SolidBrush(Color.FromArgb(221, 226, 234)))
            for (var y = 0; y < Height; y += 8)
                for (var x = y / 8 % 2 * 8; x < Width; x += 16) g.FillRectangle(gray, x, y, 8, 8);
        Draw(g, picture);
    }

    protected virtual void Draw(Graphics g, Image image) => g.DrawImage(image, ClientRectangle);
}

/// <summary>The frame a picture is put into. The picture can be dragged, and zoomed with the wheel.</summary>
internal sealed class FrameCanvas : PictureCanvas
{
    private readonly Size frame;
    private Point last;

    public FrameCanvas(Size frame)
    {
        this.frame = frame;
        Cursor = Cursors.Hand;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public PicturePlace? Place { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color? Background { get; set; }

    /// <summary>It was clicked while there was no picture.</summary>
    public event Action? EmptyClicked;
    /// <summary>The picture was dragged by this much of the frame's pixels.</summary>
    public event Action<double, double>? Dragged;
    /// <summary>The wheel was turned by this many steps.</summary>
    public event Action<int>? Zoomed;

    // Quickly, while something changes; ffmpeg makes the real one.
    protected override void Draw(Graphics g, Image image)
    {
        if (Background is { } color) g.Clear(color);
        if (Place is null) return;
        var at = Place.In(image.Size, frame);
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        float scaleX = Width / (float)frame.Width, scaleY = Height / (float)frame.Height;
        g.DrawImage(image, new RectangleF(at.X * scaleX, at.Y * scaleY, at.Width * scaleX, at.Height * scaleY));
    }

    protected override void PictureChanged() => Cursor = Picture is null ? Cursors.Hand : Cursors.SizeAll;

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button == MouseButtons.Left && Picture is null) EmptyClicked?.Invoke();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        last = e.Location;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (e.Button != MouseButtons.Left || e.Location == last || Width == 0 || Height == 0) return;
        Dragged?.Invoke((e.X - last.X) * frame.Width / (double)Width, (e.Y - last.Y) * frame.Height / (double)Height);
        last = e.Location;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (e is HandledMouseEventArgs handled) handled.Handled = true;
        Zoomed?.Invoke(Math.Sign(e.Delta));
    }
}
