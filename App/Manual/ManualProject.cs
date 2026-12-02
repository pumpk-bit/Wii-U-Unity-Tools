using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WiiUUnityTools;

internal enum ManualKind { Normal, Xhtml }

/// <summary>
/// A manual the user works on: a folder in the Manuals folder (see AppPaths.Manuals), with manual.json, a text file for each language
/// written in the editor (USA_en.txt), a folder for each one that's kept as XHTML files (USA_en), and its pictures.
/// </summary>
internal sealed partial class ManualProject
{
    public const string SettingsFile = "manual.json";
    public const string PictureFolder = "pictures";
    public const string VideoFolder = "videos";
    public const string MusicFile = "bgm.sqsa";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>The folder of all manuals.</summary>
    public static string Root { get => root ?? AppPaths.Manuals; set => root = value; }
    private static string? root;

    /// <summary>The languages of each region of the console.</summary>
    public static readonly (string Region, string Name, uint Flag, string[] Languages)[] Regions =
    [
        ("JPN", "Japan", 1, ["ja"]),
        ("USA", "Americas", 2, ["en", "fr", "es", "pt"]),
        ("EUR", "Europe and Australia", 4, ["en", "fr", "de", "it", "es", "nl", "pt", "ru"]),
    ];

    private sealed record Saved
    {
        public ManualKind Kind { get; init; }
        public string Title { get; init; } = "";
        public string Accent { get; init; } = "#2563EB";
        public string Background { get; init; } = "#FFFFFF";
        public string Text { get; init; } = "#333333";
    }

    private ManualProject(string folder) => Folder = folder;

    public string Folder { get; private set; }
    public string Name => Path.GetFileName(Folder);
    public ManualKind Kind { get; set; }
    /// <summary>Shown on the first page of an XHTML manual.</summary>
    public string Title { get; set; } = "";
    public Color Accent { get; set; } = Color.FromArgb(0x25, 0x63, 0xEB);
    public Color Background { get; set; } = Color.White;
    public Color TextColor { get; set; } = Color.FromArgb(0x33, 0x33, 0x33);

    /// <summary>The languages written in the editor.</summary>
    public string[] TextLanguages => Codes(Directory.EnumerateFiles(Folder, "*.txt").Select(Path.GetFileNameWithoutExtension));
    /// <summary>The languages kept as XHTML files.</summary>
    public string[] BookLanguages => Codes(Directory.EnumerateDirectories(Folder).Select(Path.GetFileName));
    public string[] AllLanguages => [.. TextLanguages.Union(BookLanguages).Order(StringComparer.Ordinal)];
    public bool IsBook(string code) => Directory.Exists(BookFolder(code));
    public string BookFolder(string code) => Path.Combine(Folder, code);
    public string TextFile(string code) => Path.Combine(Folder, code + ".txt");
    public DateTime Changed => new[] { SettingsFile }.Concat(TextLanguages.Select(l => l + ".txt")).Select(f => File.GetLastWriteTime(Path.Combine(Folder, f))).Concat(BookLanguages.Select(l => Directory.GetLastWriteTime(BookFolder(l)))).Max();

    public static bool IsCode(string text) => Code().IsMatch(text);

    public static string Describe(string code)
    {
        var region = Regions.FirstOrDefault(r => r.Region == code[..3]).Name ?? code[..3];
        return $"{LayoutManual.LanguageName(code)} ({region})";
    }

    private static string[] Codes(IEnumerable<string?> names) => [.. names.OfType<string>().Where(IsCode).Order(StringComparer.Ordinal)];

    // ------------------------------------------------------------ all manuals

    public static List<ManualProject> All()
    {
        if (!Directory.Exists(Root)) return [];
        return [.. Directory.EnumerateDirectories(Root).Where(d => File.Exists(Path.Combine(d, SettingsFile))).Select(d => { try { return Open(d); } catch (InvalidDataException) { return null; } }).OfType<ManualProject>().OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <exception cref="InvalidDataException">manual.json can't be read.</exception>
    public static ManualProject Open(string folder)
    {
        try
        {
            var saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(Path.Combine(folder, SettingsFile))) ?? new();
            return new ManualProject(folder)
            {
                Kind = saved.Kind, Title = saved.Title ?? "", Accent = FromHtml(saved.Accent, Color.FromArgb(0x25, 0x63, 0xEB)),
                Background = FromHtml(saved.Background, Color.White), TextColor = FromHtml(saved.Text, Color.FromArgb(0x33, 0x33, 0x33)),
            };
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { throw new InvalidDataException($"{SettingsFile} can't be read: {e.Message}"); }
    }

    /// <summary>What is wrong with a name for a new manual, or null.</summary>
    public static string? NameProblem(string name) =>
        name.Trim() == "" ? "Enter a name." :
        name.Length > 60 ? "The name is too long." :
        name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.') || name != name.Trim() || Reserved().IsMatch(name) ? "The name becomes a folder, so it can't have \\ / : * ? \" < > | in it." :
        Directory.Exists(Path.Combine(Root, name)) ? "There already is a manual with this name." : null;

    public static string FreeName(string name)
    {
        name = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? ' ' : c));
        name = ManualText.OneLine(name).TrimEnd('.', ' ');
        if (name.Length > 50) name = name[..50].Trim();
        if (name == "" || Reserved().IsMatch(name)) name = "Manual";
        var free = name;
        for (var n = 2; Directory.Exists(Path.Combine(Root, free)); n++) free = $"{name} {n}";
        return free;
    }

    public static ManualProject Create(string name, ManualKind kind, string title)
    {
        if (NameProblem(name) is { } problem) throw new InvalidDataException(problem);
        var folder = Path.Combine(Root, name);
        Directory.CreateDirectory(folder);
        var manual = new ManualProject(folder) { Kind = kind, Title = title };
        manual.Save();
        return manual;
    }

    public void Save() => SafeFile.Write(Path.Combine(Folder, SettingsFile), Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
        new Saved { Kind = Kind, Title = Title, Accent = ToHtml(Accent), Background = ToHtml(Background), Text = ToHtml(TextColor) }, Json)));

    public void Rename(string name)
    {
        if (name == Name) return;
        // A change of case only is the same folder to Windows.
        if (!name.Equals(Name, StringComparison.OrdinalIgnoreCase) && NameProblem(name) is { } problem) throw new InvalidDataException(problem);
        var to = Path.Combine(Root, name);
        Directory.Move(Folder, to);
        Folder = to;
    }

    public ManualProject Duplicate()
    {
        var copy = Path.Combine(Root, FreeName(Name));
        foreach (var file in Directory.EnumerateFiles(Folder, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(copy, Path.GetRelativePath(Folder, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }
        return Open(copy);
    }

    /// <summary>Removes one that was only just made, and couldn't be filled.</summary>
    public void Discard()
    {
        try { Directory.Delete(Folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // ------------------------------------------------------------ languages

    public ManualText ReadText(string code)
    {
        using var reader = new StreamReader(TextFile(code));
        return ManualText.Parse(reader);
    }

    public void WriteText(string code, ManualText text)
    {
        // What was cut isn't in it any more.
        if (text.Cuts.Count > 0 && File.Exists(TextFile(code))) File.Move(TextFile(code), BeforeCut(code));
        SafeFile.Write(TextFile(code), Utf8.GetBytes(text.Write()));
        text.Cuts.Clear();
    }

    /// <summary>Where a text goes that was too long.</summary>
    public string BeforeCut(string code)
    {
        var name = Path.Combine(Folder, $"{code} (before).txt");
        for (var n = 2; File.Exists(name); n++) name = Path.Combine(Folder, $"{code} (before {n}).txt");
        return name;
    }

    /// <summary>To the Recycle Bin.</summary>
    public void RemoveLanguage(string code)
    {
        if (File.Exists(TextFile(code))) Recycle(TextFile(code));
        foreach (var file in OriginalManual.FilesOf(Folder, code)) Recycle(file);
        if (Directory.Exists(BookFolder(code))) Recycle(BookFolder(code));
    }

    public void CopyLanguage(string from, string to)
    {
        if (AllLanguages.Contains(to)) throw new InvalidDataException($"{Describe(to)} is already in the manual.");
        if (!IsBook(from))
        {
            File.Copy(TextFile(from), TextFile(to));
            OriginalManual.Copy(Folder, from, to);
            return;
        }
        foreach (var file in Directory.EnumerateFiles(BookFolder(from), "*", SearchOption.AllDirectories))
        {
            var copy = Path.Combine(BookFolder(to), Path.GetRelativePath(BookFolder(from), file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }
    }

    public static ManualText Starter(string title)
    {
        var text = new ManualText();
        text.Categories.Add(new() { Name = "Getting Started" });
        text.Categories[0].Pages.Add(new() { Title = "Welcome", Body = $"Thank you for playing {title}!\n\nChange this page, and add others on the left." });
        text.Categories[0].Pages.Add(new() { Title = "Controls", Body = "## Menus\n{LStick} Select\n{A} Confirm\n{B} Back\n{+} Pause" });
        return text;
    }

    // ------------------------------------------------------------ pictures

    /// <summary>Copies a picture into the manual. What to call it in a page.</summary>
    public string AddPicture(string file) => AddPicture(Path.GetFileName(file), File.ReadAllBytes(file));

    public string AddPicture(string name, byte[] data) => AddFile(PictureFolder, name, data);

    /// <summary>Copies a video into the manual, converted if the console couldn't be expected to play it, with a picture of it. What to call it in a page.</summary>
    /// <exception cref="InvalidDataException">It isn't a video; the message is for the user.</exception>
    public string AddVideo(string file, CancellationToken cancel)
    {
        using var temporary = new TempFolder();
        var info = Video.Read(file, cancel);
        var made = file;
        if (!info.IsReady)
        {
            made = temporary.NewFile(".mp4");
            Video.Convert(file, made, cancel);
        }
        var poster = temporary.NewFile(".jpg");
        Video.Poster(made, info.Seconds, poster, cancel);
        var added = AddFile(VideoFolder, Path.ChangeExtension(Path.GetFileName(file), ".mp4"), File.ReadAllBytes(made));
        var beside = PosterOf(Inside(Folder, added));
        if (!File.Exists(beside)) File.Copy(poster, beside);
        return added;
    }

    /// <summary>The picture of a video, which is a file beside it.</summary>
    public static string PosterOf(string video) => Path.ChangeExtension(video, ".jpg");

    private string AddFile(string into, string name, byte[] data)
    {
        var extension = Path.GetExtension(name).ToLowerInvariant();
        // The ] and a number at the end would be part of [img: ...].
        var plain = Regex.Replace(Path.GetFileNameWithoutExtension(name), "[^A-Za-z0-9.-]+", "_").Trim('_', '.');
        if (plain == "" || Reserved().IsMatch(plain)) plain = into[..^1];
        var folder = Path.Combine(Folder, into);
        Directory.CreateDirectory(folder);
        for (var n = 1; ; n++)
        {
            var file = $"{plain}{(n == 1 ? "" : "_" + n.ToString(CultureInfo.InvariantCulture))}{extension}";
            var path = Path.Combine(folder, file);
            if (File.Exists(path) && !(new FileInfo(path).Length == data.Length && File.ReadAllBytes(path).AsSpan().SequenceEqual(data))) continue;
            if (!File.Exists(path)) File.WriteAllBytes(path, data);
            return $"{into}/{file}";
        }
    }

    /// <summary>A file of a folder by its relative path, which must not lead out of it.</summary>
    /// <exception cref="InvalidDataException">It does.</exception>
    public static string Inside(string folder, string relative)
    {
        // A colon names a drive, or a hidden stream of a file on NTFS: neither is a file of the folder.
        if (relative.Contains(':')) throw new InvalidDataException($"“{relative}” isn't a file of the manual.");
        try
        {
            var root = Path.GetFullPath(folder).TrimEnd('\\') + '\\';
            var path = Path.GetFullPath(Path.Combine(root, relative.Replace('/', '\\')));
            if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase) && path.Length > root.Length) return path;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { }
        throw new InvalidDataException($"“{relative}” isn't a file of the manual.");
    }

    /// <summary>To the Recycle Bin.</summary>
    public static Action<string> Recycle = path =>
    {
        if (File.Exists(path)) Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        else if (Directory.Exists(path)) Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
    };

    public static string ToHtml(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private static Color FromHtml(string? text, Color otherwise) =>
        text is { Length: 7 } && text[0] == '#' && int.TryParse(text[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb) ? Color.FromArgb(rgb | unchecked((int)0xFF000000)) : otherwise;

    [GeneratedRegex("^(JPN|USA|EUR|CHN|KOR|TWN)_[a-z]{2}$")]
    private static partial Regex Code();

    [GeneratedRegex(@"^(con|prn|aux|nul|com\d|lpt\d)(\..*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Reserved();
}
