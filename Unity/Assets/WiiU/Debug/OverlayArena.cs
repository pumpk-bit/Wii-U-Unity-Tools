using System;
using System.Runtime.InteropServices;
using UnityEngine;

// The overlay arena and thread pinning on Wii U, through RPL/OverlayArenaPlugin
// (Assets/Plugins/WiiU/OverlayArenaPlugin.rpl).
//
// Overlay arena: 448 MB of extra memory at 0xA0000000 that a title can borrow. The installed cos.xml needs
// overlay_arena = 1 (Assets/WiiU/Editor/WiiUOverlayArenaCosPatch.cs adds it). It isn't managed memory: copy bytes in
// and out with Write / Read. The OS takes it away when the title leaves the foreground (HOME, POWER): block HOME while
// it's in use (WiiU.Core.homeMenuEnabled = false), and check IsEnabled before touching it after a return.
// RPL/OverlayArenaPlugin/OVERLAY_ARENA.md explains how it behaves and how to use it safely.
//
//   OverlayArena.Enable()                     turn it on: Address / Size
//   OverlayArena.Write(offset, bytes) / Read  copy data in and out
//
// Threads: a Cafe thread stays on the core that created it, so a C# worker thread shares Unity's main core.
// PinThread moves another thread (it has to be asleep); SetCurrentPriority sets the calling thread's priority.
//
//   OverlayArena.CurrentCore / CurrentPriority   the calling thread
//   OverlayArena.CurrentThread                   the calling thread's handle, for PinThread from another thread
//
// Elsewhere (the editor) Available is false and nothing is enabled.
public static class OverlayArena
{
#if UNITY_WIIU && !UNITY_EDITOR
    [DllImport("OverlayArenaPlugin")] static extern int OverlayArena_HasExports();
    [DllImport("OverlayArenaPlugin")] static extern int OverlayArena_IsEnabled();
    [DllImport("OverlayArenaPlugin")] static extern int OverlayArena_Enable(int plain, out uint addr, out uint size, out uint error);
    [DllImport("OverlayArenaPlugin")] static extern int Thread_Info();
    [DllImport("OverlayArenaPlugin")] static extern uint Thread_Self();
    [DllImport("OverlayArenaPlugin")] static extern int Thread_PinThread(uint thread, int core, int priority);
    [DllImport("OverlayArenaPlugin")] static extern int Thread_Pin(int core, int priority);

    static bool tried, available;
#endif

    // The arena while it's on (0 otherwise).
    public static uint Address { get; private set; }
    public static uint Size { get; private set; }
    // The OS's error code from the last Enable (0 = none).
    public static uint LastError { get; private set; }

    // True when the plugin is loaded and the OS has the overlay arena calls.
    public static bool Available
    {
        get
        {
#if UNITY_WIIU && !UNITY_EDITOR
            if (!tried)
            {
                tried = true;
                try { available = (OverlayArena_HasExports() & 6) == 6; }   // the timeout Enable and IsEnabled
                catch (Exception e) { Debug.LogWarning("OverlayArena: no OverlayArenaPlugin (" + e.GetType().Name + ")"); }
            }
            return available;
#else
            return false;
#endif
        }
    }

    // On right now. Goes false when the title leaves the foreground: Enable again on return.
    public static bool IsEnabled
    {
        get
        {
#if UNITY_WIIU && !UNITY_EDITOR
            bool on = Available && OverlayArena_IsEnabled() == 1;
#else
            bool on = false;
#endif
            if (!on) { Address = 0; Size = 0; }
            return on;
        }
    }

    // Turns the arena on (waits up to 5 s for an overlay app to close). True = Address / Size are set.
    // Fails without overlay_arena in cos.xml: LastError has the OS's code then.
    public static bool Enable()
    {
#if UNITY_WIIU && !UNITY_EDITOR
        if (!Available) return false;
        uint addr, size, error;
        bool ok = OverlayArena_Enable(0, out addr, out size, out error) == 1 && size != 0;
        LastError = error;
        Address = ok ? addr : 0;
        Size = ok ? size : 0;
        if (!ok) Debug.LogWarning("OverlayArena: Enable failed, error 0x" + error.ToString("x8") + " (overlay_arena in cos.xml?)");
        return ok;
#else
        return false;
#endif
    }

    // Copies `count` bytes from `data` to the arena at `offset`. False when it's off or the range doesn't fit.
    public static bool Write(uint offset, byte[] data, int index, int count)
    {
        if (!InRange(offset, count) || index < 0 || index + count > data.Length) return false;
        Marshal.Copy(data, index, Pointer(offset), count);
        return true;
    }

    // Copies `count` bytes from the arena at `offset` into `data`. False when it's off or the range doesn't fit.
    public static bool Read(uint offset, byte[] data, int index, int count)
    {
        if (!InRange(offset, count) || index < 0 || index + count > data.Length) return false;
        Marshal.Copy(Pointer(offset), data, index, count);
        return true;
    }

    static bool InRange(uint offset, int count)
    {
        return count >= 0 && IsEnabled && Size != 0 && offset <= Size && (uint)count <= Size - offset;
    }

    static IntPtr Pointer(uint offset)
    {
        return new IntPtr(unchecked((int)(Address + offset)));   // 32-bit addresses
    }

    // ------------------------------------------------------------------ threads

    // The calling thread's core (0..2), or -1 without the plugin.
    public static int CurrentCore
    {
        get
        {
#if UNITY_WIIU && !UNITY_EDITOR
            try { return Thread_Info() >> 8; } catch (Exception) { return -1; }
#else
            return -1;
#endif
        }
    }

    // The calling thread's priority (0 highest .. 31 lowest), or -1 without the plugin.
    public static int CurrentPriority
    {
        get
        {
#if UNITY_WIIU && !UNITY_EDITOR
            try { return Thread_Info() & 0xFF; } catch (Exception) { return -1; }
#else
            return -1;
#endif
        }
    }

    // The calling thread's handle (its OSThread), for PinThread from another thread. 0 without the plugin.
    public static uint CurrentThread
    {
        get
        {
#if UNITY_WIIU && !UNITY_EDITOR
            try { return Thread_Self(); } catch (Exception) { return 0; }
#else
            return 0;
#endif
        }
    }

    // Moves `thread` to `core` (0..2) and sets its priority (0..31); -1 keeps either. The OS only moves a thread that
    // is asleep (blocked in a wait or Sleep), so pin a worker while it waits for work. True = both were accepted.
    public static bool PinThread(uint thread, int core, int priority)
    {
#if UNITY_WIIU && !UNITY_EDITOR
        if (thread == 0) return false;
        int r = Thread_PinThread(thread, core, priority);
        return (r & (1 << 16)) != 0 && (r & (1 << 17)) != 0;
#else
        return false;
#endif
    }

    // Sets the calling thread's priority (0..31). Its core can't change while it runs: use PinThread for that.
    public static void SetCurrentPriority(int priority)
    {
#if UNITY_WIIU && !UNITY_EDITOR
        Thread_Pin(-1, priority);
#endif
    }
}
