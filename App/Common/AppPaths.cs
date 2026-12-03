using Microsoft.Win32;

namespace WiiUUnityTools;

/// <summary>
/// Where the app keeps its files, and where it finds the programs it uses: what the Settings page says, or else
/// the usual places.
/// </summary>
internal static class AppPaths
{
    public const string ManualsName = "Manuals", RecordingsName = "Profiles";

    private static AppSettings? now;

    /// <summary>The settings as last loaded or saved.</summary>
    public static AppSettings Now => now ??= AppSettings.Load();

    internal static void Saved(AppSettings settings) => now = settings;

    /// <summary>Forgets them, so that they're read again.</summary>
    internal static void Forget() => now = null;

    // ------------------------------------------------------------ folders

    /// <summary>The default home of the app's files: %APPDATA%\WiiU-Unity-Tools, with the settings.</summary>
    public static string DataFolder
    {
        get => dataFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WiiU-Unity-Tools");
        set => dataFolder = value;
    }
    private static string? dataFolder;

    /// <summary>Where earlier versions kept a folder: Documents\WiiU-Unity-Tools, and before that next to the program, where updating the app can delete it.</summary>
    public static string[] OldFolders(string name) => dataFolder is not null ? [Path.Combine(AppContext.BaseDirectory, name)]
        : [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "WiiU-Unity-Tools", name), Path.Combine(AppContext.BaseDirectory, name)];

    public static string NewFolder(string name) => Path.Combine(DataFolder, name);

    /// <summary>The new place, unless only the old one has something in it.</summary>
    public static string DefaultFolder(string name) =>
        !Directory.Exists(NewFolder(name)) && OldFolders(name).FirstOrDefault(HasAny) is { } old ? old : NewFolder(name);

    /// <summary>Whether it's where an earlier version kept the folder by default.</summary>
    public static bool IsOld(string folder, string name) => OldFolders(name).Any(o => string.Equals(Path.GetFullPath(o).TrimEnd('\\'), Path.GetFullPath(folder).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));

    public static string Manuals => Now.ManualsFolder is { Length: > 0 } chosen ? chosen : DefaultFolder(ManualsName);

    /// <summary>Where each logging session is written.</summary>
    public static string Logs => NewFolder("Logs");

    public static string Recordings => Now.Profiling.Folder is { Length: > 0 } chosen ? chosen : DefaultFolder(RecordingsName);

    /// <summary>Whether the folder is in the program's own, which a new build of it can replace.</summary>
    public static bool IsNextToApp(string folder)
    {
        try
        {
            var app = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\') + '\\';
            return (Path.GetFullPath(folder).TrimEnd('\\') + '\\').StartsWith(app, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    public static bool HasAny(string folder)
    {
        try { return Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Why nothing can be saved in a folder, or null when it can. Makes it.</summary>
    public static string? Unusable(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            var test = Path.Combine(path, $".{Guid.NewGuid():N}.tmp");
            using (new FileStream(test, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return e.Message; }
    }

    // ------------------------------------------------------------ programs

    /// <summary>The Cafe SDK's folder: the chosen one, or CAFE_ROOT.</summary>
    public static string? CafeSdk
    {
        get
        {
            var root = Now.CafeSdk is { Length: > 0 } chosen ? chosen : Environment.GetEnvironmentVariable("CAFE_ROOT");
            if (string.IsNullOrWhiteSpace(root)) return null;
            try { return Path.GetFullPath(root.Trim().Trim('"')); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        }
    }

    /// <summary>A file of the SDK, by its path in it.</summary>
    public static string? SdkFile(params string[] parts) => CafeSdk is { } root ? Path.Combine([root, .. parts]) : null;

    public static readonly string[] Makecfmaster = ["system", "bin", "tool", "mastering", "makecfmaster.exe"];
    public static readonly string[] SdkMeta = ["system", "bin", "ghs", "cafe", "meta"];

    public static string SdkMissing => "The Cafe SDK wasn't found. Choose its folder on the Settings page, or set CAFE_ROOT.";

    /// <summary>ffmpeg.exe or ffprobe.exe: in the chosen folder, or on PATH. Null when it isn't there.</summary>
    public static string? Ffmpeg(string name)
    {
        if (Now.FfmpegFolder is { Length: > 0 } chosen) return File.Exists(Path.Combine(chosen, name + ".exe")) ? Path.Combine(chosen, name + ".exe") : null;
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => { try { return Path.Combine(d.Trim('"'), name + ".exe"); } catch (ArgumentException) { return ""; } })
            .FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// CafeSDKDeluxe's folder, with cdecrypt.exe and cnuspacker.exe: the chosen one, or the game's own CafeSDKDeluxe
    /// folder, where CafeSDKDeluxe is installed. Null when neither has them.
    /// </summary>
    public static string? Deluxe(string? gameFolder)
    {
        if (Now.CafeSdkDeluxe is { Length: > 0 } chosen) return RetailPacker.HasTools(chosen) ? chosen : null;
        var own = gameFolder is null ? null : Path.Combine(gameFolder, RetailPacker.DeluxeName);
        return RetailPacker.HasTools(own) ? own : null;
    }

    public static string DeluxeMissing => $"CafeSDKDeluxe wasn't found. Retail images need its {string.Join(" and ", RetailPacker.Tools)}: choose its folder on the Settings page.";

    /// <summary>The retail common key: the one entered on the Settings page, or WIIU_COMMON_KEY. Only when it's right.</summary>
    public static string? CommonKey
    {
        get
        {
            if (RetailPacker.Unprotect(Now.CommonKey) is { } kept && RetailPacker.IsCommonKey(kept)) return kept;
            var set = Environment.GetEnvironmentVariable(RetailPacker.KeyVariable);
            return RetailPacker.IsCommonKey(set) ? set!.Trim() : null;
        }
    }

    /// <summary>Where the key comes from, for the Settings page.</summary>
    public static string CommonKeyState =>
        RetailPacker.Unprotect(Now.CommonKey) is { } kept && RetailPacker.IsCommonKey(kept) ? "Entered here. Kept encrypted for this Windows user."
        : Now.CommonKey is { Length: > 0 } ? "The one entered here can't be read any more (another Windows user?). Enter it again."
        : Environment.GetEnvironmentVariable(RetailPacker.KeyVariable) is { Length: > 0 } set ? RetailPacker.IsCommonKey(set) ? $"From {RetailPacker.KeyVariable}." : $"{RetailPacker.KeyVariable} is set, but it isn't the Wii U common key."
        : "Not entered. Retail images need it.";

    public static string KeyMissing => "Retail images need the Wii U common key. Enter it on the Settings page.";

    /// <summary>Edge or Chrome for the preview of XHTML manuals: the chosen one, or the one Windows knows.</summary>
    public static string? Browser => Now.Browser is { Length: > 0 } chosen ? File.Exists(chosen) ? chosen : null : InstalledBrowser();

    public static string? InstalledBrowser() => InstalledBrowsers().FirstOrDefault();

    /// <summary>Edge and Chrome, those that are installed, Edge first.</summary>
    public static IEnumerable<string> InstalledBrowsers()
    {
        foreach (var name in new[] { "msedge.exe", "chrome.exe" })
            foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                using var key = root.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{name}");
                if (key?.GetValue("") is string path && File.Exists(path.Trim('"')))
                {
                    yield return path.Trim('"');
                    break;
                }
            }
    }
}
