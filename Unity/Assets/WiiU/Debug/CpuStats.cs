using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Debug = UnityEngine.Debug;

// CPU time per core for this title's threads, from RPL/CpuStatsPlugin (Assets/Plugins/WiiU/CpuStatsPlugin.rpl).
//
//   CpuStats.Sample()                 once per frame, always from the main thread (Update / LateUpdate)
//   CpuStats.Core0Ms / Core1Ms / Core2Ms, IntervalMs, Threads    the last frame
//   CpuStats.AppendStatus(sb)         a one-line summary: averages since the previous call
//
// The numbers cover the time since the previous Sample (about one frame). "Core busy" means busy with OUR threads:
// time the system itself spends on a core doesn't show. Elsewhere (the editor) Status says "Wii U only".
//
// Core N ms near the frame time = that core is full. Read it with GpuTimer's GPU frame: a full core with a GPU frame
// well under the frame time means CPU-bound; a GPU frame near the frame time with no full core means GPU-bound.
//
// The plugin's own 5 s serial report is turned off (it prints ~20 lines from the main thread: a frame-time
// spike every 5 s). LogThreads() prints the thread list once instead: at the first sample and after scene loads.
//
// If OSGetThreadCoreTime doesn't work on this OS (all zeros), Status says so and the numbers stay 0.
#pragma warning disable 0169, 0414, 0649 // fields only used in the Wii U build
public static class CpuStats
{
    public static bool Available { get; private set; }
    public static string Status = "not started";
    public static float Core0Ms, Core1Ms, Core2Ms, IntervalMs, SampleMs;
    public static int Threads;

    // Sums since the overlay last showed them (averages are steadier than one frame).
    static float sum0, sum1, sum2, sumInterval, sumSample;
    static int summed, samples;

#if UNITY_WIIU && !UNITY_EDITOR
    [DllImport("CpuStatsPlugin")] static extern int CpuStats_Sample();
    [DllImport("CpuStatsPlugin")] static extern int CpuStats_Latest(uint[] words);
    [DllImport("CpuStatsPlugin")] static extern int CpuStats_Threads([Out] Thread[] threads, int max);
    [DllImport("CpuStatsPlugin")] static extern void CpuStats_SetQuiet(int quiet);

    // CpuStatsThread in the plugin: 76 bytes.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    struct Thread
    {
        public uint Handle; public int Id; public int Priority; public uint Affinity; public uint State;
        public uint Us0, Us1, Us2;
        public uint Wakes, WaitAvgUs, WaitMaxUs;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
    }

    static bool started, failed, logWanted;
    static int zeroSamples;
    static readonly uint[] words = new uint[6];
    static readonly Stopwatch watch = new Stopwatch();

    // Once per frame, always on the main thread. No allocations.
    public static void Sample()
    {
        if (failed) return;
        if (!started)
        {
            started = true;
            try { CpuStats_SetQuiet(1); }
            catch (Exception e)
            {
                failed = true;
                Status = "no CpuStatsPlugin (" + e.GetType().Name + ")";
                Debug.LogWarning("CpuStats: " + Status);
                return;
            }
            Available = true;
            Status = "on";
            logWanted = true;
        }

        watch.Reset();
        watch.Start();
        int count = CpuStats_Sample();
        watch.Stop();
        SampleMs = (float)watch.Elapsed.TotalMilliseconds;
        if (count < 0 || CpuStats_Latest(words) <= 0) return;

        IntervalMs = words[0] / 1000f;
        Core0Ms = words[1] / 1000f;
        Core1Ms = words[2] / 1000f;
        Core2Ms = words[3] / 1000f;
        Threads = (int)words[4];
        sum0 += Core0Ms; sum1 += Core1Ms; sum2 += Core2Ms; sumInterval += IntervalMs; sumSample += SampleMs; summed++;

        // A few frames in, every core still at 0: the OS call doesn't report anything here.
        if (++samples <= 120 && words[1] == 0 && words[2] == 0 && words[3] == 0) zeroSamples++;
        if (samples == 120 && zeroSamples >= 118)
        {
            Status = "OSGetThreadCoreTime reads 0 on this OS";
            Debug.LogWarning("CpuStats: " + Status);
        }
        if (logWanted && samples >= 30) LogThreads();
    }

    public static void SceneLoaded()
    {
        if (Available) logWanted = true;
    }

    // On: the plugin's own per-thread serial report every 5 s (printed from the main thread: a small hitch then).
    public static void SetPluginReport(bool on)
    {
        if (Available) CpuStats_SetQuiet(on ? 0 : 1);
    }

    // The threads, their cores and what they used in the last frame. Allocates: only at start and after scene loads.
    static void LogThreads()
    {
        logWanted = false;
        Thread[] list = new Thread[48];
        int n = CpuStats_Threads(list, list.Length);
        if (n < 0) { logWanted = true; return; }
        StringBuilder sb = new StringBuilder(2048);
        sb.AppendFormat("CpuStats: {0} threads, sample {1:0.000} ms. Last frame ({2:0.0} ms), ms on core 0/1/2:", n, SampleMs, IntervalMs);
        for (int i = 0; i < n; i++)
        {
            Thread t = list[i];
            sb.AppendFormat("\n  {0,-28} id {1,5} prio {2,2} affinity {3} | {4:0.00} {5:0.00} {6:0.00} | {7} wakes, wait avg {8} us, max {9} us",
                string.IsNullOrEmpty(t.Name) ? "(no name)" : t.Name, t.Id, t.Priority, t.Affinity,
                t.Us0 / 1000f, t.Us1 / 1000f, t.Us2 / 1000f, t.Wakes, t.WaitAvgUs, t.WaitMaxUs);
        }
        Debug.Log(sb.ToString());
    }
#else
    public static void Sample() { Status = "Wii U only"; }
    public static void SceneLoaded() { }
    public static void SetPluginReport(bool on) { }
#endif

    // One line for an on-screen overlay: averages since the last call, as % of the time and ms per frame.
    public static void AppendStatus(StringBuilder sb)
    {
        if (!Available || summed == 0 || sumInterval <= 0f) { sb.Append("CPU: ").Append(Status).Append('\n'); return; }
        sb.AppendFormat("CPU core0 {0:0}% core1 {1:0}% core2 {2:0}%   ({3:0.0} {4:0.0} {5:0.0} ms per frame, {6} threads, sample {7:0.00} ms)\n",
            100f * sum0 / sumInterval, 100f * sum1 / sumInterval, 100f * sum2 / sumInterval,
            sum0 / summed, sum1 / summed, sum2 / summed, Threads, sumSample / summed);
        sum0 = sum1 = sum2 = sumInterval = sumSample = 0f;
        summed = 0;
    }
}
