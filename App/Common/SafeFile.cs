namespace WiiUUnityTools;

/// <summary>Writing a file so that it is never left half written: the old one stays until the new one is complete.</summary>
internal static class SafeFile
{
    /// <param name="temporaryFolder">Where the new file is written first; next to the file when null.</param>
    public static void Write(string file, byte[] data, string? temporaryFolder = null)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(file))!;
        // A move to another drive is a copy, which can be left half done, so the new file is then written next to the old one.
        if (temporaryFolder is not null && !string.Equals(Path.GetPathRoot(Path.GetFullPath(temporaryFolder)), Path.GetPathRoot(folder), StringComparison.OrdinalIgnoreCase))
            temporaryFolder = null;
        var fresh = Path.Combine(temporaryFolder ?? folder, Path.GetFileName(file) + ".new");
        try
        {
            using (var stream = new FileStream(fresh, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(data);
                // On the disk before it replaces the old one, so that a power cut can't leave an empty file.
                stream.Flush(flushToDisk: true);
            }
            File.Move(fresh, file, overwrite: true);
        }
        catch
        {
            try { File.Delete(fresh); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }
}
