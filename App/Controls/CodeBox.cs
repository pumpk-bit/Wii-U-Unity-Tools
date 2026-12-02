using System.Runtime.InteropServices;

namespace WiiUUnityTools;

/// <summary>
/// A text box for code without word wrap. The mouse wheel scrolls sideways when there is nothing to scroll up and
/// down (a short file with long lines, as in a large window), and always with Shift held.
/// </summary>
internal sealed class CodeBox : RichTextBox
{
    private const int WheelMessage = 0x020A, HorizontalScroll = 0x0114, LineLeft = 0, LineRight = 1;
    private const int Horizontal = 0, Vertical = 1;
    private const int Style = -16, HorizontalBar = 0x00100000, VerticalBar = 0x00200000; // GWL_STYLE, WS_HSCROLL, WS_VSCROLL

    private int wheel; // what is left of the wheel's turns, for fine-grained wheels

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WheelMessage && !WordWrap && (ModifierKeys.HasFlag(Keys.Shift) || !CanScroll(Vertical)) && CanScroll(Horizontal))
        {
            wheel += (short)((long)m.WParam >> 16);
            // As many lines as a vertical scroll would move, sideways.
            for (; Math.Abs(wheel) >= SystemInformation.MouseWheelScrollDelta; wheel -= Math.Sign(wheel) * SystemInformation.MouseWheelScrollDelta)
                for (var i = 0; i < Math.Max(1, SystemInformation.MouseWheelScrollLines); i++)
                    SendMessage(Handle, HorizontalScroll, wheel > 0 ? LineLeft : LineRight, 0);
            m.Result = 0;
            return;
        }
        base.WndProc(ref m);
    }

    // Whether Windows shows the scroll bar. The ranges alone can be a few pixels larger than the page when there is
    // nothing to scroll, and then the wheel would go to a bar that isn't there.
    private bool CanScroll(int bar) => (GetWindowLong(Handle, Style) & (bar == Vertical ? VerticalBar : HorizontalBar)) != 0;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, int message, nint first, nint second);
}
