using System.Globalization;

namespace WiiUUnityTools;

/// <summary>
/// One backup folder for one change to a build: made the first time something is kept in it, so a change of several
/// files keeps them all together and a change that replaces nothing makes no folder.
/// </summary>
internal sealed class BuildBackup(string buildFolder, string name = BuildFiles.MetaBackupFolder)
{
    private string? folder;
    public string Folder => folder ??= BuildFiles.NewBackup(buildFolder, name);
}

/// <summary>Replaces files of a build, keeping the ones before.</summary>
internal static class BuildFiles
{
    /// <summary>Where replaced files of the meta folder (icon, boot sound, movie, manual…) are kept.</summary>
    public const string MetaBackupFolder = "_MetaBackup";

    /// <summary>A new folder for what is about to be replaced. In the build's own folder: files in code and meta can end up in the image.</summary>
    public static string NewBackup(string buildFolder, string name)
    {
        var root = Path.Combine(buildFolder, name);
        var stamp = DateTime.Now.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture);
        var backup = Path.Combine(root, stamp);
        for (var n = 2; Directory.Exists(backup); n++) backup = Path.Combine(root, $"{stamp} ({n})");
        Directory.CreateDirectory(backup);
        return backup;
    }

    /// <summary>Saves the old file, then writes the new one. False when the file is the same already.</summary>
    /// <param name="from">For a file that isn't in the build: where it is, for the backup's name.</param>
    /// <param name="backup">The backup of the change this is part of; a new one when null.</param>
    public static bool Replace(string buildFolder, string file, byte[] data, string? from = null, BuildBackup? backup = null)
    {
        var there = File.Exists(file);
        if (there && File.ReadAllBytes(file).AsSpan().SequenceEqual(data)) return false;
        if (there)
        {
            var name = Path.GetFileName(file);
            File.Copy(file, Path.Combine((backup ?? new BuildBackup(buildFolder)).Folder, from is null ? name : $"{Path.GetFileNameWithoutExtension(name)} ({from}){Path.GetExtension(name)}"));
        }
        // Written first in the build's own folder, not in meta, whose files can end up in the image.
        SafeFile.Write(file, data, buildFolder);
        return true;
    }
}
