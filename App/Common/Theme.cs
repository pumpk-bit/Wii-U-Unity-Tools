using Microsoft.Win32;

namespace WiiUUnityTools;

/// <summary>Light or dark, chosen when the app starts: the Settings page's choice, or Windows' own.</summary>
internal static class Theme
{
    public const string System = "System", Light = "Light", Dark = "Dark";
    public static readonly string[] Choices = [System, Light, Dark];

    public static bool IsDark { get; private set; }

    /// <summary>Before any window is made: the colours are read when the controls are made.</summary>
    public static void Apply(string? choice)
    {
        IsDark = choice == Dark || choice != Light && WindowsIsDark();
#pragma warning disable WFO5001 // Windows' own controls in dark colours
        Application.SetColorMode(IsDark ? SystemColorMode.Dark : SystemColorMode.Classic);
#pragma warning restore WFO5001
    }

    public static bool WindowsIsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch (Exception e) when (e is global::System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
    }

    public static Color Pick(Color light, Color dark) => IsDark ? dark : light;
}
