using UnityEngine;

// How to use SparkCapturePlugin (SparkCapture): capture one frame's GPU commands to the PC, to inspect in SPARK.
//
// What it needs (see RPL/SparkCapturePlugin/README.md):
//   - a devkit whose gx2.rpl accepts captures (a CAT-DEV does), and PCFS running (the capture is written to the PC over PCFS)
//   - a Development build: only those link Unity's capture library
//   - the folder <pcfs-root>\data\save\spark on the PC
//
// Setup: nothing to add for the basic use. In every Development build SparkCapture creates itself, and clicking the
// GamePad's left stick (L3) captures the next frame to
// <pcfs-root>\data\save\spark\<scene name>_NNN.4mp. This component shows how to trigger it from your own code:
// here, after a delay, so the frame is captured without touching the GamePad.
public class SparkCaptureExample : MonoBehaviour
{
    public float CaptureAfterSeconds = 5f;

    bool done;

    void Update()
    {
        // ---- Step 1: is it running? -----------------------------------------------------------------------------
        // SparkCapture.Status says why not ("off" outside Development builds, "no SparkCapturePlugin", ...).
        // In the editor and in non-Development builds Request does nothing.

        // ---- Step 2: ask for a capture --------------------------------------------------------------------------
        // The capture covers the NEXT frame. Several requests in one frame give one capture. Expect the game to
        // stall while the frame (tens to hundreds of MB) is written to the PC.
        if (!done && Time.timeSinceLevelLoad >= CaptureAfterSeconds)
        {
            done = true;
            SparkCapture.Request();
        }
    }

    // ---- Step 3: check the result ---------------------------------------------------------------------------------
    // Count goes up once the render thread has started a capture. The file is named after the active scene.
    void OnGUI()
    {
        GUILayout.Label("SparkCapture: " + SparkCapture.Status + ", " + SparkCapture.Count + " captured");
        if (!done)
            GUILayout.Label(string.Format("Capturing in {0:0} s (or click L3)", CaptureAfterSeconds - Time.timeSinceLevelLoad));
    }
}
