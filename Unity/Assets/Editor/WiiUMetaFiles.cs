using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEngine;

// Replaces the SDK's default boot sound, e-manual, icon and boot screens in the build's meta folder with the project's own.
// Unity copies the SDK defaults from system/bin/ghs/cafe/meta into <build>/meta, and
// createMaster.cmd packs that folder (CAFE_META_DIR), so overwriting them here is enough.
// Like WiiUSdCardCosPatch, this only affects Unpackaged output.
//
// Put the files in <project>/WiiUMeta (outside Assets, so they aren't imported):
//   bootSound.wav   ~ converted to bootSound.btsnd (any PCM/float WAV; resampled to 48 kHz stereo, max 20 s).
//                     A loop point in the WAV's smpl chunk is used as the btsnd loop start, otherwise 0.
//   bootSound.btsnd ~ copied as-is (used if there is no bootSound.wav)
//   Manual.bfma     ~ copied as-is
//   Manual/         ~ packed into Manual.bfma (used if there is no Manual.bfma):
//     USA_en/, EUR_en/, JPN_ja/ ...  ~ one unzipped EPUB per region_language (mimetype, META-INF/, OEBPS/ ...),
//                                      zipped to <name>_Manual.epub. A ready <name>_Manual.epub file works too.
//     bgm.sqsa                        ~ optional background music for the viewer
//     BfmaInfo.xml                    ~ optional; generated from the language names if missing
//   iconTex.png / .jpg / .tga        ~ HOME Menu icon, 128x128 (scaled if needed). Unity never writes this file,
//                                      so without it mastering falls back to the SDK's "DUMMY" icon.
//                                      If missing, the Default Icon from Player Settings is used.
//   bootTvTex.png / .jpg / .tga      ~ TV boot screen, 1280x720. Overrides Player Settings > TV Startup Screen.
//   bootDrcTex.png / .jpg / .tga     ~ GamePad boot screen, 854x480. Overrides GamePad Startup Screen.
//   TitleID.txt                      ~ a 16-digit hex title ID, e.g. 000500001F6FF000. Written into code/app.xml and
//                                      meta/meta.xml (title_id, and group_id = the unique ID, as retail titles do).
//
// EPUB (HTML) manuals only open for title IDs on the HOME Button Menu's list (see OpensHtmlManual); other titles
// get the e-Manual app, which can't read them (error 150-1021). The build warns about that combination.
//
// The TGAs are written like the SDK's: uncompressed, bottom-up BGR(A), TGA 2.0 footer;
// iconTex is 32-bit with alpha, the boot screens 24-bit.
//
// Manual.bfma layout (from Super Mario Maker's): a big-endian SARC holding the EPUBs, bgm.sqsa and BfmaInfo.xml.
// The e-manual viewer is WebKit; pages can read wiiuEpub.platform / .region / .language.
public static class WiiUMetaFiles
{
    const int BtsndRate = 48000;
    const float BtsndMaxSeconds = 20f;

    static string SourceDir
    {
        get { return Path.Combine(Path.GetDirectoryName(Application.dataPath), "WiiUMeta"); }
    }

    [PostProcessBuild(1001)]
    public static void OnPostprocessBuild(BuildTarget target, string installPath)
    {
        if (target != BuildTarget.WiiU)
            return;

        string metaDir = Path.Combine(installPath, "meta");
        if (!Directory.Exists(metaDir))
        {
            Debug.LogWarning("WiiUMetaFiles: " + metaDir + " not found, boot sound / manual not replaced");
            return;
        }

        ApplyTitleId(installPath, metaDir);

        string wav = Path.Combine(SourceDir, "bootSound.wav");
        string btsnd = Path.Combine(SourceDir, "bootSound.btsnd");
        if (File.Exists(wav))
        {
            WavToBtsnd(wav, Path.Combine(metaDir, "bootSound.btsnd"));
        }
        else if (File.Exists(btsnd))
        {
            File.Copy(btsnd, Path.Combine(metaDir, "bootSound.btsnd"), true);
            Debug.Log("WiiUMetaFiles: copied " + btsnd);
        }

        string manual = Path.Combine(SourceDir, "Manual.bfma");
        string manualDir = Path.Combine(SourceDir, "Manual");
        if (File.Exists(manual))
        {
            File.Copy(manual, Path.Combine(metaDir, "Manual.bfma"), true);
            Debug.Log("WiiUMetaFiles: copied " + manual);
        }
        else if (Directory.Exists(manualDir))
        {
            PackManual(manualDir, Path.Combine(metaDir, "Manual.bfma"), ReadProductCode(Path.Combine(metaDir, "meta.xml")));
        }
        CheckManualViewer(metaDir);

        if (!WriteMetaImage("iconTex", 128, 128, true, metaDir))
        {
            Texture2D[] icons = PlayerSettings.GetIconsForTargetGroup(BuildTargetGroup.Unknown);
            if (icons.Length > 0 && icons[0] != null)
            {
                WriteTga(icons[0], 128, 128, true, Path.Combine(metaDir, "iconTex.tga"));
                Debug.Log("WiiUMetaFiles: wrote iconTex.tga from the Player Settings default icon");
            }
            else
            {
                Debug.LogWarning("WiiUMetaFiles: no WiiUMeta/iconTex.png and no default icon in Player Settings, the HOME Menu shows the SDK's DUMMY icon");
            }
        }
        WriteMetaImage("bootTvTex", 1280, 720, false, metaDir);
        WriteMetaImage("bootDrcTex", 854, 480, false, metaDir);
    }

    // The HOME Button Menu opens EPUB manuals in the browser (":manual") only for these unique IDs,
    // (title ID >> 8) & 0xFFFFF; every other title gets the e-Manual app. Read from the retail HBM v197.
    public static bool OpensHtmlManual(ulong titleId)
    {
        uint unique = (uint)(titleId >> 8) & 0xFFFFF;
        return (unique >= 0xF6000 && unique <= 0xF6FFF)    // Paper Mario: Color Splash is 0xF600A
            || (unique >= 0x018DB && unique <= 0x018DD)    // Super Mario Maker is 0x018DD
            || unique == 0xF9A77;
    }

    // WiiUMeta/TitleID.txt -> title_id and group_id in code/app.xml and meta/meta.xml.
    static void ApplyTitleId(string installPath, string metaDir)
    {
        string file = Path.Combine(SourceDir, "TitleID.txt");
        if (!File.Exists(file))
            return;
        string text = File.ReadAllText(file).Trim();
        ulong id;
        if (text.Length != 16 || !ulong.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out id))
        {
            Debug.LogError("WiiUMetaFiles: " + file + " must hold a 16-digit hex title ID such as 000500001F6FF000");
            return;
        }
        string titleId = id.ToString("X16");
        string groupId = ((uint)(id >> 8) & 0xFFFFF).ToString("X8");
        foreach (string xml in new[] { Path.Combine(Path.Combine(installPath, "code"), "app.xml"), Path.Combine(metaDir, "meta.xml") })
        {
            if (!SetXmlValue(xml, "title_id", titleId) || !SetXmlValue(xml, "group_id", groupId))
                Debug.LogError("WiiUMetaFiles: could not set the title ID in " + xml);
        }
        Debug.Log(string.Format("WiiUMetaFiles: title ID {0}, group ID {1} (HTML manuals {2})",
            titleId, groupId, OpensHtmlManual(id) ? "open in the browser" : "not supported, use a layout manual"));
    }

    static bool SetXmlValue(string path, string tag, string value)
    {
        if (!File.Exists(path))
            return false;
        string text = File.ReadAllText(path);
        var re = new Regex("(<" + tag + "[^>]*>)[^<]*(</" + tag + ">)");
        if (!re.IsMatch(text))
            return false;
        File.WriteAllText(path, re.Replace(text, "${1}" + value + "${2}", 1), new UTF8Encoding(false));
        return true;
    }

    static string ReadXmlValue(string path, string tag)
    {
        if (!File.Exists(path))
            return null;
        Match m = Regex.Match(File.ReadAllText(path), "<" + tag + "[^>]*>([^<]*)</" + tag + ">");
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    // Warns when the build's manual is an EPUB but the title ID would open it in the e-Manual app.
    static void CheckManualViewer(string metaDir)
    {
        string bfma = Path.Combine(metaDir, "Manual.bfma");
        if (!File.Exists(bfma))
            return;
        byte[] head = new byte[Math.Min(65536, (int)new FileInfo(bfma).Length)];
        using (FileStream s = File.OpenRead(bfma))
            s.Read(head, 0, head.Length);
        if (Encoding.ASCII.GetString(head).IndexOf("_Manual.epub", StringComparison.Ordinal) < 0)
            return;     // a layout manual: works for every title
        string text = ReadXmlValue(Path.Combine(metaDir, "meta.xml"), "title_id");
        ulong id;
        if (text == null || !ulong.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out id))
            return;
        if (!OpensHtmlManual(id))
            Debug.LogWarning(string.Format("WiiUMetaFiles: the manual is an EPUB (HTML) manual, but title ID {0} isn't on the HOME Button Menu's list, " +
                "so it opens in the e-Manual app and fails with error 150-1021. Put a listed ID in WiiUMeta/TitleID.txt " +
                "(unique ID 0xF6000-0xF6FFF, e.g. 000500001F6FF000) or use a layout manual.", id.ToString("X16")));
    }

    // Looks for WiiUMeta/<name>.tga (copied) or .png / .jpg (converted). Returns false if none exists.
    static bool WriteMetaImage(string name, int width, int height, bool alpha, string metaDir)
    {
        string dst = Path.Combine(metaDir, name + ".tga");
        string tga = Path.Combine(SourceDir, name + ".tga");
        if (File.Exists(tga))
        {
            File.Copy(tga, dst, true);
            Debug.Log("WiiUMetaFiles: copied " + tga);
            return true;
        }
        foreach (string ext in new[] { ".png", ".jpg", ".jpeg" })
        {
            string src = Path.Combine(SourceDir, name + ext);
            if (!File.Exists(src))
                continue;
            Texture2D tex = new Texture2D(2, 2);
            if (!tex.LoadImage(File.ReadAllBytes(src)))
            {
                Debug.LogError("WiiUMetaFiles: could not read " + src);
                return false;
            }
            WriteTga(tex, width, height, alpha, dst);
            Debug.Log(string.Format("WiiUMetaFiles: wrote {0}.tga ({1}x{2}) from {3} ({4}x{5})", name, width, height, src, tex.width, tex.height));
            UnityEngine.Object.DestroyImmediate(tex);
            return true;
        }
        return false;
    }

    // Scales any texture (readable or not) through a RenderTexture and writes an SDK-style TGA.
    public static void WriteTga(Texture source, int width, int height, bool alpha, string path)
    {
        RenderTexture rt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        RenderTexture previous = RenderTexture.active;
        Graphics.Blit(source, rt);
        RenderTexture.active = rt;
        Texture2D scaled = new Texture2D(width, height, TextureFormat.RGBA32, false);
        scaled.ReadPixels(new Rect(0, 0, width, height), 0, 0);
        RenderTexture.active = previous;
        RenderTexture.ReleaseTemporary(rt);

        // GetPixels32 starts at the bottom row, which is the order a bottom-up TGA stores.
        Color32[] pixels = scaled.GetPixels32();
        UnityEngine.Object.DestroyImmediate(scaled);
        File.WriteAllBytes(path, EncodeTga(pixels, width, height, alpha));
    }

    public static byte[] EncodeTga(Color32[] bottomUp, int width, int height, bool alpha)
    {
        int bpp = alpha ? 4 : 3;
        byte[] o = new byte[18 + width * height * bpp + 26];
        o[2] = 2;                                   // uncompressed true-color
        o[12] = (byte)width; o[13] = (byte)(width >> 8);
        o[14] = (byte)height; o[15] = (byte)(height >> 8);
        o[16] = (byte)(bpp * 8);
        o[17] = (byte)(alpha ? 8 : 0);              // alpha bits, bottom-left origin
        int p = 18;
        foreach (Color32 c in bottomUp)
        {
            o[p++] = c.b; o[p++] = c.g; o[p++] = c.r;
            if (alpha)
                o[p++] = c.a;
        }
        // TGA 2.0 footer: no extension or developer area
        byte[] sig = Encoding.ASCII.GetBytes("TRUEVISION-XFILE.");
        Array.Copy(sig, 0, o, p + 8, sig.Length);
        return o;
    }

    [MenuItem("Tools/Wii U/Pack Manual folder to bfma...")]
    static void PackManualMenu()
    {
        string dir = EditorUtility.OpenFolderPanel("Manual folder", SourceDir, "Manual");
        if (string.IsNullOrEmpty(dir))
            return;
        string output = EditorUtility.SaveFilePanel("Save bfma", SourceDir, "Manual", "bfma");
        if (!string.IsNullOrEmpty(output))
            PackManual(dir, output, null);
    }

    public static void PackManual(string dir, string bfmaPath, string productCode)
    {
        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        var langs = new List<string>();

        foreach (string sub in Directory.GetDirectories(dir))
        {
            string name = Path.GetFileName(sub);
            files[name + "_Manual.epub"] = ZipEpub(sub);
            langs.Add(name);
        }
        foreach (string file in Directory.GetFiles(dir, "*_Manual.epub"))
        {
            string name = Path.GetFileName(file);
            string lang = name.Substring(0, name.Length - "_Manual.epub".Length);
            if (langs.Contains(lang))
                continue;   // the folder wins
            files[name] = File.ReadAllBytes(file);
            langs.Add(lang);
        }
        if (langs.Count == 0)
        {
            Debug.LogWarning("WiiUMetaFiles: no language folders or *_Manual.epub in " + dir + ", manual not packed");
            return;
        }

        string bgm = Path.Combine(dir, "bgm.sqsa");
        if (File.Exists(bgm))
            files["bgm.sqsa"] = File.ReadAllBytes(bgm);

        string info = Path.Combine(dir, "BfmaInfo.xml");
        files["BfmaInfo.xml"] = File.Exists(info) ? File.ReadAllBytes(info) : BfmaInfo(langs, productCode);

        File.WriteAllBytes(bfmaPath, Sarc(files));
        Debug.Log(string.Format("WiiUMetaFiles: packed {0} ({1}) into {2}", dir, string.Join(", ", langs.ToArray()), bfmaPath));
    }

    // Same shape as the BfmaInfo.xml in retail manuals (UTF-8 without BOM, CRLF).
    static byte[] BfmaInfo(List<string> langs, string productCode)
    {
        string firstRegion = langs[0].Split('_')[0];
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n");
        sb.Append("<bfmaInfo xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\" version=\"1.0.0\" xmlns=\"http://www.nintendo.co.jp/sdd/2010/page\">\r\n");
        sb.Append("  <body>\r\n");
        sb.Append("    <productCodeAll>" + (productCode != null ? productCode + "-" + firstRegion + "-00" : "WUP-X-XXXX-XXX") + "</productCodeAll>\r\n");
        sb.Append("    <langDataSet>\r\n");
        foreach (string lang in langs)
        {
            string[] parts = lang.Split('_');
            sb.Append("      <langData>\r\n");
            sb.Append("        <langInfo>" + lang + "</langInfo>\r\n");
            sb.Append("        <regionInfo>" + parts[0] + "</regionInfo>\r\n");
            sb.Append("        <langName>" + (parts.Length > 1 ? parts[1] : lang) + "</langName>\r\n");
            sb.Append("      </langData>\r\n");
        }
        sb.Append("    </langDataSet>\r\n");
        sb.Append("  </body>\r\n");
        sb.Append("</bfmaInfo>\r\n");
        return new UTF8Encoding(false).GetBytes(sb.ToString());
    }

    static string ReadProductCode(string metaXml)
    {
        if (!File.Exists(metaXml))
            return null;
        string text = File.ReadAllText(metaXml);
        int start = text.IndexOf("<product_code");
        if (start < 0)
            return null;
        start = text.IndexOf('>', start) + 1;
        int end = text.IndexOf('<', start);
        return end > start ? text.Substring(start, end - start).Trim() : null;
    }

    // Big-endian SARC as in retail Manual.bfma files: nodes sorted by name hash (multiplier 0x65),
    // names and file data 4-byte aligned, no padding after the last file.
    static byte[] Sarc(IDictionary<string, byte[]> files)
    {
        const uint mult = 0x65;
        var entries = new List<KeyValuePair<uint, string>>();
        foreach (string name in files.Keys)
        {
            uint h = 0;
            foreach (byte b in Encoding.UTF8.GetBytes(name))
                h = h * mult + (uint)(sbyte)b;
            entries.Add(new KeyValuePair<uint, string>(h, name));
        }
        entries.Sort((a, b) => a.Key.CompareTo(b.Key));

        var names = new MemoryStream();
        var nameOffsets = new int[entries.Count];
        for (int i = 0; i < entries.Count; i++)
        {
            nameOffsets[i] = (int)names.Length;
            byte[] n = Encoding.UTF8.GetBytes(entries[i].Value);
            names.Write(n, 0, n.Length);
            do names.WriteByte(0); while (names.Length % 4 != 0);
        }

        int dataOffset = 0x14 + 0xC + entries.Count * 16 + 8 + (int)names.Length;
        var starts = new int[entries.Count];
        int pos = 0;
        for (int i = 0; i < entries.Count; i++)
        {
            pos = (pos + 3) & ~3;
            starts[i] = pos;
            pos += files[entries[i].Value].Length;
        }

        var o = new MemoryStream();
        var w = new BigEndianWriter(o);
        w.Ascii("SARC"); w.U16(0x14); w.U16(0xFEFF); w.U32((uint)(dataOffset + pos)); w.U32((uint)dataOffset); w.U16(0x100); w.U16(0);
        w.Ascii("SFAT"); w.U16(0xC); w.U16((ushort)entries.Count); w.U32(mult);
        for (int i = 0; i < entries.Count; i++)
        {
            int len = files[entries[i].Value].Length;
            w.U32(entries[i].Key); w.U32(0x01000000u | (uint)(nameOffsets[i] / 4)); w.U32((uint)starts[i]); w.U32((uint)(starts[i] + len));
        }
        w.Ascii("SFNT"); w.U16(8); w.U16(0);
        names.WriteTo(o);
        for (int i = 0; i < entries.Count; i++)
        {
            while (o.Length < dataOffset + starts[i])
                o.WriteByte(0);
            byte[] f = files[entries[i].Value];
            o.Write(f, 0, f.Length);
        }
        return o.ToArray();
    }

    // Uncompressed zip of an EPUB folder, mimetype first as EPUB requires.
    static byte[] ZipEpub(string dir)
    {
        var paths = new List<string>();
        foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            paths.Add(f.Substring(dir.Length + 1).Replace('\\', '/'));
        paths.Sort(StringComparer.Ordinal);
        if (paths.Remove("mimetype"))
            paths.Insert(0, "mimetype");
        else
            Debug.LogWarning("WiiUMetaFiles: " + dir + " has no mimetype file, not a valid EPUB");

        var o = new MemoryStream();
        var central = new MemoryStream();
        var w = new LittleEndianWriter(o);
        var c = new LittleEndianWriter(central);
        const ushort dosTime = 0, dosDate = (2015 - 1980) << 9 | 1 << 5 | 1;
        foreach (string path in paths)
        {
            byte[] data = File.ReadAllBytes(Path.Combine(dir, path));
            byte[] name = Encoding.UTF8.GetBytes(path);
            uint crc = Crc32(data);
            uint offset = (uint)o.Length;

            w.U32(0x04034b50); w.U16(10); w.U16(0x800); w.U16(0); w.U16(dosTime); w.U16(dosDate);
            w.U32(crc); w.U32((uint)data.Length); w.U32((uint)data.Length); w.U16((ushort)name.Length); w.U16(0);
            o.Write(name, 0, name.Length);
            o.Write(data, 0, data.Length);

            c.U32(0x02014b50); c.U16(20); c.U16(10); c.U16(0x800); c.U16(0); c.U16(dosTime); c.U16(dosDate);
            c.U32(crc); c.U32((uint)data.Length); c.U32((uint)data.Length); c.U16((ushort)name.Length);
            c.U16(0); c.U16(0); c.U16(0); c.U16(0); c.U32(0); c.U32(offset);
            central.Write(name, 0, name.Length);
        }
        uint centralOffset = (uint)o.Length;
        central.WriteTo(o);
        w.U32(0x06054b50); w.U16(0); w.U16(0); w.U16((ushort)paths.Count); w.U16((ushort)paths.Count);
        w.U32((uint)central.Length); w.U32(centralOffset); w.U16(0);
        return o.ToArray();
    }

    static uint[] crcTable;

    static uint Crc32(byte[] data)
    {
        if (crcTable == null)
        {
            crcTable = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint v = n;
                for (int k = 0; k < 8; k++)
                    v = (v & 1) != 0 ? 0xEDB88320u ^ (v >> 1) : v >> 1;
                crcTable[n] = v;
            }
        }
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in data)
            crc = crcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    class BigEndianWriter
    {
        readonly Stream s;
        public BigEndianWriter(Stream s) { this.s = s; }
        public void U16(ushort v) { s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v); }
        public void U32(uint v) { U16((ushort)(v >> 16)); U16((ushort)v); }
        public void Ascii(string t) { foreach (char ch in t) s.WriteByte((byte)ch); }
    }

    class LittleEndianWriter
    {
        readonly Stream s;
        public LittleEndianWriter(Stream s) { this.s = s; }
        public void U16(ushort v) { s.WriteByte((byte)v); s.WriteByte((byte)(v >> 8)); }
        public void U32(uint v) { U16((ushort)v); U16((ushort)(v >> 16)); }
    }

    [MenuItem("Tools/Wii U/Convert WAV to btsnd...")]
    static void ConvertMenu()
    {
        string wav = EditorUtility.OpenFilePanel("Boot sound WAV", SourceDir, "wav");
        if (string.IsNullOrEmpty(wav))
            return;
        string output = EditorUtility.SaveFilePanel("Save btsnd", Path.GetDirectoryName(wav), "bootSound", "btsnd");
        if (!string.IsNullOrEmpty(output))
            WavToBtsnd(wav, output);
    }

    // btsnd: u32 BE 2, u32 BE loop start (in sample frames), then 48 kHz stereo s16 big-endian PCM.
    // Layout read from the SDK's default bootSound.btsnd.
    public static void WavToBtsnd(string wavPath, string btsndPath)
    {
        byte[] data = File.ReadAllBytes(wavPath);   // also read for the smpl loop point below
        AudioClip clip = WavLoader.Load(wavPath);
        int channels = clip.channels;
        int inRate = clip.frequency;
        int inFrames = clip.samples;
        float[] input = new float[inFrames * channels];
        clip.GetData(input, 0);
        UnityEngine.Object.DestroyImmediate(clip);

        double step = (double)inRate / BtsndRate;
        int frames = (int)(inFrames / step);
        int maxFrames = (int)(BtsndMaxSeconds * BtsndRate);
        if (frames > maxFrames)
        {
            Debug.LogWarning(string.Format("WiiUMetaFiles: {0} is {1:F1}s, cut to {2}s", wavPath, frames / (float)BtsndRate, BtsndMaxSeconds));
            frames = maxFrames;
        }

        int loop = (int)(SmplLoopStart(data) / step);
        if (loop >= frames)
            loop = 0;

        byte[] output = new byte[8 + frames * 4];
        PutU32(output, 0, 2);
        PutU32(output, 4, (uint)loop);

        int last = inFrames - 1;
        for (int i = 0; i < frames; i++)
        {
            // Linear resampling; mono is copied to both channels, channels past 2 are dropped.
            double pos = i * step;
            int a = Math.Min((int)pos, last);
            int b = Math.Min(a + 1, last);
            float t = (float)(pos - a);
            for (int c = 0; c < 2; c++)
            {
                int src = Math.Min(c, channels - 1);
                float v = input[a * channels + src] * (1 - t) + input[b * channels + src] * t;
                int s = Mathf.Clamp(Mathf.RoundToInt(v * 32767f), -32768, 32767);
                int o = 8 + (i * 2 + c) * 2;
                output[o] = (byte)(s >> 8);
                output[o + 1] = (byte)s;
            }
        }

        File.WriteAllBytes(btsndPath, output);
        Debug.Log(string.Format("WiiUMetaFiles: wrote {0} ({1:F1}s, loop at {2:F2}s) from {3} ({4} ch, {5} Hz)",
            btsndPath, frames / (float)BtsndRate, loop / (float)BtsndRate, wavPath, channels, inRate));
    }

    // Start of the first loop in a WAV "smpl" chunk, in source sample frames, or 0.
    static int SmplLoopStart(byte[] d)
    {
        int p = 12;
        while (p + 8 <= d.Length)
        {
            int size = d[p + 4] | d[p + 5] << 8 | d[p + 6] << 16 | d[p + 7] << 24;
            if (d[p] == 's' && d[p + 1] == 'm' && d[p + 2] == 'p' && d[p + 3] == 'l' && size >= 60 && p + 8 + 60 <= d.Length)
            {
                int body = p + 8;
                int loops = d[body + 28] | d[body + 29] << 8 | d[body + 30] << 16 | d[body + 31] << 24;
                if (loops > 0)
                    return d[body + 44] | d[body + 45] << 8 | d[body + 46] << 16 | d[body + 47] << 24;
                return 0;
            }
            if (size < 0)
                break;
            p += 8 + size + (size & 1);
        }
        return 0;
    }

    static void PutU32(byte[] d, int p, uint v)
    {
        d[p] = (byte)(v >> 24);
        d[p + 1] = (byte)(v >> 16);
        d[p + 2] = (byte)(v >> 8);
        d[p + 3] = (byte)v;
    }
}
