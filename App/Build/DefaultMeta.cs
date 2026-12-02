using System.Security.Cryptography;

namespace WiiUUnityTools;

/// <summary>
/// The Cafe SDK's placeholder meta files (system\bin\ghs\cafe\meta), which Unity copies into every build: a game
/// that still has one shows the SDK's icon, boot images, sound or manual.
/// </summary>
internal static class DefaultMeta
{
    /// <summary>The ones a game should have its own of. The boot movie and logo aren't changed.</summary>
    private static readonly (string What, string File)[] MetaFiles =
        [("icon", "iconTex.tga"), ("TV boot image", "bootTvTex.tga"), ("GamePad boot image", "bootDrcTex.tga"), ("boot sound", "bootSound.btsnd"), ("manual", "Manual.bfma")];

    public static readonly string[] Files = [.. MetaFiles.Select(k => k.File)];

    // MD5s of SDK 2.12.13's, for when the SDK isn't found.
    private static readonly HashSet<string> KnownHashes = new(StringComparer.OrdinalIgnoreCase)
    {
        "bf22cf854dd2cfb4d78cfb6f7990fb7b", "3bd512ba4e82a5ab76a24b339471206e", "9ccca540b6e2a857c04f4badf518b50a",
        "a3a38bc784c553d5efc256a46c72f2e5", "be805c3079b87ccce315ca0604527721",
    };

    public static bool IsDefault(string file)
    {
        try
        {
            var name = Path.GetFileName(file);
            if (!Files.Contains(name, StringComparer.OrdinalIgnoreCase)) return false;
            var info = new FileInfo(file);
            if (!info.Exists) return false;
            if (AppPaths.SdkFile([.. AppPaths.SdkMeta, name]) is { } sdk && new FileInfo(sdk) is { Exists: true } own && own.Length == info.Length
                && File.ReadAllBytes(sdk).AsSpan().SequenceEqual(File.ReadAllBytes(file))) return true;
            using var stream = File.OpenRead(file);
            return KnownHashes.Contains(Convert.ToHexString(MD5.HashData(stream)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>What a build still has of the SDK's, by name: Icon, TV boot image and so on.</summary>
    public static List<string> In(string buildFolder) =>
        [.. MetaFiles.Where(k => IsDefault(Path.Combine(buildFolder, "meta", k.File))).Select(k => k.What)];
}
