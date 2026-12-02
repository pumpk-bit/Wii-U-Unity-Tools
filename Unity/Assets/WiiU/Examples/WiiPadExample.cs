using System.Text;
using UnityEngine;

// How to use PadPlugin (WiiPad): Wii U Pro Controller and Classic Controller input.
//
// Unity's own Wii Remote API remaps these controllers' buttons and drops some of them (Down, Left, Right, Home, the
// stick clicks). WiiPad reads them as the hardware reports them.
//
// Setup: add this component to any GameObject, build for Wii U, and connect a Pro or Classic Controller.
// It moves this GameObject with the left stick and prints what each controller is doing. In the editor
// WiiPad.Available is false and every controller reads as "None".
public class WiiPadExample : MonoBehaviour
{
    public float Speed = 3f;

    readonly StringBuilder text = new StringBuilder();
    static readonly WiiPad.Button[] Buttons = (WiiPad.Button[])System.Enum.GetValues(typeof(WiiPad.Button));

    void Update()
    {
        // ---- Step 1: is there anything to read? -----------------------------------------------------------------
        // Available is false without the plugin (the editor, a missing .rpl). Then nothing below does anything.
        if (!WiiPad.Available) return;

        // ---- Step 2: buttons -------------------------------------------------------------------------------------
        // Channel 0..3 is the controller's player number. IsTriggered = pressed this frame, IsPressed = held,
        // IsReleased = let go this frame. The Any* versions check all four channels.
        if (WiiPad.AnyTriggered(WiiPad.Button.A))
            Debug.Log("WiiPadExample: A pressed");
        if (WiiPad.IsPressed(0, WiiPad.Button.ZL) && WiiPad.IsTriggered(0, WiiPad.Button.ZR))
            Debug.Log("WiiPadExample: ZR pressed while ZL is held, on controller 1");

        // ---- Step 3: sticks --------------------------------------------------------------------------------------
        // -1..1 on each axis, up is +y. Add your own dead zone: sticks rarely rest at exactly 0.
        Vector2 stick = WiiPad.AnyLeftStick();
        if (stick.magnitude > 0.15f)
            transform.Translate(new Vector3(stick.x, stick.y, 0f) * Speed * Time.deltaTime);

        // ---- Step 4: which controller is it? ----------------------------------------------------------------------
        // Kind tells a Pro Controller from a Classic Controller (only Pro Controllers have stick clicks).
        text.Length = 0;
        for (int ch = 0; ch < WiiPad.Channels; ch++)
        {
            WiiPad.Device kind = WiiPad.Kind(ch);
            text.Append("Controller ").Append(ch + 1).Append(": ").Append(kind);
            if (kind != WiiPad.Device.None)
            {
                text.Append("   buttons");
                AppendPressed(ch);
                text.AppendFormat("   left ({0:0.00}, {1:0.00})  right ({2:0.00}, {3:0.00})",
                    WiiPad.LeftStick(ch).x, WiiPad.LeftStick(ch).y, WiiPad.RightStick(ch).x, WiiPad.RightStick(ch).y);
            }
            text.Append('\n');
        }
    }

    // The names of the held buttons, e.g. " A ZR Down". The button list is read once (Enum.GetValues allocates).
    void AppendPressed(int ch)
    {
        bool any = false;
        foreach (WiiPad.Button b in Buttons)
            if (WiiPad.IsPressed(ch, b)) { text.Append(' ').Append(b); any = true; }
        if (!any) text.Append(" -");
    }

    void OnGUI()
    {
        GUILayout.Label(WiiPad.Available ? text.ToString() : "WiiPad: PadPlugin isn't available here (Wii U only)");
    }
}
