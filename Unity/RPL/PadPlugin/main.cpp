#include <cafe/os.h>
#include <cafe/pads/wpad/wpad.h>

/*
PadPlugin: the Wii U Pro Controller / Classic Controller buttons as the hardware gives them.
C# side: Assets/WiiU/Runtime/WiiPad.cs.

Unity's Remote.Access(ch).state.pro / .classic hands out remapped bits (A arrives as Home, R as Up, ...) and drops
some buttons altogether (Down, Left, Right, the stick clicks, Home). This reads WPAD directly. WPADRead only copies
the latest status, so it takes nothing away from Unity's own KPADRead. Call it from one thread (it uses one buffer).

int Pad_Read(chan, out, sticks)
    chan    0-3
    out     int[4]: [0] device (WPAD_DEV_*: 31 Pro Controller, 2 Classic, 0 Wii Remote, ...)
                    [1] data format (WPAD_FMT_*: 22 Pro, 6-8 Classic)
                    [2] Pro / Classic buttons, WPAD_UC_* / WPAD_CL_* bits (the same layout below 0x10000):
                        Up 0x1, Left 0x2, ZR 0x4, X 0x8, A 0x10, Y 0x20, B 0x40, ZL 0x80, R 0x200, Plus 0x400,
                        Home 0x800, Minus 0x1000, L 0x2000, Down 0x4000, Right 0x8000, (Pro) StickR 0x10000, StickL 0x20000
                    [3] the Wii Remote's own buttons (WPAD_BUTTON_*)
    sticks  float[4]: left x, y, right x, y in -1..1 (Pro and Classic; 0 otherwise)
    returns WPAD_ERR_* (0 = connected and read; out / sticks are zeroed otherwise)
*/

static u8 s_status[512] __attribute__((aligned(32)));   // bigger than any WPAD*Status
static s32 s_lastSet[WPAD_MAX_CONTROLLERS] = { 1, 1, 1, 1 };   // the last WPADSetDataFormat result (logged on change)

static float Axis(s16 v, float half)
{
    float f = v / half;
    return f > 1.0f ? 1.0f : (f < -1.0f ? -1.0f : f);
}

extern "C" {

int rpl_entry(void* handle, int reason)
{
    OSReport("PLUGIN: PadPlugin. handle:%p, reason:%d\n", handle, reason);
    return 0;
}

int Pad_Read(int chan, int* out, float* sticks)
{
    if (out) out[0] = out[1] = out[2] = out[3] = 0;
    if (sticks) sticks[0] = sticks[1] = sticks[2] = sticks[3] = 0.0f;
    if (chan < 0 || chan >= WPAD_MAX_CONTROLLERS || !out) return WPAD_ERR_NO_CONTROLLER;

    u32 type = 0;
    s32 err = WPADProbe(chan, &type);
    if (err != WPAD_ERR_NONE) return err;

    // The data format decides which buttons WPAD (and KPAD, so Unity too) reports. Nothing guarantees it is set to the
    // Pro / Classic format (a Pro Controller left on the Wii Remote format reports Wii Remote bits: A = 0x800,
    // X = 0x200, ...), so it is set here when it doesn't match the controller.
    u32 fmt = WPADGetDataFormat(chan);
    u32 want = fmt;
    if (type == WPAD_DEV_URCC) want = WPAD_FMT_URCC;
    else if (type == WPAD_DEV_CLASSIC && (fmt < WPAD_FMT_CLASSIC || fmt > WPAD_FMT_CLASSIC_ACC_DPD)) want = WPAD_FMT_CLASSIC;
    if (want != fmt)
    {
        s32 set = WPADSetDataFormat(chan, want);
        if (set != s_lastSet[chan])
            OSReport("PLUGIN: PadPlugin channel %d: device %u was on format %u, set to %u (%d)\n", chan, type, fmt, want, set);
        s_lastSet[chan] = set;
        fmt = WPADGetDataFormat(chan);
    }
    WPADRead(chan, s_status);
    WPADStatus* core = (WPADStatus*)s_status;
    if (core->err != WPAD_ERR_NONE) return core->err;

    out[0] = (int)type;
    out[1] = (int)fmt;
    out[3] = core->button;

    if (type == WPAD_DEV_URCC || fmt == WPAD_FMT_URCC)
    {
        WPADUCStatus* uc = (WPADUCStatus*)s_status;
        out[2] = (int)uc->ucButton;
        if (sticks)
        {
            const float half = WPAD_UC_STICK_RESO / 2;
            sticks[0] = Axis(uc->ucLStickX, half);
            sticks[1] = Axis(uc->ucLStickY, half);
            sticks[2] = Axis(uc->ucRStickX, half);
            sticks[3] = Axis(uc->ucRStickY, half);
        }
    }
    else if (type == WPAD_DEV_CLASSIC || fmt == WPAD_FMT_CLASSIC || fmt == WPAD_FMT_CLASSIC_ACC || fmt == WPAD_FMT_CLASSIC_ACC_DPD)
    {
        WPADCLStatus* cl = (WPADCLStatus*)s_status;
        out[2] = cl->clButton;
        if (sticks)
        {
            const float half = WPAD_CL_STICK_RESO / 2;
            sticks[0] = Axis(cl->clLStickX, half);
            sticks[1] = Axis(cl->clLStickY, half);
            sticks[2] = Axis(cl->clRStickX, half);
            sticks[3] = Axis(cl->clRStickY, half);
        }
    }
    return WPAD_ERR_NONE;
}

}
