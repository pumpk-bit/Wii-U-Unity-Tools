using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace WiiUUnityTools;

/// <summary>A Unity project folder: the one with Assets and ProjectSettings in it.</summary>
internal sealed record UnityGame(string Folder, string Name, string? EditorVersion)
{
    /// <summary>The game in this folder, or null when it isn't a Unity project.</summary>
    public static UnityGame? Open(string folder)
    {
        if (!Directory.Exists(Path.Combine(folder, "Assets")) || !Directory.Exists(Path.Combine(folder, "ProjectSettings")))
            return null;
        var name = YamlValue(Path.Combine(folder, "ProjectSettings", "ProjectSettings.asset"), "productName");
        var version = YamlValue(Path.Combine(folder, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion");
        return new UnityGame(folder, string.IsNullOrWhiteSpace(name) ? Path.GetFileName(folder) : name, version);
    }

    /// <summary>The project's own "Builds" folder (in any case), or null.</summary>
    public string? FindBuildsFolder()
    {
        try
        {
            return Directory.EnumerateDirectories(Folder)
                .FirstOrDefault(d => Path.GetFileName(d).Equals("Builds", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>One value of Unity's text settings. Binary settings files just don't have the line.</summary>
    private static string? YamlValue(string file, string key)
    {
        try
        {
            foreach (var line in File.ReadLines(file))
            {
                var text = line.Trim();
                if (!text.StartsWith(key + ":", StringComparison.Ordinal)) continue;
                text = text[(key.Length + 1)..].Trim();
                if (text.Length > 1 && text[0] == '\'' && text[^1] == '\'') return text[1..^1].Replace("''", "'");
                if (text.Length > 1 && text[0] == '"' && text[^1] == '"') return text[1..^1];
                return text;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }
}

/// <summary>A Wii U build: a folder with code, content and meta, as Unity writes it.</summary>
internal sealed record UnityBuild(string Folder, string Type, string Title, string TitleId, string Version,
    DateTime? Built, IReadOnlyList<string> Problems)
{
    public string Name => Path.GetFileName(Folder);
    public bool Complete => Problems.Count == 0;
    /// <summary>The program in code that the console starts, when it is there.</summary>
    public string? Rpx { get; init; }

    /// <summary>The build in this folder, or null when the folder isn't one. Reads the disk every time.</summary>
    public static UnityBuild? Check(string folder)
    {
        string At(params string[] parts) => Path.Combine([folder, .. parts]);

        // Any other folder can have a "content" or "meta" of its own, so one match isn't enough.
        if (new[] { "code", "content", "meta" }.Count(d => Directory.Exists(At(d))) < 2) return null;

        var problems = new List<string>();
        var app = ReadXml(At("code", "app.xml"), "code/app.xml", problems);
        var cos = ReadXml(At("code", "cos.xml"), "code/cos.xml", problems);
        var meta = ReadXml(At("meta", "meta.xml"), "meta/meta.xml", problems);

        // cos.xml says which program the console starts.
        var rpx = cos is null ? null : Value(cos, "argstr").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        DateTime? built = null;
        if (rpx is not null && Path.GetFileName(rpx) == rpx && HasData(At("code", rpx))) built = File.GetLastWriteTime(At("code", rpx));
        else problems.Add(rpx is null ? "code/*.rpx" : $"code/{rpx}");

        // The name depends on the Unity version and the compression setting.
        if (!new[] { "globalgamemanagers", "data.unity3d", "mainData" }.Any(f => HasData(At("content", "Data", f))))
            problems.Add("content/Data");

        var type = "";
        if (rpx is not null)
        {
            var stem = Path.GetFileNameWithoutExtension(rpx);
            var dash = stem.LastIndexOf('-');
            if (dash >= 0 && dash + 1 < stem.Length) type = char.ToUpperInvariant(stem[dash + 1]) + stem[(dash + 2)..];
        }

        var title = "";
        if (meta is not null)
        {
            title = Value(meta, "longname_en");
            if (title == "")
                title = meta.Elements().Where(e => e.Name.LocalName.StartsWith("longname_", StringComparison.Ordinal))
                    .Select(e => Clean(e.Value)).FirstOrDefault(v => v != "") ?? "";
        }

        var version = app is null ? "" : Value(app, "title_version");
        if (int.TryParse(version, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var number)) version = $"v{number}";
        return new UnityBuild(folder, type, title, app is null ? "" : Value(app, "title_id").ToUpperInvariant(), version, built, problems)
        {
            Rpx = built is null ? null : rpx
        };
    }

    /// <summary>The builds directly inside a folder by name, and how many of its folders aren't builds.</summary>
    public static (List<UnityBuild> Builds, int Others) Scan(string buildsFolder)
    {
        var builds = new List<UnityBuild>();
        var others = 0;
        foreach (var folder in Directory.EnumerateDirectories(buildsFolder))
        {
            if (Check(folder) is { } build) builds.Add(build);
            else others++;
        }
        // The chosen folder can also be one build itself.
        if (builds.Count == 0 && Check(buildsFolder) is { } single) return ([single], 0);
        builds.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return (builds, others);
    }

    private static bool HasData(string file)
    {
        try { return new FileInfo(file) is { Exists: true, Length: > 0 }; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    private static XElement? ReadXml(string file, string shown, List<string> problems)
    {
        if (!HasData(file))
        {
            problems.Add(shown);
            return null;
        }
        try { return XDocument.Load(file).Root; }
        catch (Exception e) when (e is XmlException or IOException or UnauthorizedAccessException)
        {
            problems.Add($"{shown} (can't be read)");
            return null;
        }
    }

    private static string Value(XElement root, string name) => Clean(root.Element(name)?.Value ?? "");

    // Titles can have line breaks in them.
    private static string Clean(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
