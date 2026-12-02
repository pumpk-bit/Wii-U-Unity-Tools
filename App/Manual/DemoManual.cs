using System.Reflection;

namespace WiiUUnityTools;

/// <summary>
/// The demo manuals that are in the app itself (the Manual\Demo folder of the sources), each a whole manual folder.
/// Their pages show what a manual can do. The user gets a copy to change.
/// </summary>
/// <remarks>
/// A big file that several demos have is in the Demo\shared folder once. A demo's shared.txt says where it goes:
/// <c>pictures/TestPattern.gif = TestPattern.gif</c>.
/// </remarks>
internal static class DemoManual
{
    private const string Prefix = "Demo/";
    private const string Shared = "shared.txt";
    private const string Language = "USA_en";

    /// <summary>The demos in the order of the menu, with what each one is.</summary>
    public static readonly (string Name, string About)[] All =
    [
        ("Demo (normal)", "A normal e-manual: the pages the console shows itself"),
        ("Demo (MD)", "An XHTML manual written as text, like the normal one, with music and videos"),
        ("Demo (HTML)", "An XHTML manual of HTML pages, with a page of touch, buttons and scripts"),
        ("Demo (XHTML)", "An XHTML manual of XHTML pages, with a page of flashcards and tabs"),
    ];

    /// <summary>The copy that is there already, or null.</summary>
    public static ManualProject? Find(string name) => ManualProject.All().Find(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>A new copy.</summary>
    /// <param name="regions">Those of the build. Each gets its first language, in English.</param>
    public static ManualProject Create(string name, uint regions)
    {
        var start = Prefix + name + "/";
        var files = Resources.Keys.Where(r => r.StartsWith(start, StringComparison.Ordinal)).ToArray();
        if (files.Length == 0) throw new InvalidDataException($"The app doesn't have {name} in it.");
        string[] codes = [.. ManualProject.Regions.Where(r => (regions & r.Flag) != 0).Select(r => $"{r.Region}_{r.Languages[0]}").DefaultIfEmpty(Language)];
        var folder = Path.Combine(ManualProject.Root, ManualProject.FreeName(name));
        try
        {
            foreach (var file in files)
            {
                var relative = file[start.Length..];
                if (relative == Shared) continue;
                Write(folder, relative, file, codes);
            }
            if (files.Contains(start + Shared))
            {
                foreach (var line in Read(start + Shared).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var equals = line.IndexOf('=');
                    if (equals < 0) continue;
                    Write(folder, line[..equals].Trim(), Prefix + "shared/" + line[(equals + 1)..].Trim(), codes);
                }
            }
            return ManualProject.Open(folder);
        }
        catch
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>A file of the demo, once for each language when it's one of its USA_en text or book.</summary>
    private static void Write(string folder, string relative, string resource, string[] codes)
    {
        var mine = relative.StartsWith(Language + "/", StringComparison.Ordinal) || relative == Language + ".txt";
        foreach (var code in mine ? codes : [Language])
        {
            var to = ManualProject.Inside(folder, mine ? code + relative[Language.Length..] : relative);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            using var from = Open(resource);
            using var file = File.Create(to);
            from.CopyTo(file);
        }
    }

    private static string Read(string resource)
    {
        using var reader = new StreamReader(Open(resource));
        return reader.ReadToEnd();
    }

    /// <summary>The app's files by their names with / for the folders, as MSBuild may have given them \.</summary>
    private static readonly Dictionary<string, string> Resources =
        Assembly.GetExecutingAssembly().GetManifestResourceNames().ToDictionary(r => r.Replace('\\', '/'), r => r, StringComparer.Ordinal);

    private static Stream Open(string name) =>
        (Resources.TryGetValue(name, out var real) ? Assembly.GetExecutingAssembly().GetManifestResourceStream(real) : null)
        ?? throw new InvalidDataException($"The app doesn't have {name} in it.");
}
