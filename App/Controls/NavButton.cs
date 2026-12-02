using System.Drawing.Drawing2D;

namespace WiiUUnityTools;

/// <summary>A page in the sidebar.</summary>
internal sealed class NavButton : Button
{
    /// <summary>Where the text begins, also that of the group labels.</summary>
    public const int TextLeft = 12;

    private bool selected, under;

    public NavButton(string text)
    {
        Text = text;
        Height = 34;
        Margin = new Padding(0, 0, 0, 2);
        Font = new Font("Segoe UI Semibold", 9.5f);
        Cursor = Cursors.Hand;
        // Dark mode draws standard buttons itself, over OnPaint.
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Selected
    {
        get => selected;
        set
        {
            if (selected == value) return;
            selected = value;
            Invalidate();
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        under = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        under = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(MainForm.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var all = new Rectangle(0, 0, Width - 1, Height - 1);
        if (selected || under)
        {
            using var path = new GraphicsPath();
            path.AddRoundedRectangle(all, new Size(8, 8));
            using var back = new SolidBrush(selected ? MainForm.BlueSoft : MainForm.Canvas);
            g.FillPath(back, path);
        }
        if (selected)
        {
            using var mark = new GraphicsPath();
            mark.AddRoundedRectangle(new Rectangle(0, 9, 3, Height - 19), new Size(3, 3));
            using var blue = new SolidBrush(MainForm.Blue);
            g.FillPath(blue, mark);
        }
        TextRenderer.DrawText(g, Text, Font, new Rectangle(TextLeft, 0, Width - TextLeft - 4, Height), selected ? MainForm.Blue : MainForm.Ink,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        // Only for who moves with the keyboard.
        if (Focused && ShowFocusCues && !selected) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(all, -2, -2));
    }
}
