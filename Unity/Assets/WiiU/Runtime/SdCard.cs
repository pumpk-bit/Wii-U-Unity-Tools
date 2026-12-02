using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

// SD card access on Wii U through RPL/SdCardPlugin (Assets/Plugins/WiiU/SdCardPlugin.rpl).
//
//   SdCard.Mount()                       mount once (cheap to call again)
//   SdCard.ReadAllText("mygame/a.txt")   read a file (paths are relative to the card's root)
//   SdCard.LoadTexture("mygame/a.png")   PNG / JPG -> Texture2D
//   SdCard.LoadWav("mygame/a.wav")       short WAV -> AudioClip (whole songs: WavStream)
//   SdCard.WriteAllText("mygame/b.txt", text)  write a file
//
// Reads go through SdFileStream, which returns an IOException when the card is pulled; Mono's own FileStream
// crashes the game in that case. Once mounted, plain System.IO also works on SdCard.GetPath(...).
// In the editor (and on other platforms) the card is the folder <project>/SD, so the same code runs there.
//
// The built title needs SD access in its cos.xml: Assets/WiiU/Editor/WiiUSdCardCosPatch.cs adds it.
public static class SdCard
{
#if UNITY_WIIU && !UNITY_EDITOR
    [DllImport("SdCardPlugin")] static extern int SdCard_Mount();
    [DllImport("SdCardPlugin")] static extern int SdCard_IsMounted();
    [DllImport("SdCardPlugin")] static extern int SdCard_Check();
    [DllImport("SdCardPlugin")] static extern int SdCard_GetMountPath(byte[] buf, int size);
    [DllImport("SdCardPlugin")] static extern void SdCard_Unmount();
#endif

    // FSStatus codes from cafe/fs.h
    public const int StatusOk = 0;
    public const int StatusEnd = -2;               // no SD card, or no SD access in cos.xml
    public const int StatusPermissionError = -10;
    public const int StatusMediaError = -17;

    // The mount point ("/vol/external01" on Wii U). Null while not mounted.
    public static string Root { get; private set; }
    // The FSStatus of the last mount.
    public static int LastStatus { get; private set; }
    // Number of successful mounts. Above 1 = the card was pulled and mounted again (maybe a different card).
    public static int MountCount { get; private set; }

    // Set by the game: closes everything it has open on the card. Called before mounting a card again, because the
    // remount makes every old handle invalid, and touching an invalid handle is a system fatal. SdWatch calls it too.
    public static Action ForgetFiles;

    public static bool IsMounted
    {
        get
        {
#if UNITY_WIIU && !UNITY_EDITOR
            return Root != null && SdCard_IsMounted() != 0;
#else
            return Root != null;
#endif
        }
    }

    // Mounts the card. True = mounted (or already was). False = no card or no access: see LastStatus / Describe.
    public static bool Mount()
    {
        if (Root != null) return true;
#if UNITY_WIIU && !UNITY_EDITOR
        if (MountCount > 0 && ForgetFiles != null) ForgetFiles();
        LastStatus = SdCard_Mount();
        if (LastStatus != StatusOk)
        {
            Debug.LogError("SdCard: mount failed, FSStatus " + LastStatus + " (" + Describe(LastStatus) + ")");
            return false;
        }
        byte[] buf = new byte[128];
        int len = SdCard_GetMountPath(buf, buf.Length);
        Root = len > 0 ? Encoding.ASCII.GetString(buf, 0, len) : "/vol/external01";
#else
        Root = Path.Combine(Path.GetDirectoryName(Application.dataPath), "SD");
        Directory.CreateDirectory(Root);
        LastStatus = StatusOk;
#endif
        MountCount++;
        Debug.Log("SdCard: mounted at " + Root + (MountCount > 1 ? " (mounted again)" : ""));
        return true;
    }

    // True when the card is mounted and answers. A pulled card makes this false (Root = null) until Mount() mounts it
    // again. The plugin doesn't unmount here: files still open on the card only return errors until they are closed.
    public static bool Check()
    {
#if UNITY_WIIU && !UNITY_EDITOR
        if (Root == null) return false;
        if (SdCard_Check() != 0) return true;
        Debug.LogWarning("SdCard: the SD card was pulled");
        Root = null;
        return false;
#else
        return Root != null && Directory.Exists(Root);
#endif
    }

    // Mounted and answering, mounting a card that was put back in. False = no card.
    public static bool EnsureMounted()
    {
        if (Root != null && Check()) return true;
        return Mount();
    }

    public static void Unmount()
    {
#if UNITY_WIIU && !UNITY_EDITOR
        SdCard_Unmount();
#endif
        Root = null;
    }

    // Full path of a file on the card, e.g. GetPath("mygame/music/1.wav"). Mounts first; IOException without a card.
    public static string GetPath(string relative)
    {
        if (Root == null && !Mount())
            throw new IOException("SD card not mounted (FSStatus " + LastStatus + ": " + Describe(LastStatus) + ")");
        return Root + "/" + relative.TrimStart('/');
    }

    public static bool Exists(string relative)
    {
        return File.Exists(GetPath(relative));
    }

    // ------------------------------------------------------------------ reading and writing

    public static byte[] ReadAllBytes(string relative)
    {
        return SdFileStream.ReadAllBytes(GetPath(relative));
    }

    // UTF-8 unless the file starts with a byte order mark that says otherwise.
    public static string ReadAllText(string relative)
    {
        return SdFileStream.ReadAllText(GetPath(relative));
    }

    // A PNG or JPG as a texture. Unity decodes it on the main thread, so keep pictures small on Wii U.
    public static Texture2D LoadTexture(string relative)
    {
        Texture2D texture = new Texture2D(2, 2);
        if (!texture.LoadImage(ReadAllBytes(relative)))
        {
            UnityEngine.Object.Destroy(texture);
            throw new IOException(relative + ": not a PNG or JPG");
        }
        texture.name = Path.GetFileName(relative);
        return texture;
    }

    // A short WAV (a sound effect, a preview) loaded whole into an AudioClip. A whole song is too big for that on
    // Wii U (~85 MB of native memory for 4 minutes of stereo): play it with WavStream instead.
    public static AudioClip LoadWav(string relative)
    {
        return WavLoader.Load(GetPath(relative));
    }

    // Writes through Mono's FileStream (writes aren't protected against a pulled card). The folder must exist: Mono's
    // Directory.CreateDirectory throws on Wii U (the mount point doesn't read as a directory), so make folders on a PC.
    public static void WriteAllBytes(string relative, byte[] data)
    {
        string path = GetPath(relative);
        int slash = path.LastIndexOf('/');
        if (slash > Root.Length && !Directory.Exists(path.Substring(0, slash)))
            throw new DirectoryNotFoundException(path.Substring(0, slash) + " doesn't exist (create it on a PC)");
        using (FileStream file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 4096))
            file.Write(data, 0, data.Length);
    }

    public static void WriteAllText(string relative, string text)
    {
        WriteAllBytes(relative, new UTF8Encoding(false).GetBytes(text));
    }

    public static string Describe(int status)
    {
        switch (status)
        {
            case StatusOk: return "OK";
            case StatusEnd: return "no SD card found, or SD access missing from cos.xml";
            case StatusPermissionError: return "permission error, check the cos.xml FS mask";
            case StatusMediaError: return "media error";
            default: return "see FS_STATUS_* in cafe/fs.h";
        }
    }
}
