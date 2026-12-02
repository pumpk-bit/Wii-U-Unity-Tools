using System;
using System.Text;
using System.Threading;
using UnityEngine;
#if UNITY_WIIU && !UNITY_EDITOR
using WiiU = UnityEngine.WiiU;
#endif

// How to use OverlayArenaPlugin (OverlayArena): 448 MB of extra memory, and moving a thread to another CPU core.
//
// Overlay arena: memory the system keeps for overlay apps, which a title can borrow. It isn't Unity's memory: you
// copy bytes in and out (good for big buffers: recordings, caches, decoded data). The system takes it back when
// the game leaves the foreground, so HOME is blocked while it's in use.
//
// Threads: a C# thread starts on the core of the thread that created it (Unity's main core). OverlayArena can move
// it to another core while it sleeps.
//
// Setup: add this component to any GameObject and build for Wii U. Assets/WiiU/Editor/WiiUOverlayArenaCosPatch.cs
// adds overlay_arena to the build's cos.xml. In the editor OverlayArena.Available is false.
public class OverlayArenaExample : MonoBehaviour
{
    string status = "";
    Thread worker;
    volatile uint workerHandle;
    volatile int workerCore = -1, workerStartCore = -1;
    volatile bool quit;

    void Start()
    {
        // ---- Step 1: is the plugin there? -----------------------------------------------------------------------
        if (!OverlayArena.Available) { Show("OverlayArena: not available here (Wii U only)"); return; }

        // ---- Step 2: block HOME, then turn the arena on ---------------------------------------------------------
        // Opening the HOME Menu takes the arena away, and touching it after that crashes.
#if UNITY_WIIU && !UNITY_EDITOR
        WiiU.Core.homeMenuEnabled = false;
#endif
        if (!OverlayArena.Enable())
        {
            Show("Enable failed (error 0x" + OverlayArena.LastError.ToString("x8") + "): is overlay_arena in cos.xml?");
#if UNITY_WIIU && !UNITY_EDITOR
            WiiU.Core.homeMenuEnabled = true;   // nothing uses the arena
#endif
            return;
        }
        Show(string.Format("Arena on: {0} MB at 0x{1:x8}", OverlayArena.Size >> 20, OverlayArena.Address));

        // ---- Step 3: copy data in and out -----------------------------------------------------------------------
        // Offsets are from the start of the arena. Write/Read return false when the arena is off or the range
        // doesn't fit, instead of touching memory that isn't there.
        byte[] message = Encoding.UTF8.GetBytes("Hello from the overlay arena!");
        uint offset = 64u * 1024 * 1024;   // anywhere inside Size
        OverlayArena.Write(offset, message, 0, message.Length);

        byte[] back = new byte[message.Length];
        if (OverlayArena.Read(offset, back, 0, back.Length))
            Show("Read back: \"" + Encoding.UTF8.GetString(back) + "\"");

        // ---- Step 4: a worker thread on another core ------------------------------------------------------------
        // The worker publishes its handle, then sleeps between jobs; the main thread moves it while it sleeps
        // (the OS refuses to move a running thread). Core 0 or 2: core 1 is Unity's main core.
        worker = new Thread(Work);
        worker.IsBackground = true;
        worker.Start();
    }

    void Work()
    {
        workerStartCore = OverlayArena.CurrentCore;
        workerHandle = OverlayArena.CurrentThread;
        while (!quit)
        {
            workerCore = OverlayArena.CurrentCore;   // the "job": report where it runs
            Thread.Sleep(100);
        }
    }

    bool pinned;

    void Update()
    {
        if (!pinned && workerHandle != 0)
        {
            pinned = OverlayArena.PinThread(workerHandle, 2, -1);   // core 2, priority unchanged
            if (pinned) Show("Worker moved to core 2 (it started on core " + workerStartCore + ")");
        }
    }

    // ---- Step 5: give it back -------------------------------------------------------------------------------------
    // Allow HOME again once nothing uses the arena. After a return from HOME, check OverlayArena.IsEnabled and call
    // Enable again before using it (its contents may be gone).
    void OnDestroy()
    {
        quit = true;
#if UNITY_WIIU && !UNITY_EDITOR
        WiiU.Core.homeMenuEnabled = true;
#endif
    }

    void Show(string line)
    {
        Debug.Log("OverlayArenaExample: " + line);
        status += line + "\n";
    }

    void OnGUI()
    {
        GUILayout.Label(status);
        if (worker != null)
            GUILayout.Label("Main thread on core " + OverlayArena.CurrentCore + ", worker on core " + workerCore);
    }
}
