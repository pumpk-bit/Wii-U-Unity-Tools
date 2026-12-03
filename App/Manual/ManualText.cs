using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace WiiUUnityTools;

internal enum LineKind { Text, Heading, Bullet, Picture, Video, Link, Blank }

/// <summary>One line of a page. A picture's or video's Text is its file, relative to the manual's folder; Width 0 is its own width. A video can also be an address on the internet, a link is one, with its words. Full: a video that has a button to show it on the whole screen.</summary>
internal sealed record ManualLine(LineKind Kind, string Text = "", int Width = 0, string Label = "", bool Full = false);

internal sealed class ManualEntry
{
    public string Title { get; set; } = "";
    /// <summary>What the user typed; <see cref="Lines"/> is what it means.</summary>
    public string Body { get; set; } = "";

    public IReadOnlyList<ManualLine> Lines
    {
        get
        {
            // It's asked for several times after each change.
            if (linesOf is { } before && ReferenceEquals(before.Body, Body)) return before.Lines;
            var lines = Read();
            linesOf = (Body, lines);
            return lines;
        }
    }

    private (string Body, IReadOnlyList<ManualLine> Lines)? linesOf;

    private List<ManualLine> Read()
    {
        var lines = new List<ManualLine>();
        foreach (var raw in Body.ReplaceLineEndings("\n").Split('\n'))
        {
            var text = raw.Trim();
            if (text == "")
            {
                // Several empty lines are one.
                if (lines.Count > 0 && lines[^1].Kind != LineKind.Blank) lines.Add(new(LineKind.Blank));
            }
            // Longer ones are no names, and looking for one in them takes long.
            else if (text.Length > 1000) lines.Add(Written(text));
            else if (ManualText.Picture().Match(text) is { Success: true } picture)
                lines.Add(new(LineKind.Picture, picture.Groups[1].Value, picture.Groups[2].Success ? int.Parse(picture.Groups[2].Value, CultureInfo.InvariantCulture) : 0));
            else if (ManualText.Video().Match(text) is { Success: true } video)
                lines.Add(new(LineKind.Video, video.Groups[1].Value, video.Groups[2].Success ? int.Parse(video.Groups[2].Value, CultureInfo.InvariantCulture) : 0, Full: video.Groups[3].Success));
            else if (ManualText.Link().Match(text) is { Success: true } link && WebLink.Address(link.Groups[1].Value) is { } address)
                lines.Add(new(LineKind.Link, address, 0, link.Groups[2].Value is { Length: > 0 } label ? label : WebLink.Short(address)));
            else lines.Add(Written(text));
        }
        while (lines.Count > 0 && lines[^1].Kind == LineKind.Blank) lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    /// <summary>A line of words: a heading, a bullet or text.</summary>
    private static ManualLine Written(string text) =>
        text.StartsWith("## ", StringComparison.Ordinal) ? new(LineKind.Heading, text[3..].Trim()) :
        text.StartsWith("- ", StringComparison.Ordinal) ? new(LineKind.Bullet, text[2..].Trim()) :
        new(LineKind.Text, text);
}

internal sealed class ManualCategory
{
    public string Name { get; set; } = "";
    public List<ManualEntry> Pages { get; } = [];
}

/// <summary>
/// The pages of one language, as a text file: "@ Category", "# Page", then the page's lines.
/// wiiumeta.py legacy-pack has the same file; "## Heading", "- Bullet" and {A} for a button are added.
/// </summary>
internal sealed partial class ManualText
{
    public List<ManualCategory> Categories { get; } = [];
    public IEnumerable<ManualEntry> Pages => Categories.SelectMany(c => c.Pages);

    /// <summary>The most characters of a page. The longest of retail manuals have about 60 000, with all their HTML.</summary>
    public const int MostInPage = 50_000;
    public const int MostPages = 500;
    // What was longer before there was a limit, or is imported, can still be shortened by the user; only much longer text is cut.
    private const int MostRead = 2 * MostInPage;

    /// <summary>What was too long to be read as a whole: for the user.</summary>
    public List<string> Cuts { get; } = [];

    public static ManualText Parse(string text) => Parse(new StringReader(text));

    /// <summary>Lines of any length, of which only so much is kept.</summary>
    private static IEnumerable<(string Line, long Length)> ReadLines(TextReader reader)
    {
        var line = new StringBuilder();
        long length = 0;
        var buffer = new char[1 << 16];
        var (last, any) = ('\0', false);
        for (int read; (read = reader.Read(buffer, 0, buffer.Length)) > 0;)
            for (var i = 0; i < read; i++)
            {
                var c = buffer[i];
                var second = c == '\n' && last == '\r';
                last = c;
                if (second) continue;
                any = true;
                if (c is '\n' or '\r' or '\f' or '\u0085' or '\u2028' or '\u2029')
                {
                    yield return (line.ToString(), length);
                    line.Clear();
                    (length, any) = (0, false);
                    continue;
                }
                length++;
                if (line.Length <= MostRead) line.Append(c);
            }
        if (any) yield return (line.ToString(), length);
    }

    public static ManualText Parse(TextReader reader)
    {
        var manual = new ManualText();
        ManualEntry? page = null;
        var body = new StringBuilder();
        long length = 0, pages = 0;
        void EndPage()
        {
            if (page is not null)
            {
                page.Body = body.ToString().Trim('\n');
                if (length > MostRead)
                {
                    if (page.Body.Length > MostInPage) page.Body = Cut(page.Body);
                    manual.Cuts.Add($"“{page.Title}” has {length:N0} characters, so it's cut to the first {MostInPage:N0}");
                }
            }
            page = null;
            body.Clear();
            length = 0;
        }
        foreach (var (line, whole) in ReadLines(reader))
        {
            if (line.StartsWith(';')) continue;
            if (line.StartsWith('@'))
            {
                EndPage();
                if (manual.Categories.Count < MostPages) manual.Categories.Add(new() { Name = Short(line) });
            }
            else if (IsPage(line))
            {
                EndPage();
                if (++pages > MostPages) continue;
                if (manual.Categories.Count == 0) manual.Categories.Add(new() { Name = "Contents" });
                manual.Categories[^1].Pages.Add(page = new() { Title = Short(line) });
            }
            else if (page is not null)
            {
                length += whole + 1;
                if (body.Length <= MostRead) body.Append(line.StartsWith('\\') ? line[1..] : line).Append('\n');
            }
            else if (line.Trim() != "" && pages <= MostPages) throw new InvalidDataException($"There is text before the first page (a line with \"# Title\"):\n{(line.Length > 200 ? line[..200] + "…" : line)}");
        }
        EndPage();
        if (pages > MostPages) manual.Cuts.Add($"There are {pages:N0} pages, of which only the first {MostPages} are read");
        return manual;
    }

    private static string Short(string line) => line[1..].Trim() is { Length: > 1000 } name ? name[..1000] : line[1..].Trim();

    /// <summary>The first lines that fit.</summary>
    private static string Cut(string text)
    {
        var end = text.LastIndexOf('\n', MostInPage);
        if (end < MostInPage / 2) end = char.IsHighSurrogate(text[MostInPage - 1]) ? MostInPage - 1 : MostInPage;
        return text[..end];
    }

    public string Write()
    {
        var text = new StringBuilder();
        foreach (var category in Categories)
        {
            text.Append("@ ").Append(OneLine(category.Name)).Append('\n');
            foreach (var page in category.Pages)
            {
                text.Append("# ").Append(OneLine(page.Title)).Append('\n');
                if (page.Body == "") continue;
                foreach (var line in page.Body.ReplaceLineEndings("\n").Trim('\n').Split('\n'))
                    // A line that would mean something else.
                    text.Append(line.Length > 0 && line[0] is ';' or '@' or '\\' || IsPage(line) ? "\\" : "").Append(line).Append('\n');
            }
        }
        return text.ToString();
    }

    private static bool IsPage(string line) => line.StartsWith('#') && !line.StartsWith("##", StringComparison.Ordinal);

    public static string OneLine(string text) => Regex.Replace(text, @"\s+", " ").Trim();

    [GeneratedRegex(@"^\[img:\s*(\S(?:.*?\S)??)(?:\s+(\d{1,4}))?\s*\]$")]
    public static partial Regex Picture();

    /// <summary>A video, its width and whether it can be shown on the whole screen: [video: videos/x.mp4 640 full].</summary>
    [GeneratedRegex(@"^\[video:\s*(\S(?:.*?\S)??)(?:\s+(\d{1,4}))?(?:\s+(full))?\s*\]$")]
    public static partial Regex Video();

    /// <summary>A website and the words of its button.</summary>
    [GeneratedRegex(@"^\[link:\s*([^\s\]]+)(?:\s+(\S(?:.*?\S)?))?\s*\]$")]
    public static partial Regex Link();

    /// <summary>Whether a video is on the internet, as those of Nintendo's manuals are.</summary>
    public static bool IsAddress(string text) => text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
}

/// <summary>The button symbols of the Wii U's font, written as {A} in a page.</summary>
internal static partial class ManualButtons
{
    /// <param name="Name">In the braces.</param>
    /// <param name="Label">For the menu.</param>
    /// <param name="Glyph">In the console's font; the codes are those of retail manuals.</param>
    /// <param name="Shown">Where only text can be, and where there's no picture.</param>
    /// <param name="File">Its picture.</param>
    public sealed record Symbol(string Name, string Label, char Glyph, string Shown, string File = "")
    {
        /// <summary>A PC's fonts don't have the symbol.</summary>
        public ButtonIcon? Icon => ButtonIcon.Find(File);
    }

    public static readonly Symbol[] All =
    [
        new("A", "A Button", (char)0xE000, "A", "wiiu_button_a"), new("B", "B Button", (char)0xE001, "B", "wiiu_button_b"), new("X", "X Button", (char)0xE002, "X", "wiiu_button_x"), new("Y", "Y Button", (char)0xE003, "Y", "wiiu_button_y"),
        new("L", "L Button", (char)0xE083, "L", "wiiu_button_l"), new("R", "R Button", (char)0xE084, "R", "wiiu_button_r"), new("ZL", "ZL Button", (char)0xE085, "ZL", "wiiu_button_zl"), new("ZR", "ZR Button", (char)0xE086, "ZR", "wiiu_button_zr"),
        new("LStick", "Left Stick", (char)0xE081, "L", "wiiu_stick_top_l"), new("RStick", "Right Stick", (char)0xE082, "R", "wiiu_stick_top_r"), new("Pad", "+Control Pad", (char)0xE041, "✚", "wiiu_dpad"),
        new("+", "+ Button", (char)0xE045, "+", "wiiu_button_plus"), new("-", "− Button", (char)0xE046, "−", "wiiu_button_minus"), new("Home", "HOME Button", (char)0xE044, "⌂", "wiiu_button_home"),
        new("RemoteA", "Wii Remote A", (char)0xE042, "A", "wii_button_a"), new("RemoteB", "Wii Remote B", (char)0xE043, "B", "wii_button_b"), new("Remote1", "Wii Remote 1", (char)0xE047, "1", "wii_button_1"), new("Remote2", "Wii Remote 2", (char)0xE048, "2", "wii_button_2"),
        new("Up", "Up on the +Control Pad", (char)0xE079, "↑", "wiiu_dpad_up"), new("Down", "Down on the +Control Pad", (char)0xE07A, "↓", "wiiu_dpad_down"), new("Left", "Left on the +Control Pad", (char)0xE07B, "←", "wiiu_dpad_left"), new("Right", "Right on the +Control Pad", (char)0xE07C, "→", "wiiu_dpad_right"),
        new("Remote", "Wii Remote", (char)0xE088, "Remote", "wii_controller"), new("NFC", "NFC touchpoint", (char)0xE099, "NFC"),
    ];

    private static readonly Dictionary<string, Symbol> ByName = All.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<char, Symbol> ByGlyph = All.ToDictionary(s => s.Glyph);

    /// <summary>The text with the console's characters in it.</summary>
    public static string ToGlyphs(string text) => Token().Replace(text, m => ByName.TryGetValue(m.Groups[1].Value, out var symbol) ? symbol.Glyph.ToString() : m.Value);

    public static string FromGlyphs(string text) => string.Concat(text.Select(c => ByGlyph.TryGetValue(c, out var symbol) ? $"{{{symbol.Name}}}" : c.ToString()));

    /// <summary>For where only text can be.</summary>
    public static string Plain(string text) => string.Concat(ToGlyphs(text).Select(c => Find(c)?.Shown ?? c.ToString()));

    public static Symbol? Find(char glyph) => ByGlyph.GetValueOrDefault(glyph);

    [GeneratedRegex(@"\{([A-Za-z0-9+\-]{1,8})\}")]
    private static partial Regex Token();
}
