using System;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;
using UnityEngine.SceneManagement;
#if UNITY_WIIU && !UNITY_EDITOR
using WiiU = UnityEngine.WiiU;
#endif

// SPARK GPU frame captures from a devkit, via RPL/SparkCapturePlugin (README there).
//
// Click the GamePad's left stick (L3): the next frame is captured to <pcfs-root>\data\save\spark\<scene>_NNN.4mp on the
// PC. SparkCapture.Request() captures from code. The component creates itself in every Development build.
//
// Needs: a Development build (only those link Unity's gx2spark), a console whose gx2.rpl accepts captures (a CAT-DEV
// does), PCFS mounted on the console with the PCFS server running on the PC, and the pcfs-root\data\save\spark folder.
// Whether the title runs from PCFS or is installed doesn't matter. Expect the game to stall while the frame is written
// (tens to hundreds of MB).
public class SparkCapture : MonoBehaviour
{
    public static int Count { get; private set; }
    public static string Status = "off";

    // Must stay outside the #if below: Unity builds the list of these startup methods from the Editor's compile
    // (UNITY_EDITOR is defined there), so a method that only exists in the player never runs.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Create()
    {
#if UNITY_WIIU && !UNITY_EDITOR
        if (!Debug.isDebugBuild) return; // master builds don't link gx2spark
        GameObject go = new GameObject("SparkCapture");
        DontDestroyOnLoad(go);
        go.AddComponent<SparkCapture>();
#endif
    }

#if UNITY_WIIU && !UNITY_EDITOR
    [DllImport("SparkCapturePlugin")] static extern void SparkCapture_Request();
    [DllImport("SparkCapturePlugin")] static extern IntPtr SparkCapture_GetEvent();
    [DllImport("SparkCapturePlugin")] static extern void SparkCapture_SetPrefix(string prefix);
    [DllImport("SparkCapturePlugin")] static extern int SparkCapture_Count();

    static SparkCapture instance;
    IntPtr evt;
    Scene activeScene;   // compared each frame instead of its name, which allocates a new string on every read
    string scene;

    void Awake()
    {
        try { evt = SparkCapture_GetEvent(); }
        catch (Exception e)
        {
            Status = "no SparkCapturePlugin (" + e.GetType().Name + ")";
            Debug.LogWarning("SparkCapture: " + Status);
            enabled = false;
            return;
        }
        instance = this;
        Status = "L3 captures";
        Debug.Log("SparkCapture: ready, click the left stick (L3) to capture a frame to pcfs-root\\data\\save\\spark");
    }

    void Update()
    {
        Scene active = SceneManager.GetActiveScene();
        if (active != activeScene || scene == null)
        {
            activeScene = active;
            scene = active.name;
            SparkCapture_SetPrefix(Sanitize(scene));
        }
        WiiU.GamePadState pad = WiiU.GamePad.access.state;
        if (pad.gamePadErr == WiiU.GamePadError.None && pad.IsTriggered(WiiU.GamePadButton.StickL))
            Request();
        GL.IssuePluginEvent(evt, 0);
        Count = SparkCapture_Count();
    }

    static string Sanitize(string s)
    {
        StringBuilder sb = new StringBuilder(32);
        for (int i = 0; i < s.Length && sb.Length < 31; i++)
        {
            char c = s[i];
            sb.Append(char.IsLetterOrDigit(c) && c < 128 || c == '-' || c == '_' ? c : '_');
        }
        return sb.Length > 0 ? sb.ToString() : "unity";
    }

    public static void Request()
    {
        if (instance == null) return;
        SparkCapture_Request();
        Debug.Log("SparkCapture: capturing frame " + Time.frameCount + " of " + instance.scene);
    }
#else
    public static void Request() { }
#endif
}
