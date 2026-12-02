using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace WiiUUnityTools;

/// <summary>
/// The videos of a manual that is put in a build. The console's player opens real files, so it can't play one that is inside
/// Manual.bfma: they're beside it in the meta folder, and the pages have their whole path. That has the title ID in it.
/// (/vol/meta_priv, where the manual's own pages are, only exists for the browser's own file client, not for the player's.)
/// </summary>
internal sealed partial class MetaVideos(string titleId) : IDisposable
{
    /// <summary>Where the manual is made. Videos that have to be copied are there until they're in the build.</summary>
    internal TempFolder Temporary { get; } = new();

    public void Dispose() => Temporary.Dispose();

    public const string Pattern = "manual_video_*.mp4";
    private readonly Dictionary<string, string> names = new(StringComparer.OrdinalIgnoreCase), called = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The videos, and their names in the meta folder.</summary>
    public IReadOnlyDictionary<string, string> Files => names;

    /// <summary>What the user knows a video as.</summary>
    public string NameOf(string file) => called.GetValueOrDefault(file, Path.GetFileName(file));

    public void Call(string file, string name) => called[Path.GetFullPath(file)] = name;

    public long Size => names.Keys.Sum(f => new FileInfo(f).Length);

    /// <summary>Takes a video in. Where a page finds it: in the console's memory or on USB storage, in the game or its update.</summary>
    public string[] Add(string file)
    {
        file = Path.GetFullPath(file);
        // Another video gets another name, so a page never finds an older one: the game and its update can have their own.
        if (!names.TryGetValue(file, out var name)) names[file] = name = $"manual_video_{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))[..8].ToLowerInvariant()}.mp4";
        var low = titleId[8..].ToLowerInvariant();
        return [.. from storage in new[] { "storage_mlc01", "storage_usb01" } from high in new[] { "00050000", "0005000e" } select $"file:///vol/{storage}/usr/title/{high}/{low}/meta/{name}", $"file:///vol/meta_priv/{name}"];
    }

    /// <summary>The videos beside it that a Manual.bfma names, and the title IDs they're for.</summary>
    /// <exception cref="InvalidDataException">It isn't a manual.</exception>
    public static (string[] Names, string[] Titles) In(byte[] manual)
    {
        var files = Sarc.Read(manual);
        if (!Epub.IsXhtml(files)) return ([], []);
        var found = new List<Match>();
        foreach (var code in Epub.Languages(files))
        {
            using var zip = new ZipArchive(new MemoryStream(Epub.Book(files, code)));
            foreach (var entry in zip.Entries.Where(e => Path.GetExtension(e.Name).ToLowerInvariant() is ".xhtml" or ".html" or ".htm" or ".js"))
            {
                using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
                found.AddRange(Address().Matches(reader.ReadToEnd()));
            }
        }
        return ([.. found.Select(m => m.Groups[2].Value).Distinct()], [.. found.Select(m => "00050000" + m.Groups[1].Value.ToUpperInvariant()).Distinct()]);
    }

    /// <summary>What is wrong with the videos of a build's manual, or null.</summary>
    public static string? Problem(string buildFolder, string titleId)
    {
        var meta = Path.Combine(buildFolder, "meta");
        var manual = Path.Combine(meta, "Manual.bfma");
        if (!File.Exists(manual)) return null;
        string[] wanted, titles;
        try { (wanted, titles) = In(File.ReadAllBytes(manual)); }
        catch (InvalidDataException) { return null; }
        if (wanted.FirstOrDefault(n => !File.Exists(Path.Combine(meta, n))) is { } missing) return $"The manual has a video that isn't in the build's meta folder ({missing}). Put the manual in the build again, on the Wii U Manual page.";
        if (titles.FirstOrDefault(t => !t[8..].Equals(titleId[8..], StringComparison.OrdinalIgnoreCase)) is { } other) return $"The manual's videos are for the title ID {other}, but the build's is {titleId}. Put the manual in the build again, on the Wii U Manual page.";
        return null;
    }

    /// <summary>Puts them in a build. The ones before that the new manual doesn't name are taken out; all are kept in the backup.</summary>
    public bool Put(string buildFolder, byte[] manual, BuildBackup? backup = null)
    {
        backup ??= new BuildBackup(buildFolder);
        var meta = Path.Combine(buildFolder, "meta");
        var changed = false;
        // Replace leaves a video that is the same already as it is.
        foreach (var (file, name) in names) changed |= BuildFiles.Replace(buildFolder, Path.Combine(meta, name), File.ReadAllBytes(file), backup: backup);
        var used = In(manual).Names;
        foreach (var old in Directory.EnumerateFiles(meta, Pattern).Where(f => !used.Contains(Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)).ToArray())
        {
            File.Move(old, Path.Combine(backup.Folder, Path.GetFileName(old)));
            changed = true;
        }
        return changed;
    }

    // ------------------------------------------------------------ the SDK

    /// <summary>
    /// The SDK only takes the files of the meta folder that it knows, and has 32 MiB for the manual. While this is there it also
    /// takes the videos, and has as much as is needed: it adds code/(program).ddf to its own layout. They get the manual's
    /// section, which the system's apps can read.
    /// </summary>
    /// <returns>Null when it isn't needed, or the build has a .ddf of its own.</returns>
    public static IDisposable? Layout(string buildFolder, string program, string sdkRoot, Action<string> say)
    {
        var meta = new DirectoryInfo(Path.Combine(buildFolder, "meta"));
        var found = meta.GetFiles(Pattern).OrderBy(f => f.Name, StringComparer.Ordinal).ToArray();
        var videos = found.Select(f => f.Name).ToArray();
        var size = found.Concat(meta.GetFiles("Manual.bfma")).Sum(f => f.Length + 0x7FFF & ~0x7FFFL);
        // In MiB, with one to spare: a little more is needed than the files have.
        var blocks = size > SdkSize - (1 << 20) ? ((size >> 20) + 2) * 32 : 0;
        if (videos.Length == 0 && blocks == 0) return null;
        var file = Path.Combine(buildFolder, "code", Path.GetFileNameWithoutExtension(program) + ".ddf");
        if (File.Exists(file) && !File.ReadAllText(file).StartsWith(Mark, StringComparison.Ordinal))
        {
            if (videos.Length > 0) say($"  The build has a {Path.GetFileName(file)} of its own, which must name the manual's videos: {string.Join(", ", videos)}");
            if (blocks > 0) say($"  The build has a {Path.GetFileName(file)} of its own, whose section MANUAL must have room for {size:N0} bytes.");
            return null;
        }
        // The SDK needs these in it, too.
        var sdk = File.ReadAllText(Path.Combine(sdkRoot, "system", "bin", "tool", "mastering", "resources", "default_nometarating.ddf"));
        var volume = VolumeLine().Matches(sdk).Select(m => m.Value.Trim()).ToArray();
        if (volume.Length != 2) throw new InvalidOperationException("The SDK's default_nometarating.ddf has no VolumeAddress and VolumeSize, so the manual's videos can't be put in the image.");
        string[] lines =
        [
            Mark, "[FST]", .. volume, "",
            .. blocks == 0 ? (string[])[] : ["[SectionList]", $"\"MANUAL\" = -2147483648, 0x{blocks:X8}", ""],
            .. videos.Length == 0 ? (string[])[] : ["[SectionAssign]", "2147483647 = \"meta/manual_video_*.mp4\", \"MANUAL\", 0x040", "", "[PathList]"],
            .. videos.Select((v, n) => $"MANUAL_VIDEO{n + 1}=\"meta\", \"$(CAFE_META_DIR)\\{v}\"")
        ];
        File.WriteAllText(file, string.Join("\r\n", lines) + "\r\n");
        if (videos.Length > 0) say($"  With the manual's videos: {string.Join(", ", videos)}");
        if (blocks > 0) say($"  The manual needs {size / 1048576.0:0.0} MB, so it gets {blocks / 32} MB in the image instead of the SDK's {SdkSize >> 20}.");
        return new LayoutFile(file);
    }

    private const long SdkSize = 0x400 * 0x8000;
    private const string Mark = ";WiiU-Unity-Tools: the manual's videos";

    private sealed class LayoutFile(string file) : IDisposable
    {
        public void Dispose() => TempFolder.Delete(file);
    }

    /// <summary>For a manual that was in a build: takes its videos from beside it into a book, and gives the pages their addresses in the book.</summary>
    public static void TakeBack(string book, string metaFolder, ICollection<string> notes)
    {
        var taken = false;
        var place = Path.Combine(Path.GetDirectoryName(ManualProject.Inside(book, Epub.PackageFile(book)))!, "video");
        foreach (var page in Directory.EnumerateFiles(book, "*", SearchOption.AllDirectories).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".xhtml" or ".html" or ".htm").ToArray())
        {
            var text = File.ReadAllText(page);
            var changed = Addresses().Replace(text, m =>
            {
                var name = m.Groups[2].Value;
                var from = Path.Combine(metaFolder, name);
                if (!File.Exists(from))
                {
                    notes.Add($"Not found beside the Manual.bfma: the video {name}");
                    return m.Value;
                }
                Directory.CreateDirectory(place);
                if (!File.Exists(Path.Combine(place, name))) File.Copy(from, Path.Combine(place, name));
                taken = true;
                return Path.GetRelativePath(Path.GetDirectoryName(page)!, Path.Combine(place, name)).Replace('\\', '/');
            });
            if (changed != text) File.WriteAllText(page, changed);
        }
        if (taken) Epub.AddMissing(book);
    }

    // All the addresses of one video.
    [GeneratedRegex(@"(?:file:///vol/[^\s""'<>]+/(manual_video_[0-9a-f]{8}\.mp4) )*file:///vol/[^\s""'<>]+/(manual_video_[0-9a-f]{8}\.mp4)")]
    private static partial Regex Addresses();

    [GeneratedRegex(@"file:///vol/storage_mlc01/usr/title/00050000/([0-9a-fA-F]{8})/meta/(manual_video_[0-9a-f]{8}\.mp4)")]
    private static partial Regex Address();

    [GeneratedRegex(@"(?m)^Volume(?:Address|Size)\s*=\s*0x[0-9A-Fa-f]+")]
    private static partial Regex VolumeLine();
}
