using System.IO;
using System.Text;
using System.Xml;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEngine;

// Unity writes code/cos.xml from the SDK's cos_default.xml and has no setting for SD access.
// This widens the FS permission group (11) so FSGetMountSource can see the SD card.
// Runs after Unity's own post-process, when the WUMAD and install image are already packed: WiiUOverlayArenaCosPatch
// packs them again afterwards with the patched cos.xml. Without that file, only Unpackaged builds get SD access.
public static class WiiUSdCardCosPatch
{
    const string FsGroup = "11";
    const string FsMask = "FFFFFFFFFFFFFFFF";

    [PostProcessBuild(1000)]
    public static void OnPostprocessBuild(BuildTarget target, string installPath)
    {
        if (target != BuildTarget.WiiU)
            return;

        string cosPath = Path.Combine(Path.Combine(installPath, "code"), "cos.xml");
        if (!File.Exists(cosPath))
        {
            Debug.LogWarning("WiiUSdCardCosPatch: " + cosPath + " not found, SD access not enabled");
            return;
        }

        XmlDocument doc = new XmlDocument();
        doc.PreserveWhitespace = true;
        doc.Load(cosPath);

        bool patched = false;
        foreach (XmlNode perm in doc.SelectNodes("/app/permissions/*"))
        {
            XmlNode group = perm.SelectSingleNode("group");
            XmlNode mask = perm.SelectSingleNode("mask");
            if (group != null && mask != null && group.InnerText.Trim() == FsGroup)
            {
                mask.InnerText = FsMask;
                patched = true;
            }
        }

        if (!patched)
        {
            Debug.LogWarning("WiiUSdCardCosPatch: FS permission group not found in " + cosPath);
            return;
        }

        // No BOM, matching the file Unity wrote
        XmlWriterSettings settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false) };
        using (XmlWriter writer = XmlWriter.Create(cosPath, settings))
            doc.Save(writer);
        Debug.Log("WiiUSdCardCosPatch: FS mask set to " + FsMask + " in " + cosPath);
    }
}
