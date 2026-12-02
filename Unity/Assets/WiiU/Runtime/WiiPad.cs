using System;
using System.Runtime.InteropServices;
using UnityEngine;

// The Wii U Pro Controller and Classic Controller, read through RPL/PadPlugin (Assets/Plugins/WiiU/PadPlugin.rpl).
//
// Unity's Remote.Access(ch).state.pro / .classic hands out remapped bits (A arrives as Home, R as Up, ZL as A, ...)
// and drops Down, Left, Right, the stick clicks and Home altogether. PadPlugin reads WPAD directly, so these are the buttons the hardware gives.
//
//   WiiPad.IsPressed(ch, WiiPad.Button.A)     held down
//   WiiPad.IsTriggered(ch, WiiPad.Button.A)   pressed this frame
//   WiiPad.Kind(ch)                           Pro, Classic or None (a Wii Remote alone, nothing connected)
//   WiiPad.LeftStick(ch) / RightStick(ch)     -1..1, up is +y
// The state is read once per frame, on first use. Without the plugin (the editor, other platforms, a missing .rpl)
// Available is false and every controller reads as None.
#pragma warning disable 0169, 0414, 0649 // fields only used in the Wii U build
public static class WiiPad
{
    // WPAD_UC_* / WPAD_CL_* bits (cafe/pads/wpad/wpad.h); Classic Controllers have no stick clicks.
    [Flags]
    public enum Button : uint
    {
        Up = 0x1, Left = 0x2, ZR = 0x4, X = 0x8, A = 0x10, Y = 0x20, B = 0x40, ZL = 0x80,
        R = 0x200, Plus = 0x400, Home = 0x800, Minus = 0x1000, L = 0x2000, Down = 0x4000, Right = 0x8000,
        StickR = 0x10000, StickL = 0x20000,
    }

    public enum Device { None, Pro, Classic }

    public const int Channels = 4;
    const int DevUrcc = 31;        // WPAD_DEV_URCC
    const int DevClassic = 2;      // WPAD_DEV_CLASSIC
    const int FmtUrcc = 22;        // WPAD_FMT_URCC
    const int FmtClassicFirst = 6; // WPAD_FMT_CLASSIC .. WPAD_FMT_CLASSIC_ACC_DPD
    const int FmtClassicLast = 8;

#if UNITY_WIIU && !UNITY_EDITOR
    [DllImport("PadPlugin")] private static extern int Pad_Read(int chan, int[] info, float[] sticks);
    static bool available = true;
#else
    static bool available = false;
#endif

    static int readFrame = -1;
    static readonly uint[] hold = new uint[Channels], last = new uint[Channels];
    static readonly Device[] kind = new Device[Channels];
    static readonly int[] format = new int[Channels];
    static readonly Vector2[] left = new Vector2[Channels], right = new Vector2[Channels];
    static readonly int[] info = new int[4];
    static readonly float[] sticks = new float[4];

    public static bool Available { get { return available; } }

    public static Device Kind(int ch) { Read(); return Valid(ch) ? kind[ch] : Device.None; }
    // WPAD_FMT_* the channel is on (22 Pro, 6-8 Classic), for logs. PadPlugin sets it to match the controller.
    public static int Format(int ch) { Read(); return Valid(ch) ? format[ch] : 0; }
    public static uint Hold(int ch) { Read(); return Valid(ch) ? hold[ch] : 0u; }
    public static uint Triggered(int ch) { Read(); return Valid(ch) ? hold[ch] & ~last[ch] : 0u; }
    public static uint Released(int ch) { Read(); return Valid(ch) ? last[ch] & ~hold[ch] : 0u; }
    public static bool IsPressed(int ch, Button b) { return (Hold(ch) & (uint)b) != 0; }
    public static bool IsTriggered(int ch, Button b) { return (Triggered(ch) & (uint)b) != 0; }
    public static bool IsReleased(int ch, Button b) { return (Released(ch) & (uint)b) != 0; }
    public static Vector2 LeftStick(int ch) { Read(); return Valid(ch) ? left[ch] : Vector2.zero; }
    public static Vector2 RightStick(int ch) { Read(); return Valid(ch) ? right[ch] : Vector2.zero; }

    // Any Pro / Classic Controller (every channel).
    public static bool AnyPressed(Button b)
    {
        for (int ch = 0; ch < Channels; ch++) if (IsPressed(ch, b)) return true;
        return false;
    }

    public static bool AnyTriggered(Button b)
    {
        for (int ch = 0; ch < Channels; ch++) if (IsTriggered(ch, b)) return true;
        return false;
    }

    // The first connected controller's stick (zero without one).
    public static Vector2 AnyLeftStick()
    {
        for (int ch = 0; ch < Channels; ch++) if (Kind(ch) != Device.None) return LeftStick(ch);
        return Vector2.zero;
    }

    public static Vector2 AnyRightStick()
    {
        for (int ch = 0; ch < Channels; ch++) if (Kind(ch) != Device.None) return RightStick(ch);
        return Vector2.zero;
    }

    static bool Valid(int ch) { return ch >= 0 && ch < Channels; }

    static void Read()
    {
        if (!available || readFrame == Time.frameCount) return;
        readFrame = Time.frameCount;
#if UNITY_WIIU && !UNITY_EDITOR
        for (int ch = 0; ch < Channels; ch++)
        {
            last[ch] = hold[ch];
            int err;
            try
            {
                err = Pad_Read(ch, info, sticks);
            }
            catch (Exception e)   // DllNotFoundException / EntryPointNotFoundException: no PadPlugin.rpl
            {
                Debug.LogError("WiiPad: PadPlugin can't be used (" + e.GetType().Name + ": " + e.Message + "); Pro / Classic Controllers are off");
                available = false;
                for (int c = 0; c < Channels; c++) { hold[c] = last[c] = 0; kind[c] = Device.None; }
                return;
            }
            Device d = Device.None;
            if (err == 0)
            {
                if (info[0] == DevUrcc || info[1] == FmtUrcc) d = Device.Pro;
                else if (info[0] == DevClassic || (info[1] >= FmtClassicFirst && info[1] <= FmtClassicLast)) d = Device.Classic;
            }
            kind[ch] = d;
            format[ch] = err == 0 ? info[1] : 0;
            if (d == Device.None)
            {
                hold[ch] = 0;
                left[ch] = right[ch] = Vector2.zero;
                continue;
            }
            hold[ch] = (uint)info[2];
            left[ch] = new Vector2(sticks[0], sticks[1]);
            right[ch] = new Vector2(sticks[2], sticks[3]);
        }
#endif
    }
}
