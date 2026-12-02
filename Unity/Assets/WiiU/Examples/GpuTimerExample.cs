using System.Collections;
using UnityEngine;
using UnityEngine.Rendering;

// How to use GpuTimerPlugin (GpuTimer): how long the GPU spends on each part of a camera's frame.
//
// Markers are dropped into the GPU's work: FrameStart, then Before/After pairs around the passes to time, then
// FrameEnd. The GPU writes its clock at each one without stalling, and the results come back a few frames later.
//
// Setup: add this component to a Camera's GameObject (or set TargetCamera) and build for Wii U. The times appear on
// screen, and averages go to the serial log every 5 s ("PLUGIN: GpuTimer"). In the editor nothing is measured.
public class GpuTimerExample : MonoBehaviour
{
    public Camera TargetCamera;

    CommandBuffer beforeOpaque, afterOpaque, beforeAlpha, afterAlpha;
    GpuTimer.Result last;
    bool hasResult;

    void OnEnable()
    {
        if (TargetCamera == null) TargetCamera = GetComponent<Camera>();
        if (TargetCamera == null) TargetCamera = Camera.main;

        // ---- Step 1: is the plugin there? -----------------------------------------------------------------------
        if (!GpuTimer.Available || TargetCamera == null) return;

        // ---- Step 2: markers around the passes to time ----------------------------------------------------------
        // A command buffer runs at a point in the camera's rendering (CameraEvent). Each marker's time is measured
        // from the marker before it, so Before/After pairs give the pass in between: here opaque and transparent.
        beforeOpaque = Add(CameraEvent.BeforeForwardOpaque, GpuTimer.Marker.BeforeOpaque);
        afterOpaque = Add(CameraEvent.AfterForwardOpaque, GpuTimer.Marker.AfterOpaque);
        beforeAlpha = Add(CameraEvent.BeforeForwardAlpha, GpuTimer.Marker.BeforeAlpha);
        afterAlpha = Add(CameraEvent.AfterForwardAlpha, GpuTimer.Marker.AfterAlpha);

        StartCoroutine(EndOfFrame());
    }

    CommandBuffer Add(CameraEvent when, GpuTimer.Marker marker)
    {
        CommandBuffer buffer = new CommandBuffer();
        buffer.name = "GpuTimer " + marker;
        GpuTimer.Issue(buffer, marker);
        TargetCamera.AddCommandBuffer(when, buffer);
        return buffer;
    }

    // ---- Step 3: start and end the frame ------------------------------------------------------------------------
    // FrameStart before any rendering (LateUpdate runs right before it), FrameEnd after all of it.
    void LateUpdate()
    {
        GpuTimer.Issue(GpuTimer.Marker.FrameStart);
    }

    IEnumerator EndOfFrame()
    {
        WaitForEndOfFrame wait = new WaitForEndOfFrame();
        while (true)
        {
            yield return wait;
            GpuTimer.Issue(GpuTimer.Marker.FrameEnd);
        }
    }

    // ---- Step 4: read the results -------------------------------------------------------------------------------
    // Latest returns a frame from a few frames ago, once (false when nothing new has finished).
    void Update()
    {
        GpuTimer.Result result;
        if (GpuTimer.Latest(out result))
        {
            last = result;
            hasResult = true;
        }
    }

    // ---- Step 5: compare settings ---------------------------------------------------------------------------------
    // SetLabel starts a new set of serial averages, tagged with the number: change a setting, change the label.
    public void CompareWith(int label)
    {
        GpuTimer.SetLabel(label);
    }

    // ---- Step 6: clean up -----------------------------------------------------------------------------------------
    void OnDisable()
    {
        StopAllCoroutines();
        if (TargetCamera == null) return;
        Remove(CameraEvent.BeforeForwardOpaque, ref beforeOpaque);
        Remove(CameraEvent.AfterForwardOpaque, ref afterOpaque);
        Remove(CameraEvent.BeforeForwardAlpha, ref beforeAlpha);
        Remove(CameraEvent.AfterForwardAlpha, ref afterAlpha);
    }

    void Remove(CameraEvent when, ref CommandBuffer buffer)
    {
        if (buffer == null) return;
        TargetCamera.RemoveCommandBuffer(when, buffer);
        buffer.Release();
        buffer = null;
    }

    void OnGUI()
    {
        if (!GpuTimer.Available) { GUILayout.Label("GpuTimer: Wii U only"); return; }
        if (!hasResult) { GUILayout.Label("GpuTimer: waiting for the first frame"); return; }
        // FrameUs counts idle gaps between passes too, so it's an upper limit for the GPU's work.
        // A LagUs near 0 means the GPU was waiting on the CPU (CPU-bound); a large one means the GPU is behind.
        GUILayout.Label(string.Format("GPU frame {0:0.00} ms (pacing {1:0.00} ms, lag {2:0.00} ms)",
            last.FrameUs / 1000f, last.PacingUs / 1000f, last.LagUs / 1000f));
        GUILayout.Label(string.Format("Opaque {0:0.00} ms   Transparent {1:0.00} ms",
            last.Us(GpuTimer.Marker.AfterOpaque) / 1000f, last.Us(GpuTimer.Marker.AfterAlpha) / 1000f));
    }
}
