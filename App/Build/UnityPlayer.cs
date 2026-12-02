using System.Text;
using System.Text.RegularExpressions;

namespace WiiUUnityTools;

/// <summary>Which Unity made a build's player, and whether the Profiler works with it.</summary>
internal static partial class UnityPlayer
{
    /// <summary>The one the Profiler was used with: Unity for Wii U 4.0.2.</summary>
    public const string Supported = "2017.1.3p3";
    /// <summary>Its player sends the Editor only ReadWriteLock errors, and no frames.</summary>
    public const string Broken = "2017.1.2p3";

    public enum Support { Supported, Broken, Untested, Unknown }

    /// <param name="FromBuild">Read in the build's ELF; otherwise it's the project's.</param>
    public sealed record Found(string? Version, bool FromBuild)
    {
        public Support Support => Version is null ? Support.Unknown : Version == Supported ? Support.Supported : Version == Broken ? Support.Broken : Support.Untested;

        /// <summary>What the Profiling page says.</summary>
        public string Text
        {
            get
            {
                var from = FromBuild ? "" : " (the project's: the build has no ELF to read)";
                return Support switch
                {
                    Support.Supported => $"{Version}{from}, the version that is supported.",
                    Support.Broken => $"{Version}{from} isn't supported: the Profiler receives no frames from it. Build with {Supported}.",
                    Support.Untested => $"{Version}{from} isn't tested, so it's unknown whether it works. {Supported} is the one supported, and {Broken} doesn't work.",
                    _ => $"Unknown: the build has no ELF and the project no version. {Supported} is the one supported, and {Broken} doesn't work.",
                };
            }
        }
    }

    /// <summary>The build's, or the project's when the build doesn't say. Reads up to the whole ELF the first time.</summary>
    public static Found Of(UnityBuild build, UnityGame? game) =>
        FromElf(build) is { } version ? new Found(version, true) : new Found(string.IsNullOrWhiteSpace(game?.EditorVersion) ? null : game.EditorVersion.Trim(), false);

    private static readonly Dictionary<(string, long, DateTime), string?> read = [];

    /// <summary>"Unity 2017.1.3p3_fc055e6cd68b, build: …" is in the player's ELF, which Unity puts next to the RPX.</summary>
    public static string? FromElf(UnityBuild build)
    {
        var code = Path.Combine(build.Folder, "code");
        try
        {
            var elf = build.Rpx is { } rpx && File.Exists(Path.Combine(code, Path.ChangeExtension(rpx, ".elf"))) ? Path.Combine(code, Path.ChangeExtension(rpx, ".elf"))
                : Directory.Exists(code) ? Directory.EnumerateFiles(code, "Unity-*.elf").FirstOrDefault() : null;
            if (elf is null) return null;
            var info = new FileInfo(elf);
            var key = (info.FullName, info.Length, info.LastWriteTimeUtc);
            lock (read) if (read.TryGetValue(key, out var known)) return known;
            var found = Search(elf);
            lock (read) read[key] = found;
            return found;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    [GeneratedRegex(@"\GUnity (20\d\d\.\d+\.\d+[abfp]\d+)_[0-9a-f]+, build: ")]
    private static partial Regex Banner();

    private static string? Search(string elf)
    {
        var mark = "Unity 20"u8.ToArray();
        const int Chunk = 1 << 20, Tail = 80;
        using var file = new FileStream(elf, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, Chunk);
        var buffer = new byte[Chunk + Tail];
        var kept = 0;
        for (int got; (got = file.Read(buffer, kept, Chunk)) > 0;)
        {
            var end = kept + got;
            for (var at = 0; ;)
            {
                var hit = buffer.AsSpan(at, end - at).IndexOf(mark);
                if (hit < 0) break;
                at += hit;
                var text = Encoding.Latin1.GetString(buffer, at, Math.Min(Tail, end - at));
                if (Banner().Match(text) is { Success: true } m) return m.Groups[1].Value;
                at++;
            }
            // A banner across two chunks is found with the next one.
            kept = Math.Min(Tail, end);
            Buffer.BlockCopy(buffer, end - kept, buffer, 0, kept);
        }
        return null;
    }
}
