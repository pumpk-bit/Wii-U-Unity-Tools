using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Xml;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEngine;
using Debug = UnityEngine.Debug;

// Sets overlay_arena to 1 in code/cos.xml so the title may use the 448 MB overlay arena (see the OverlayArenaPlugin source).
// Unity's cos_default.xml has it at 0 and there is no setting for it. The arena stays off until the game enables it.
//
// Unity packs the WUMAD and install image before any post-process runs, so they'd miss this patch and the others
// (SD access). Repack runs last and packs them again with createMaster.cmd.
// Delete this file to stop patching and repacking builds.
public static class WiiUOverlayArenaCosPatch
{
    [PostProcessBuild(1001)]
    public static void OnPostprocessBuild(BuildTarget target, string installPath)
    {
        if (target != BuildTarget.WiiU)
            return;

        string cosPath = Path.Combine(Path.Combine(installPath, "code"), "cos.xml");
        if (!File.Exists(cosPath))
        {
            Debug.LogWarning("WiiUOverlayArenaCosPatch: " + cosPath + " not found");
            return;
        }

        XmlDocument doc = new XmlDocument();
        doc.PreserveWhitespace = true;
        doc.Load(cosPath);

        XmlNode node = doc.SelectSingleNode("/app/overlay_arena");
        if (node == null)
        {
            Debug.LogWarning("WiiUOverlayArenaCosPatch: overlay_arena not found in " + cosPath);
            return;
        }
        node.InnerText = "00000001";

        // No BOM, matching the file Unity wrote
        XmlWriterSettings settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false) };
        using (XmlWriter writer = XmlWriter.Create(cosPath, settings))
            doc.Save(writer);
        Debug.Log("WiiUOverlayArenaCosPatch: overlay_arena set to 1 in " + cosPath);
    }

    [PostProcessBuild(2000)]
    public static void Repack(BuildTarget target, string installPath)
    {
        if (target != BuildTarget.WiiU)
            return;

        string wumad = Path.Combine(installPath, "Unity-release.wumad");
        string script = Path.Combine(installPath, "createMaster.cmd");
        if (!File.Exists(wumad) || !File.Exists(script))
            return;    // Unpackaged build: the title runs from code/ and already has the patches

        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CAFE_ROOT")))
        {
            Debug.LogError("WiiUOverlayArenaCosPatch: set CAFE_ROOT to the Cafe SDK, so the build can be packed again with the patched cos.xml.");
            return;
        }

        bool image = Directory.Exists(Path.Combine(installPath, "copyToSDCard"));
        string logPath = Path.Combine(installPath, "repack.log");

        DateTime before = File.GetLastWriteTime(wumad);
        ProcessStartInfo info = new ProcessStartInfo("cmd.exe",
            string.Format("/c \"\"{0}\" {1} > \"{2}\" 2>&1\"", script, image ? "createDownloadImage" : "", logPath));
        info.UseShellExecute = false;
        info.CreateNoWindow = true;

        EditorUtility.DisplayProgressBar("Wii U", "Packing again with the patched cos.xml...", 0.5f);
        try
        {
            using (Process process = Process.Start(info))
                process.WaitForExit();
        }
        finally
        {
            EditorUtility.ClearProgressBar();
        }

        // The exit code can't be used: with an install image the script ends by opening Explorer, which returns 1.
        string output = File.Exists(logPath) ? File.ReadAllText(logPath) : "";
        bool packed = File.GetLastWriteTime(wumad) > before && (!image || output.Contains("eFinishedFinalizing"));
        if (packed)
            Debug.Log("WiiUOverlayArenaCosPatch: packed again" + (image ? " (WUMAD and install image)" : " (WUMAD)") + ", log: " + logPath);
        else
            Debug.LogError("WiiUOverlayArenaCosPatch: packing again failed, the installed title would lack the cos.xml patches. Log: " + logPath);
    }
}
