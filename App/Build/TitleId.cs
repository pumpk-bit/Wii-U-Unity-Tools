using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace WiiUUnityTools;

/// <summary>
/// Which title IDs can have an XHTML manual. The HOME Menu has a list of unique IDs (the middle five digits) whose manuals
/// it opens in the browser. All others open in the e-Manual app, which stops with error 150-1021 at an XHTML manual.
/// </summary>
internal static class TitleId
{
    public const uint First = 0xF6000, Last = 0xF6FFF;
    /// <summary>The retail games are at the beginning of the range.</summary>
    private const uint FirstFree = 0xF6100;

    /// <summary>Every retail game whose manual opens in the browser (from WiiUBrew's title database). F9A77 isn't any known one's.</summary>
    public static readonly IReadOnlyDictionary<string, string> KnownRetailTitles = new (uint First, string Name)[]
    {
        (0x018DB, "Super Mario Maker"), (0xF6006, "Super Mario Maker (Media)"), (0xF6009, "Paper Mario: Color Splash"),
    }.SelectMany(g => new[] { "Japan", "Americas", "Europe" }.Select((region, n) => (Id: FromUnique(g.First + (uint)n), Name: $"{g.Name}, {region}")))
        .ToDictionary(g => g.Id, g => g.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>What Unity gives a new project, with group ID 00010000.</summary>
    public const string UnityDefault = "0005000011000000";

    public static bool IsUnityDefault(string? id) => string.Equals(id?.Trim(), UnityDefault, StringComparison.OrdinalIgnoreCase);

    public const string DefaultWarning = "Unity's default title ID: every game that keeps it is the same title on the console, so installing one replaces another, save data too.";

    public static uint Unique(string id) => (uint)(Convert.ToUInt64(id, 16) >> 8) & 0xFFFFF;

    public static string FromUnique(uint unique) => $"00050000{0x10000000 | unique << 8:X8}";

    public static bool IsId(string text) => text.Length == 16 && text.All(char.IsAsciiHexDigit);

    public static bool OpensXhtml(string id) => IsId(id) && Unique(id) is >= First and <= Last or >= 0x018DB and <= 0x018DD or 0xF9A77;

    /// <summary>One of the range that no game next to this one has.</summary>
    public static string Generate(IReadOnlyDictionary<string, string> used) => Generate(used, FirstFree, Last);

    /// <summary>The same, for a normal manual. No known title is there.</summary>
    public static string GenerateNormal(IReadOnlyDictionary<string, string> used) => Generate(used, 0xF2100, 0xF2FFF);

    private static string Generate(IReadOnlyDictionary<string, string> used, uint first, uint last)
    {
        for (; ; )
        {
            var id = FromUnique((uint)Random.Shared.Next((int)first, (int)last + 1));
            if (!used.ContainsKey(id)) return id;
        }
    }

    /// <summary>The title IDs of retail games and of the games in the same folder as this one, and who has them.</summary>
    public static Dictionary<string, string> Used(UnityGame game)
    {
        var used = new Dictionary<string, string>(KnownRetailTitles, StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var folder in Path.GetDirectoryName(game.Folder) is { } parent ? Directory.EnumerateDirectories(parent) : [game.Folder])
            {
                if (Project(folder) is { } id) used.TryAdd(id, Path.GetFileName(folder));
                var builds = Path.Combine(folder, "Builds");
                if (!Directory.Exists(builds)) continue;
                foreach (var build in Directory.EnumerateDirectories(builds))
                    if (Value(Path.Combine(build, "code", "app.xml"), InXml) is { } built) used.TryAdd(built, $"{Path.GetFileName(folder)} ({Path.GetFileName(build)})");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return used;
    }

    // ------------------------------------------------------------ the Unity project

    /// <summary>The title ID in an app.xml or meta.xml, as group 1.</summary>
    public const string InXml = "<title_id[^>]*>([0-9A-Fa-f]{16})<";
    private const string Setting = @"(?m)^(  wiiUTitleID: )([0-9A-Fa-f]{16})(?=\r?$)";
    private const string GroupSetting = @"(?m)^(  wiiUGroupID: )([0-9A-Fa-f]{8})(?=\r?$)";

    private const string SaveSetting = @"(?m)^(  wiiU{0}SaveSize: )([0-9]+)(?=\r?$)";

    private static string SettingsFile(string project) => Path.Combine(project, "ProjectSettings", "ProjectSettings.asset");
    private static string OverrideFile(string project) => Path.Combine(project, "WiiUMeta", "TitleID.txt");

    private static string? Value(string file, string pattern)
    {
        try { return Regex.Match(File.ReadAllText(file), pattern) is { Success: true } match ? match.Groups[^1].Value.ToUpperInvariant() : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The ID new builds get: the project's WiiUMeta/TitleID.txt, or Unity's own setting; null when it can't be read.</summary>
    public static string? Project(string project) =>
        File.Exists(Path.Combine(project, "Assets", "Editor", "WiiUMetaFiles.cs")) && Value(OverrideFile(project), @"^\s*([0-9A-Fa-f]{16})\s*$") is { } own ? own : Value(SettingsFile(project), Setting);

    /// <summary>Where the Unity project and a build don't agree: what Unity's next build would change. Empty when they agree or the project can't be read.</summary>
    public static List<string> Differences(string project, BuildXml build)
    {
        var differ = new List<string>();
        if (Project(project) is not { } id) return differ;
        if (!id.Equals(build.TitleId, StringComparison.OrdinalIgnoreCase)) differ.Add($"title ID {id}");
        if (Value(SettingsFile(project), GroupSetting) is { } group && uint.TryParse(group, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) && g != build.GroupId) differ.Add($"group ID {group}");
        foreach (var (kind, bytes) in new[] { ("Common", build.CommonSaveSize), ("Account", build.AccountSaveSize) })
            if (Value(SettingsFile(project), SaveSetting.Replace("{0}", kind)) is { } kb && ulong.TryParse(kb, NumberStyles.None, CultureInfo.InvariantCulture, out var k) && k * 1024 != bytes)
                differ.Add($"{(kind == "Common" ? "common" : "each user's")} save size {k} KB");
        return differ;
    }

    /// <summary>While the editor has the project open it writes its own settings back.</summary>
    public static bool IsOpenInUnity(string project)
    {
        var file = Path.Combine(project, "Temp", "UnityLockfile");
        if (!File.Exists(file)) return false;
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>Sets the ID, and the group ID that belongs to it unless another is given, in the project's settings. Everything else keeps its bytes.</summary>
    /// <param name="saveSizes">The common and account save sizes, in KB as Unity has them. Null leaves one as it is.</param>
    /// <exception cref="InvalidDataException">The settings aren't text.</exception>
    public static void SetProject(string project, string id, string backup, uint? group = null, (ulong? Common, ulong? Account) saveSizes = default)
    {
        var file = SettingsFile(project);
        var before = File.ReadAllBytes(file);
        var text = Encoding.Latin1.GetString(before);
        if (Regex.Count(text, Setting) != 1) throw new InvalidDataException("ProjectSettings.asset has no wiiUTitleID that can be changed. Set it in Unity's Player Settings.");
        text = Regex.Replace(text, Setting, m => m.Groups[1].Value + id);
        text = Regex.Replace(text, GroupSetting, m => m.Groups[1].Value + (group ?? Unique(id)).ToString("X8", CultureInfo.InvariantCulture));
        foreach (var (kind, size) in new[] { ("Common", saveSizes.Common), ("Account", saveSizes.Account) })
            if (size is { } kb) text = Regex.Replace(text, SaveSetting.Replace("{0}", kind), m => m.Groups[1].Value + kb.ToString(CultureInfo.InvariantCulture));
        File.WriteAllBytes(Path.Combine(backup, Path.GetFileName(file)), before);
        SafeFile.Write(file, Encoding.Latin1.GetBytes(text));
        // It comes before Unity's setting.
        if (!File.Exists(OverrideFile(project))) return;
        File.Copy(OverrideFile(project), Path.Combine(backup, Path.GetFileName(OverrideFile(project))));
        SafeFile.Write(OverrideFile(project), Encoding.ASCII.GetBytes(id + "\r\n"));
    }
}
