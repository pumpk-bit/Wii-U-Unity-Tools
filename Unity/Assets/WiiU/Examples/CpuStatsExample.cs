using System.Text;
using UnityEngine;
using UnityEngine.SceneManagement;

// How to use CpuStatsPlugin (CpuStats): how busy each of the Wii U's three CPU cores is with this game's threads.
//
// Unity's main thread and most of its work sit on one core, so a game can be CPU-bound while the other two idle.
// CpuStats shows that per frame.
//
// Setup: add this component to any GameObject and build for Wii U. The numbers appear on screen, updated twice a
// second, and the thread list is logged once at the start. In the editor CpuStats.Status says "Wii U only".
public class CpuStatsExample : MonoBehaviour
{
    readonly StringBuilder line = new StringBuilder(256);
    float nextShow;
    string shown = "";
    bool mainCoreFull;

    void Update()
    {
        // ---- Step 1: sample once per frame ------------------------------------------------------------------------
        // Always from the same thread (the main thread: Update or LateUpdate). Each sample covers the time since the
        // previous one, so calling it every frame gives per-frame numbers. It doesn't allocate.
        CpuStats.Sample();

        // ---- Step 2: read the last frame ---------------------------------------------------------------------------
        // CoreNMs = ms our threads ran on core N during IntervalMs (the frame). Near IntervalMs = that core is full.
        // Core 1 is the Wii U's main core, where Unity's main thread runs: full there means the frame waits on the CPU.
        mainCoreFull = CpuStats.Available && CpuStats.IntervalMs > 0f && CpuStats.Core1Ms > 0.9f * CpuStats.IntervalMs;

        // ---- Step 3: a steady summary -------------------------------------------------------------------------------
        // AppendStatus averages everything since its previous call, which reads better than one frame's numbers.
        if (Time.unscaledTime >= nextShow)
        {
            nextShow = Time.unscaledTime + 0.5f;
            line.Length = 0;
            CpuStats.AppendStatus(line);
            shown = line.ToString();
        }
    }

    // ---- Step 4: after a scene load ---------------------------------------------------------------------------------
    // SceneLoaded logs the thread list again (names, cores, priorities, ms per core), since scenes start threads.
    void OnEnable() { SceneManager.sceneLoaded += OnSceneLoaded; }
    void OnDisable() { SceneManager.sceneLoaded -= OnSceneLoaded; }

    void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        CpuStats.SceneLoaded();
    }

    void OnGUI()
    {
        GUILayout.Label(shown);
        if (CpuStats.Available)
            GUILayout.Label(string.Format("Last frame {0:0.0} ms: core0 {1:0.0}  core1 {2:0.0}  core2 {3:0.0} ms, {4} threads",
                CpuStats.IntervalMs, CpuStats.Core0Ms, CpuStats.Core1Ms, CpuStats.Core2Ms, CpuStats.Threads)
                + (mainCoreFull ? "   MAIN CORE FULL" : ""));
    }
}
