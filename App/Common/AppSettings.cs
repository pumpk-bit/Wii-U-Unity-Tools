using System.Text.Json;

namespace WiiUUnityTools;

/// <summary>What the app remembers: the game, and each game's builds folder and selected build.</summary>
internal sealed class AppSettings
{
    public string? Game { get; set; }
    public Dictionary<string, GameSettings> Games { get; set; } = [];
    public ProfilingSettings Profiling { get; set; } = new();
    public LoggingSettings Logging { get; set; } = new();
    /// <summary>Only set when the user chose one; otherwise %APPDATA%\WiiU-Unity-Tools\Manuals.</summary>
    public string? ManualsFolder { get; set; }
    /// <summary>The Cafe SDK's folder; otherwise CAFE_ROOT.</summary>
    public string? CafeSdk { get; set; }
    /// <summary>The folder of ffmpeg.exe and ffprobe.exe; otherwise they're looked for on PATH.</summary>
    public string? FfmpegFolder { get; set; }
    /// <summary>Edge or Chrome for the preview; otherwise the one Windows knows.</summary>
    public string? Browser { get; set; }
    /// <summary>The folder of CafeSDKDeluxe's cdecrypt.exe and cnuspacker.exe; otherwise each game's CafeSDKDeluxe folder.</summary>
    public string? CafeSdkDeluxe { get; set; }
    /// <summary>The retail common key, encrypted for this Windows user; otherwise WIIU_COMMON_KEY.</summary>
    public string? CommonKey { get; set; }
    /// <summary>System, Light or Dark; null is System.</summary>
    public string? Theme { get; set; }
    /// <summary>Whether the first-start window was shown.</summary>
    public bool SetupSeen { get; set; }
    /// <summary>Whether Put in build no longer warns about regions the manual has no language for.</summary>
    public bool NoRegionWarning { get; set; }

    internal static string FilePath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WiiU-Unity-Tools", "settings.json");

    public GameSettings For(string game)
    {
        // Windows paths don't care about case, dictionary keys do.
        var key = Games.Keys.FirstOrDefault(k => k.Equals(game, StringComparison.OrdinalIgnoreCase)) ?? game;
        if (!Games.TryGetValue(key, out var settings) || settings is null) Games[key] = settings = new GameSettings();
        return settings;
    }

    public static AppSettings Load()
    {
        try
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
            settings.Games ??= [];
            settings.Profiling ??= new ProfilingSettings();
            settings.Logging ??= new LoggingSettings();
            return settings;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new AppSettings(); }
    }

    /// <summary>False when the file can't be written; the app works on without it.</summary>
    public bool Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            SafeFile.Write(FilePath, System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })));
            AppPaths.Saved(this);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}

internal sealed class LoggingSettings
{
    /// <summary>usb or tcp.</summary>
    public string Source { get; set; } = "usb";
    /// <summary>Used when the CAT-R tools aren't installed; theirs otherwise.</summary>
    public string? Port { get; set; }
    public int Baud { get; set; } = SerialLog.DefaultBaud;
}

internal sealed class ProfilingSettings
{
    public bool Save { get; set; }
    /// <summary>Only set when the user chose one; otherwise %APPDATA%\WiiU-Unity-Tools\Profiles.</summary>
    public string? Folder { get; set; }
}

internal sealed class GameSettings
{
    /// <summary>Only set when the user chose one; otherwise the game's own Builds folder is used.</summary>
    public string? BuildsFolder { get; set; }
    public string? SelectedBuild { get; set; }
    /// <summary>The build updates were last made for, and whether an update was what was made.</summary>
    public string? BaseBuild { get; set; }
    public bool MakeUpdate { get; set; }
    /// <summary>Whether a retail image was what was made last.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("Retail")] // the name settings.json has always used
    public bool MakeRetail { get; set; }
}
