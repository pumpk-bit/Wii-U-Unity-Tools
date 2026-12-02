using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

// GPU pass timing on Wii U through RPL/GpuTimerPlugin (Assets/Plugins/WiiU/GpuTimerPlugin.rpl).
//
// A frame is measured between GpuTimer.Marker.FrameStart and FrameEnd. Markers in between split it into passes: each
// marker's time is "since the marker before it", so put a Before/After pair around the pass to time. The GPU writes its
// clock at each marker without stalling, and the results arrive a few frames later (Latest).
//
//   GpuTimer.Issue(Marker.FrameStart)              from the main thread (LateUpdate), runs on the render thread
//   GpuTimer.Issue(commandBuffer, Marker.X)        inside a camera / light command buffer
//   GpuTimer.Issue(Marker.FrameEnd)                at the end of the frame (WaitForEndOfFrame)
//   GpuTimer.Latest(out result)                    the last finished frame
//
// The plugin also prints averages to the serial log every 5 s ("PLUGIN: GpuTimer"); SetQuiet(true) turns that off.
// Elsewhere (the editor) Available is false and every call does nothing.
#pragma warning disable 0169, 0414, 0649 // fields only used in the Wii U build
public static class GpuTimer
{
    // Marker ids in RPL/GpuTimerPlugin/main.cpp. The names are only labels: use any pair for any pass.
    public enum Marker
    {
        FrameStart = 0,
        BeforeDepth, AfterDepth,
        BeforeShadowMap, AfterShadowMap,
        BeforeMask, AfterMask,
        BeforeOpaque, AfterOpaque,
        BeforeSkybox, AfterSkybox,
        BeforeAlpha, AfterAlpha,
        BeforeImageFx, AfterImageFx,
        AfterEverything,
        FrameEnd = 16,
    }

    public const int MarkerCount = 17;
    const int TaggedFrameStart = 0x100;    // MARKER_TAGGED: FrameStart that carries a tag

    // A finished GPU frame (all times in microseconds).
    public struct Result
    {
        public int Tag;          // the tag passed to IssueFrameStart (Time.frameCount, say), to match a CPU frame
        public int FrameUs;      // FrameStart to FrameEnd. Counts idle gaps too, so it's an upper limit
        public int PacingUs;     // this frame's start to the previous one's
        public int LagUs;        // how far the GPU was behind the CPU at FrameEnd (near 0 = the GPU waits on the CPU)
        public int[] MarkerUs;   // per marker: time since the marker before it (index = (int)Marker)

        public int Us(Marker m) { return MarkerUs != null ? MarkerUs[(int)m] : 0; }
    }

#if UNITY_WIIU && !UNITY_EDITOR
    [DllImport("GpuTimerPlugin")] static extern IntPtr GpuTimer_GetEvent();
    [DllImport("GpuTimerPlugin")] static extern void GpuTimer_SetLabel(int label);
    [DllImport("GpuTimerPlugin")] static extern void GpuTimer_SetQuiet(int quiet);
    [DllImport("GpuTimerPlugin")] static extern int GpuTimer_Latest(uint[] words);

    static bool tried;
    static readonly uint[] words = new uint[4 + MarkerCount];
    static int lastSeq;
#endif

    static IntPtr evt;

    // True when the plugin is loaded (Wii U only).
    public static bool Available
    {
        get
        {
#if UNITY_WIIU && !UNITY_EDITOR
            if (!tried)
            {
                tried = true;
                try { evt = GpuTimer_GetEvent(); }
                catch (Exception e) { Debug.LogWarning("GpuTimer: no GpuTimerPlugin (" + e.GetType().Name + ")"); }
            }
#endif
            return evt != IntPtr.Zero;
        }
    }

    // A marker from the main thread: it runs on the render thread in order with the frame's other rendering.
    public static void Issue(Marker marker)
    {
        if (Available) GL.IssuePluginEvent(evt, (int)marker);
    }

    // FrameStart with a tag (0..0x7FFFFEFF, e.g. Time.frameCount), which comes back in Result.Tag.
    public static void IssueFrameStart(int tag)
    {
        if (Available && tag >= 0 && tag <= int.MaxValue - TaggedFrameStart) GL.IssuePluginEvent(evt, TaggedFrameStart + tag);
    }

    // A marker inside a command buffer (attach it with camera.AddCommandBuffer / light.AddCommandBuffer).
    public static void Issue(CommandBuffer buffer, Marker marker)
    {
        if (Available) buffer.IssuePluginEvent(evt, (int)marker);
    }

    // A number printed with the serial results. Changing it starts a new set of averages (to compare settings).
    public static void SetLabel(int label)
    {
#if UNITY_WIIU && !UNITY_EDITOR
        if (Available) GpuTimer_SetLabel(label);
#endif
    }

    // true: no serial reports.
    public static void SetQuiet(bool quiet)
    {
#if UNITY_WIIU && !UNITY_EDITOR
        if (Available) GpuTimer_SetQuiet(quiet ? 1 : 0);
#endif
    }

    // The last finished GPU frame. False when there's none yet, or nothing new since the last call.
    public static bool Latest(out Result result)
    {
        result = new Result();
#if UNITY_WIIU && !UNITY_EDITOR
        if (!Available) return false;
        int seq = GpuTimer_Latest(words);
        if (seq <= 0 || seq == lastSeq) return false;
        lastSeq = seq;
        result.Tag = (int)words[0];
        result.FrameUs = (int)words[1];
        result.PacingUs = (int)words[2];
        result.LagUs = (int)words[3];
        result.MarkerUs = new int[MarkerCount];
        for (int i = 0; i < MarkerCount; i++) result.MarkerUs[i] = (int)words[4 + i];
        return true;
#else
        return false;
#endif
    }
}
