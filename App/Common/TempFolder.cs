using System.ComponentModel;
using System.Diagnostics;

namespace WiiUUnityTools;

/// <summary>A temporary folder of its own, for what ffmpeg makes.</summary>
internal sealed class TempFolder : IDisposable
{
    private int count;

    private static readonly string Root = Path.Combine(Path.GetTempPath(), "WiiU-Unity-Tools");

    public static string RootFolder => Root;

    public string Folder { get; } = Path.Combine(Root, Guid.NewGuid().ToString("N"));

    /// <summary>Deletes what was left when the app couldn't close as usual. Not while it runs a second time: the other one may be using them.</summary>
    public static void CleanUp()
    {
        try
        {
            using var me = Process.GetCurrentProcess();
            var all = Process.GetProcessesByName(me.ProcessName);
            foreach (var one in all) one.Dispose();
            if (all.Length == 1) CleanUp(Root, me.StartTime.ToUniversalTime());
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
    }

    /// <summary>Those made before that time. A file that is in use stays, for the next time.</summary>
    internal static void CleanUp(string root, DateTime before)
    {
        try
        {
            foreach (var old in new DirectoryInfo(root).EnumerateDirectories().Where(d => Guid.TryParseExact(d.Name, "N", out _) && d.CreationTimeUtc < before && (d.Attributes & FileAttributes.ReparsePoint) == 0).ToArray()) Delete(old);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void Delete(DirectoryInfo folder)
    {
        try
        {
            foreach (var inside in folder.GetFileSystemInfos())
            {
                // A link to a folder goes, not what is in it.
                if (inside is DirectoryInfo sub && (sub.Attributes & FileAttributes.ReparsePoint) == 0) Delete(sub);
                else DeleteOne(inside);
            }
            folder.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

        static void DeleteOne(FileSystemInfo one)
        {
            try { one.Delete(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public string NewFile(string extension)
    {
        Directory.CreateDirectory(Folder);
        return Path.Combine(Folder, $"{Interlocked.Increment(ref count)}{extension}");
    }

    public static void Delete(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        try { if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
