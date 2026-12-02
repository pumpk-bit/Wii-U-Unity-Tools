using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace WiiUUnityTools;

/// <summary>One language of a manual, as the builders take it.</summary>
/// <param name="Code">Region and language, such as USA_en.</param>
/// <param name="Original">What it was imported from, whose layout it keeps where it can.</param>
internal sealed record ManualSource(string Code, ManualText Text, OriginalManual? Original = null);

/// <summary>Where something is on a normal manual's page, in the console's pixels.</summary>
internal sealed record PlacedLine(LineKind Kind, string Text, float X, float Y, float Size, SizeF Area);

/// <summary>Lays a page of a normal manual out. The preview and the manual itself use the same.</summary>
internal static class LayoutPage
{
    public const float Width = 688;
    public const int PictureWidth = 640;
    /// <summary>Retail pages this tall still are one layout; taller ones are cut, which isn't done here.</summary>
    public const int MostHeight = 1800;
    public const float BodySize = 31, HeadingSize = 35;
    private const float Left = 32, Indent = 22;
    // The longest lines of a retail manual, measured with the PC's font, with a little room.
    private const double LineEms = 21.6;

    private static readonly Lock Gate = new();
    private static readonly Dictionary<char, double> Widths = [];
    private static readonly Bitmap Nothing = new(1, 1);
    /// <summary>The PC's font in place of the console's; their widths are about the same at 0.9 of its size.</summary>
    public const string PcFont = "Segoe UI";
    public const float PcScale = 0.9f;

    /// <param name="pictureSize">The size of a picture's file at the width it's given (0: its own), or null when it can't be read.</param>
    public static (List<PlacedLine> Lines, float Height) Arrange(IReadOnlyList<ManualLine> lines, Func<ManualLine, Size?> pictureSize)
    {
        var placed = new List<PlacedLine>();
        float y = 20;
        foreach (var given in lines)
        {
            // Only XHTML manuals have links to websites: Nintendo's others have addresses as text.
            var line = given.Kind != LineKind.Link ? given : new ManualLine(LineKind.Text, given.Label == WebLink.Short(given.Text) ? given.Label : $"{given.Label}: {WebLink.Short(given.Text)}");
            switch (line.Kind)
            {
                case LineKind.Blank:
                    y += 22;
                    break;
                case LineKind.Picture:
                    if (pictureSize(line) is not { } size) continue;
                    placed.Add(new(line.Kind, line.Text, (Width - size.Width) / 2, y + 8, 0, size));
                    y += size.Height + 16;
                    break;
                case LineKind.Video:     // only XHTML manuals have them
                    break;
                case LineKind.Heading:
                    if (placed.Count > 0) y += 8;
                    foreach (var part in Wrap(line.Text, LineEms * BodySize / HeadingSize))
                    {
                        placed.Add(new(line.Kind, part, Left, y, HeadingSize, new(Width - Left, 51)));
                        y += 41;
                    }
                    y += 4;
                    break;
                default:
                    var bullet = line.Kind == LineKind.Bullet;
                    var first = true;
                    foreach (var part in Wrap(line.Text, LineEms - (bullet ? 1 : 0)))
                    {
                        // The bullet is its own text, so that the lines under it begin at the same place.
                        if (bullet && first) placed.Add(new(line.Kind, "•", Left, y, BodySize, new(Width - Left, 45)));
                        first = false;
                        placed.Add(new(line.Kind, part, bullet ? Left + Indent : Left, y, BodySize, new(Width - Left - (bullet ? Indent : 0), 45)));
                        y += 36;
                    }
                    break;
            }
        }
        return (placed, y + 29);     // one line gives the 85 of the SDK's page
    }

    public static IEnumerable<string> Wrap(string text, double most)
    {
        text = ManualButtons.ToGlyphs(text);
        var line = "";
        foreach (var word in Regex.Split(text, @"(\s+)"))
        {
            if (Ems(line + word) <= most)
            {
                line += word;
                continue;
            }
            if (line.Trim() != "") yield return line.TrimEnd();
            line = word.TrimStart();
            // Longer than a line, or a language without spaces.
            while (Ems(line) > most)
            {
                var cut = 1;
                while (cut + 1 < line.Length && Ems(line[..(cut + 1)]) <= most) cut++;
                if (cut < line.Length && char.IsLowSurrogate(line[cut])) cut++;
                yield return line[..cut];
                line = line[cut..];
            }
        }
        if (line.Trim() != "") yield return line.TrimEnd();
    }

    internal static double Ems(string text)
    {
        lock (Gate)
        {
            return text.Sum(c =>
            {
                if (!Widths.TryGetValue(c, out var width))
                {
                    if (ManualButtons.Find(c) is not null) width = 1.1;
                    else
                    {
                        using var g = Graphics.FromImage(Nothing);
                        using var font = new Font(PcFont, 100, GraphicsUnit.Pixel);
                        using var format = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.MeasureTrailingSpaces };
                        width = char.IsSurrogate(c) ? 0.5 : g.MeasureString(c.ToString(), font, PointF.Empty, format).Width / 100;
                    }
                    Widths[c] = width;
                }
                return width;
            });
        }
    }
}

/// <summary>
/// The normal manual (Manual.bfma for the e-Manual app): compressed archives of layouts and texts.
/// Made from the parts of the SDK's default manual, as wiiumeta.py legacy-pack does.
/// </summary>
internal sealed class LayoutManual
{
    private static readonly Dictionary<string, string> Names = new()
    {
        ["ja"] = "日本語", ["en"] = "English", ["fr"] = "Français", ["de"] = "Deutsch", ["it"] = "Italiano", ["es"] = "Español",
        ["nl"] = "Nederlands", ["pt"] = "Português", ["ru"] = "Русский", ["sc"] = "简体中文", ["tc"] = "繁體中文", ["ko"] = "한국어",
    };

    private readonly Flyt info, index, middle, background, areas;
    private readonly byte[][] tags;
    private readonly byte[] run;
    private readonly PictureCache pictures;
    private readonly string folder;
    private readonly Color heading;
    private readonly CancellationToken cancel;

    private LayoutManual(string folder, Color heading, PictureCache pictures, CancellationToken cancel)
    {
        this.folder = folder;
        this.heading = heading;
        this.pictures = pictures;
        this.cancel = cancel;
        var outer = Sarc.Read(SdkDefault() ?? throw new InvalidDataException("A normal manual is made from the SDK's default one, and it wasn't found. " + AppPaths.SdkMissing));
        try
        {
            info = Flyt.Read(Sarc.ReadPacked(outer["BfmaInfo.arc"])["blyt/BfmaInfo.bflyt"]);
            index = Flyt.Read(Sarc.ReadPacked(outer["USA_en_index.arc"])["blyt/Index.bflyt"]);
            var pages = Sarc.ReadPacked(outer["USA_en_middle.arc"]);
            middle = Flyt.Read(pages["blyt/Page_000_middle_0.bflyt"]);
            background = Flyt.Read(pages["blyt/Page_000_middle_bg.bflyt"]);
            areas = Flyt.Read(pages["blyt/Page_000_middle_info.bflyt"]);
            var titles = Sarc.ReadPacked(outer["USA_en_text_title.arc"]);
            tags = [titles["Page_000_title_tag_TextBox_00.bin"], titles["Page_000_title_tag_TextBox_01.bin"]];
            run = Sarc.ReadPacked(outer["USA_en_textset.arc"])["Page_000_middle_textset_TextBox_00.bin"][..TextRun.Header];
        }
        catch (KeyNotFoundException) { throw new InvalidDataException("The SDK's default manual isn't the one this app knows."); }
    }

    /// <summary>The SDK's default manual, the one that reads DUMMY, or null without an SDK.</summary>
    public static byte[]? SdkDefault()
    {
        if (AppPaths.SdkFile([.. AppPaths.SdkMeta, "Manual.bfma"]) is not { } file) return null;
        try { return File.ReadAllBytes(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    public static string LanguageName(string code) => Names.GetValueOrDefault(code[(code.IndexOf('_') + 1)..], code);

    /// <param name="folder">The manual's folder, which its pictures are in.</param>
    /// <exception cref="InvalidDataException">It can't be made; the message is for the user.</exception>
    public static byte[] Build(IReadOnlyList<ManualSource> sources, string folder, string product, Color heading, PictureCache pictures, CancellationToken cancel) =>
        Sarc.Write(Parts(sources, folder, product, heading, pictures, cancel).ToDictionary(f => f.Key, f => f.Key.EndsWith(".arc", StringComparison.Ordinal) && f.Value is not [0x78, ..] ? Sarc.Compress(f.Value) : f.Value));

    /// <summary>The same, as it is before compressing. What is taken from an original stays as it was there.</summary>
    internal static Dictionary<string, byte[]> Parts(IReadOnlyList<ManualSource> sources, string folder, string product, Color heading, PictureCache pictures, CancellationToken cancel)
    {
        sources = [.. sources.OrderBy(s => Epub.Rank(s.Code)).ThenBy(s => s.Code, StringComparer.Ordinal)];
        // What the languages share must be the same for all, or it would change under some of them.
        var shared = new Dictionary<string, Dictionary<string, byte[]>>();
        var sharedPacked = new Dictionary<string, byte[]>();
        sources = [.. sources.Select(s => s.Original is null || Share(s.Original, shared, sharedPacked) ? s : s with { Original = null })];
        if (Whole(sources, folder, product) is { } whole) return whole;
        var manual = new LayoutManual(folder, heading, pictures, cancel);
        var languages = sources.Select(s => s.Code).ToArray();
        if (product == "") product = "WUP-X-XXXX-XXX";
        var files = new Dictionary<string, byte[]>
        {
            ["BfmaInfo.arc"] = Sarc.Write(new Dictionary<string, byte[]> { ["blyt/BfmaInfo.bflyt"] = manual.Info(languages, product) }),
            ["BfmaInfo.xml"] = InfoXml(languages, product, LanguageName, lastLineEnd: false),
        };
        manual.needsDummy = false;
        for (var i = 0; i < sources.Count; i++)
            foreach (var (name, content) in manual.Language(sources[i], i)) files[name] = content;
        foreach (var (name, content) in sharedPacked) files[name] = content;
        if (manual.needsDummy && !(shared.TryGetValue("Common_texture.arc", out var textures) && textures.ContainsKey("timg/" + Dummy)))
            files["Common_texture.arc"] = Sarc.Write(new Dictionary<string, byte[]>(textures ?? []) { ["timg/" + Dummy] = DummyTexture() });
        return files;
    }

    private bool needsDummy;

    private static bool Share(OriginalManual original, Dictionary<string, Dictionary<string, byte[]>> shared, Dictionary<string, byte[]> packed)
    {
        var own = original.Files.Keys.Where(f => f.StartsWith("Common_", StringComparison.Ordinal)).ToArray();
        foreach (var name in own)
            if (shared.TryGetValue(name, out var there) && original.Arc(name).Any(f => there.TryGetValue(f.Key, out var other) && !other.AsSpan().SequenceEqual(f.Value))) return false;
        foreach (var name in own)
        {
            if (!shared.TryGetValue(name, out var there))
            {
                shared[name] = new(original.Arc(name));
                packed[name] = original.Files[name];
                continue;
            }
            var before = there.Count;
            foreach (var (file, data) in original.Arc(name)) there.TryAdd(file, data);
            if (there.Count != before) packed[name] = Sarc.Write(there);
        }
        return true;
    }

    /// <summary>The manual as it was imported, when nothing at all is different.</summary>
    private static Dictionary<string, byte[]>? Whole(IReadOnlyList<ManualSource> sources, string folder, string product)
    {
        if (sources.Count == 0 || sources[0].Original is not { } first || !first.Files.TryGetValue("BfmaInfo.xml", out var xml)) return null;
        if (!xml.AsSpan().SequenceEqual(InfoXml([.. sources.Select(s => s.Code)], ProductOf(xml), LanguageName, lastLineEnd: false)) || !ProductOf(xml).StartsWith(product, StringComparison.Ordinal)) return null;
        var files = new Dictionary<string, byte[]>();
        foreach (var source in sources)
        {
            if (source.Original is not { } original || !original.IsWhole(source.Text, original.Plans(source.Text, folder))) return null;
            foreach (var (name, data) in original.Files)
                if (!files.TryAdd(name, data) && !files[name].AsSpan().SequenceEqual(data)) return null;
        }
        return files;
    }

    private static string ProductOf(byte[] xml) => Regex.Match(Encoding.UTF8.GetString(xml), "<productCodeAll>(.*?)</productCodeAll>").Groups[1].Value;

    public static byte[] InfoXml(IReadOnlyList<string> languages, string product, Func<string, string> name, bool lastLineEnd)
    {
        var lines = new List<string>
        {
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>",
            "<bfmaInfo xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\" version=\"1.0.0\" xmlns=\"http://www.nintendo.co.jp/sdd/2010/page\">",
            "  <body>", $"    <productCodeAll>{System.Security.SecurityElement.Escape(product)}</productCodeAll>", "    <langDataSet>",
        };
        foreach (var language in languages)
            lines.AddRange(["      <langData>", $"        <langInfo>{language}</langInfo>", $"        <regionInfo>{language[..3]}</regionInfo>", $"        <langName>{name(language)}</langName>", "      </langData>"]);
        lines.AddRange(["    </langDataSet>", "  </body>", "</bfmaInfo>"]);
        if (lastLineEnd) lines.Add("");
        return Encoding.UTF8.GetBytes(string.Join("\r\n", lines));
    }

    private byte[] Info(string[] languages, string product)
    {
        var regions = languages.Select(l => l[..3]).Distinct().ToArray();
        byte[] Pane(string name) => Flyt.Pane(info.Find("pan1", "LangInfo"), name);
        var sections = new List<byte[]>
        {
            info.Sections[0], info.Find("fnl1"), Flyt.Materials(info.Find("mat1"), languages), info.Find("pan1", "RootPane"), info.Find("pas1"),
            Pane("LangInfo"), Flyt.UserData([("LangNum", new[] { languages.Length }), .. languages.Select((l, i) => ($"Lang_{i:000}", (object)l))]),
            Pane("RegionInfo"), Flyt.UserData([("RegionNum", new[] { regions.Length }), .. regions.Select((r, i) => ($"Region_{i:000}", (object)r))]),
        };
        foreach (var region in regions)
        {
            var codes = languages.Where(l => l.StartsWith(region, StringComparison.Ordinal)).Select(l => l[4..]).ToArray();
            sections.AddRange([Pane(region), Flyt.UserData([("LangNum", new[] { codes.Length }), .. codes.Select((c, i) => ($"Lang_{i:000}", (object)c))])]);
        }
        for (var i = 0; i < languages.Length; i++)
            sections.AddRange([Flyt.TextPane(info.Find("txt1", "USA_en"), languages[i], LanguageName(languages[i]), i), Flyt.UserData([("TexResNum", new[] { 0 })])]);
        sections.AddRange([
            Pane("VersionInfo"), Flyt.UserData([("CurrentVersion", new[] { 2 }), ("Description", "Multi Region (Old Style Langinfo Include). (ManualEditor 0.33.0.0)")]),
            Pane("ProductInfo"), Flyt.UserData([("ProductCodeAll", product), ("ProductCode", product), ("ProductVersion", "0")]),
            info.Find("pae1"), info.Find("grp1")]);
        return info.Write(sections);
    }

    private IEnumerable<(string Name, byte[] Content)> Language(ManualSource source, int number)
    {
        var (code, text, original) = source;
        var plans = original?.Plans(text, folder);
        if (plans is not null && original!.IsWhole(text, plans))
        {
            foreach (var (name, data) in original.Files.Where(f => f.Key.StartsWith(code + "_", StringComparison.Ordinal))) yield return (name, data);
            yield break;
        }
        var categories = text.Categories.Where(c => c.Pages.Count > 0).ToArray();
        var pages = categories.SelectMany(c => c.Pages.Select(p => (Category: c, Page: p))).ToArray();
        if (pages.Length == 0) throw new InvalidDataException($"{code} has no pages.");
        if (pages.Length > 999) throw new InvalidDataException($"{code} has more than 999 pages.");
        Dictionary<string, byte[]> layouts = [], texts = [], titles = [], jpegs = [];
        var splits = pages.Select(_ => 1).ToArray();
        var outside = original?.NoCategory();
        // Pages that the contents show above the categories.
        bool IsOutside(ManualCategory of) => of == categories[0] && outside is not null && of.Name == "Contents";
        var keeps = plans is not null && plans.Any(p => p.Keeps);
        if (keeps) foreach (var (name, data) in original!.Own("jpeg")) jpegs[name] = data;
        for (var n = 0; n < pages.Length; n++)
        {
            cancel.ThrowIfCancellationRequested();
            if (plans?[n] is { Keeps: true, From: { } from } plan)
            {
                splits[n] = original!.Splits(from);
                foreach (var (name, data) in original.Renumbered("middle", "blyt/", from, n)) layouts[name] = data;
                foreach (var (name, data) in original.Renumbered("textset", "", from, n)) texts[name] = plan.Changed.GetValueOrDefault(name[9..], data);
                foreach (var (name, data) in original.Renumbered("text_title", "", from, n)) titles[name] = data;
            }
            else Page(n, pages[n].Page, number, layouts, texts, jpegs);
            foreach (var (box, value) in new[] { (0, Title(pages[n].Page.Title)), (1, Title(pages[n].Category.Name)) })
            {
                // Only the first page of a category has its name: the viewer gives each category the next page's that has one.
                if (box == 1 && (n > 0 && pages[n - 1].Category == pages[n].Category || IsOutside(pages[n].Category)))
                {
                    titles.Remove($"Page_{n:000}_title_tag_TextBox_01.bin");
                    titles.Remove($"Page_{n:000}_title_text_TextBox_01.bin");
                    continue;
                }
                if (plans?[n] is { Keeps: true, From: { } was } && (box == 0 ? was.Title == pages[n].Page.Title : was.Category == pages[n].Category.Name) && titles.ContainsKey($"Page_{n:000}_title_text_TextBox_0{box}.bin")) continue;
                var tag = (byte[])tags[box].Clone();
                BinaryPrimitives.WriteUInt16BigEndian(tag.AsSpan(3), (ushort)value.Length);
                if (box == 1) BinaryPrimitives.WriteSingleBigEndian(tag.AsSpan(5), (float)Math.Max(0, NameCenter - LayoutPage.Ems(value) * NameSize / 2));
                titles[$"Page_{n:000}_title_tag_TextBox_0{box}.bin"] = tag;
                titles[$"Page_{n:000}_title_text_TextBox_0{box}.bin"] = Encoding.BigEndianUnicode.GetBytes(value);
            }
        }

        var names = pages.Select((_, i) => $"PageTitle_{i:000}").Concat(categories.Select((_, i) => $"Category_{i:000}")).ToArray();
        var sections = new List<byte[]>
        {
            index.Sections[0], index.Find("fnl1"), Flyt.Materials(index.Find("mat1"), names), index.Find("pan1", "RootPane"), index.Find("pas1"), index.Find("pan1", "MetaData"),
            // SplitNumM has one number for each page: how many layouts it has. With fewer the viewer stops with an error.
            Flyt.UserData([("FlytVersion", new[] { 532 }), ("PageNum", new[] { pages.Length }), ("CategoryNum", new[] { categories.Length }), ("SplitNumM", splits)]),
        };
        for (var i = 0; i < pages.Length; i++) sections.Add(Flyt.TextPane(index.Find("txt1", "PageTitle_000"), names[i], Title(pages[i].Page.Title), i));
        var first = 0;
        for (var c = 0; c < categories.Length; c++)
        {
            var count = categories[c].Pages.Count;
            var start = first;
            var isOutside = IsOutside(categories[c]);
            sections.Add(Flyt.TextPane(index.Find("txt1", "Category_000"), names[pages.Length + c], isOutside ? outside! : Title(categories[c].Name), pages.Length + c));
            sections.Add(Flyt.UserData([("IsValid", new[] { isOutside ? 0 : 1 }), ("CategoryPageNum", new[] { count }), .. Enumerable.Range(0, count).Select(k => ($"PageID_{k:000}", (object)new[] { start + k }))]));
            first += count;
        }
        sections.AddRange([index.Find("pae1"), index.Find("grp1")]);

        if (keeps && original!.HasSameIndex([.. pages.Select(p => (p.Category.Name, p.Page.Title))]) && plans!.Select((p, n) => p.From?.Number == original.Pages[n].Number && splits[n] == original.Splits(original.Pages[n])).All(same => same) && categories.Length == text.Categories.Count)
            yield return ($"{code}_index.arc", original.Files[$"{code}_index.arc"]);
        else yield return ($"{code}_index.arc", Sarc.Write(new Dictionary<string, byte[]> { ["blyt/Index.bflyt"] = index.Write(sections) }));
        if (keeps)
        {
            // Pictures no page has any more.
            var written = layouts.Values.Select(Encoding.Latin1.GetString).ToArray();
            foreach (var unused in jpegs.Keys.Where(j => !written.Any(l => l.Contains(j, StringComparison.Ordinal))).ToArray()) jpegs.Remove(unused);
        }
        // What is as it was stays byte for byte.
        byte[] Packed(string kind, Dictionary<string, byte[]> content) =>
            original is not null && original.Own(kind) is { Count: > 0 } was && was.Count == content.Count && content.All(f => was.TryGetValue(f.Key, out var data) && data.AsSpan().SequenceEqual(f.Value)) ? original.Files[$"{code}_{kind}.arc"] : Sarc.Write(content);
        yield return ($"{code}_middle.arc", Packed("middle", layouts));
        yield return ($"{code}_text_title.arc", Packed("text_title", titles));
        yield return ($"{code}_textset.arc", Packed("textset", texts));
        if (jpegs.Count > 0) yield return ($"{code}_jpeg.arc", Packed("jpeg", jpegs));
        if (!keeps) yield break;
        foreach (var (name, data) in original!.Files.Where(f => f.Key.StartsWith(code + "_", StringComparison.Ordinal)))
            if (name[(code.Length + 1)..] is not ("index.arc" or "middle.arc" or "text_title.arc" or "textset.arc" or "jpeg.arc")) yield return (name, data);
    }

    // Where retail manuals have a category's name. The size is that of the PC's font, which is narrower than the console's.
    private const double NameCenter = 452, NameSize = 47.3;

    /// <summary>The viewer stops at the 51st title it has to show, of a page or of a category.</summary>
    public const int MostTitles = 50;

    // Never empty: the SDK has no empty texts, and the viewer may not like one.
    private static string Title(string text) => ManualText.OneLine(ManualButtons.ToGlyphs(text)) is { Length: > 0 } title ? title : " ";

    private void Page(int n, ManualEntry page, int language, Dictionary<string, byte[]> layouts, Dictionary<string, byte[]> texts, Dictionary<string, byte[]> jpegs)
    {
        var read = new Dictionary<ManualLine, PictureCache.Made>();
        foreach (var line in page.Lines.Where(l => l.Kind == LineKind.Picture))
        {
            try { read[line] = pictures.Jpeg(ManualProject.Inside(folder, line.Text), line.Width, LayoutPage.PictureWidth, cancel); }
            catch (Exception e) when (e is IOException or InvalidDataException) { throw new InvalidDataException($"“{page.Title}”: {line.Text}\n\n{e.Message}"); }
        }
        var ordered = page.Lines.Where(l => l.Kind == LineKind.Picture).Select(l => read[l]).ToArray();
        var (placed, height) = LayoutPage.Arrange(page.Lines, l => read[l].Size);
        if (placed.Count == 0) placed.Add(new(LineKind.Text, " ", 32, 20, LayoutPage.BodySize, new(656, 45)));
        var size = new SizeF(LayoutPage.Width, height);
        var location = middle.Find("usd1");

        var boxes = new List<byte[]>();
        var panes = new List<byte[]>();
        foreach (var line in placed)
        {
            if (line.Kind == LineKind.Picture)
            {
                var picture = ordered[panes.Count / 2];
                // The original's own may have such names.
                var name = $"P{n:000}_{panes.Count / 2:00}.jpg";
                while (jpegs.ContainsKey(name)) name = "X" + name;
                jpegs[name] = picture.Data;
                needsDummy = true;
                var pane = Flyt.Pane(PicturePane, $"Picture_{panes.Count / 2:00}", new PointF(line.X, -line.Y), line.Area);
                BinaryPrimitives.WriteUInt16BigEndian(pane.AsSpan(100), (ushort)(1 + panes.Count / 2));     // its material; 0 is the text's
                panes.AddRange([pane, Flyt.UserData([("JpegFileName", name)])]);
            }
            else
            {
                var name = $"TextBox_{boxes.Count / 2:00}";
                var box = Flyt.TextPane(middle.Find("txt1"), name, "", position: new PointF(line.X, -line.Y), size: line.Area);
                var isHeading = line.Kind == LineKind.Heading;
                if (isHeading) Flyt.FontSize(box, TextRun.Width(line.Size), line.Size);
                boxes.AddRange([box, location]);
                texts[$"Page_{n:000}_middle_textset_{name}.bin"] = isHeading ? TextRun.Write(run, line.Text, line.Size, heading) : TextRun.Write(run, line.Text);
            }
        }
        var materials = Enumerable.Range(0, panes.Count / 2).Select(i => Flyt.Named(PictureMaterial, $"Picture_{i:00}")).ToArray();

        List<byte[]> Head(Flyt from, string name, params byte[][] more)
        {
            var head = new List<byte[]> { Flyt.Layout(from.Sections[0], name, size) };
            if (more.Length > 0) head.Add(Flyt.Textures([Dummy]));
            foreach (var section in from.Sections.Skip(1).Take(2))
            {
                if (Flyt.Is(section, "mat1"))
                {
                    // The text's material has an editor's name for it: M9i8n7i6_ and three times the language's number.
                    var entry = Flyt.FirstMaterial(section);
                    head.Add(section.AsSpan().IndexOf("M9i8n7i6"u8) >= 0 ? Flyt.MaterialList([Flyt.Named(entry, $"M9i8n7i6_{3 * language}"), .. more]) : section);
                }
                else if (Flyt.Is(section, "fnl1")) head.Add(section);
            }
            return head;
        }

        layouts[$"blyt/Page_{n:000}_middle_0.bflyt"] = middle.Write([
            .. Head(middle, $"Page_{n:000}_middle_0", materials),
            Flyt.Pane(middle.Find("pan1", "RootPane"), size: size), middle.Find("pas1"), Flyt.Pane(middle.Find("pan1", "__AREA0__"), size: size), middle.Find("pas1"),
            .. boxes, .. panes, middle.Find("pae1"), middle.Find("pae1"), middle.Find("grp1")]);

        // The background is windows 512 high, and one more for the rest.
        var full = Math.Max(0, (int)((height - 1) / 512));
        var window = background.Find("wnd1");
        var windows = Enumerable.Range(0, full).Select(k => Flyt.Pane(window, $"__BGW_{k}__", new PointF(0, 0f - 512 * k), new SizeF(LayoutPage.Width, 512)))
            .Append(Flyt.Pane(window, "__BGW_B__", new PointF(0, 0f - 512 * full), new SizeF(LayoutPage.Width, height - 512 * full)));
        layouts[$"blyt/Page_{n:000}_middle_bg.bflyt"] = background.Write([
            .. Head(background, $"Page_{n:000}_middle_bg"), Flyt.Pane(background.Find("pan1", "RootPane"), size: size), background.Find("pas1"), .. windows, background.Find("pae1"), background.Find("grp1")]);

        layouts[$"blyt/Page_{n:000}_middle_info.bflyt"] = areas.Write([
            .. Head(areas, $"Page_{n:000}_middle_info"), Flyt.Pane(areas.Find("pan1", "RootPane"), size: size), areas.Find("pas1"), Flyt.Pane(areas.Find("pan1", "__BGRECT__"), size: size), areas.Find("usd1"),
            .. boxes, Flyt.Pane(areas.Find("pan1", "__AREARECT0__"), size: size), Flyt.UserData([("IsAreaRect", new[] { 1 }), ("LayoutIndex", new[] { 0 })]), areas.Find("pae1"), areas.Find("grp1")]);
    }

    // ------------------------------------------------------------ pictures

    private const string Dummy = "DummyTexture^q.bflim";

    // A picture pane, with its colors (white) and texture coordinates (the whole picture).
    private static readonly byte[] PicturePane = new BigEndian().Text("pic1").U32(136).Bytes([1, 5, 0xFF, 0]).PadTo(44)
        .F32(0).F32(0).PadTo(68).F32(1).F32(1).F32(0).F32(0)
        .U32(uint.MaxValue).U32(uint.MaxValue).U32(uint.MaxValue).U32(uint.MaxValue).U16(0).Bytes([1, 0])
        .F32(0).F32(0).F32(1).F32(0).F32(0).F32(1).F32(1).F32(1).ToArray();

    // Its material: white, with one texture, not repeated.
    private static readonly byte[] PictureMaterial = new BigEndian().PadTo(28).U32(0).U32(uint.MaxValue).U32(0x15).U16(0).Bytes([4, 4])
        .F32(0).F32(0).F32(0).F32(1).F32(1).F32(0).F32(0).ToArray();

    /// <summary>The texture of every picture until the viewer puts the JPEG in its place.</summary>
    private static byte[] DummyTexture() => new BigEndian().PadTo(1024).Text("FLIM").U16(0xFEFF).U16(0x14).U32(0x02020000).U32(1024 + 0x28).U16(1).U16(0)
        .Text("imag").U32(0x10).U16(4).U16(4).U16(0x100).Bytes([0x0E, 0xA2]).U32(1024).ToArray();

    // ------------------------------------------------------------ reading

    public static bool IsLayout(IReadOnlyDictionary<string, byte[]> files) => files.Keys.Any(f => f.EndsWith("_index.arc", StringComparison.Ordinal));

    /// <summary>The languages of a normal manual.</summary>
    public static string[] Languages(IReadOnlyDictionary<string, byte[]> files) =>
        [.. files.Keys.Where(f => f.EndsWith("_index.arc", StringComparison.Ordinal)).Select(f => f[..^"_index.arc".Length]).Order(StringComparer.Ordinal)];

    public static int PageCount(IReadOnlyDictionary<string, byte[]> files, string language) =>
        Flyt.Read(Sarc.ReadPacked(files[language + "_index.arc"])["blyt/Index.bflyt"]).Sections.Count(s => Flyt.Is(s, "txt1") && Flyt.Name(s).StartsWith("PageTitle_", StringComparison.Ordinal));

    /// <summary>One language's pages: texts, pictures and their order.</summary>
    /// <param name="savePicture">Saves a JPEG and returns what to call it in the page.</param>
    /// <param name="pages">Gets what they were made from, in the order of the text's pages.</param>
    /// <exception cref="InvalidDataException">Its files are damaged.</exception>
    public static ManualText Read(IReadOnlyDictionary<string, byte[]> files, string language, Func<string, byte[], string> savePicture, ICollection<string> notes, ICollection<OriginalManual.Page>? pages = null)
    {
        // Offsets and names in the layouts are read as they are, so a damaged file fails anywhere in them.
        try { return ReadPages(files, language, savePicture, notes, pages); }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or KeyNotFoundException or FormatException or OverflowException)
        {
            throw new InvalidDataException($"{ManualProject.Describe(language)} can't be read: the manual's files are damaged.", e);
        }
    }

    private static ManualText ReadPages(IReadOnlyDictionary<string, byte[]> files, string language, Func<string, byte[], string> savePicture, ICollection<string> notes, ICollection<OriginalManual.Page>? pages)
    {
        Dictionary<string, byte[]> Arc(string name) => files.TryGetValue(name, out var data) ? Sarc.ReadPacked(data) : [];
        var middle = Arc(language + "_middle.arc");
        var texts = Arc(language + "_textset.arc");
        var jpegs = Arc(language + "_jpeg.arc");
        var common = Arc("Common_jpeg.arc");
        var textures = Arc(language + "_texture.arc");
        foreach (var (name, data) in Arc("Common_texture.arc")) textures.TryAdd(name, data);
        var entries = new SortedDictionary<int, ManualEntry>();
        var manual = new ManualText();
        var lost = 0;
        var items = new Dictionary<int, List<OriginalManual.Item>>();
        Flyt.Walk(Flyt.Read(Arc(language + "_index.arc")["blyt/Index.bflyt"]), (section, _, data, _) =>
        {
            if (!Flyt.Is(section, "txt1")) return;
            var name = Flyt.Name(section);
            if (name.StartsWith("PageTitle_", StringComparison.Ordinal)) entries[int.Parse(name[10..], CultureInfo.InvariantCulture)] = new() { Title = ManualText.OneLine(ManualButtons.FromGlyphs(Flyt.Text(section))) };
            else if (name.StartsWith("Category_", StringComparison.Ordinal))
            {
                var category = new ManualCategory { Name = ManualText.OneLine(ManualButtons.FromGlyphs(Flyt.Text(section))) };
                // Pages outside of all categories.
                if (category.Name.StartsWith("__", StringComparison.Ordinal)) category.Name = "Contents";
                foreach (var (_, value) in data.Where(d => d.Name.StartsWith("PageID_", StringComparison.Ordinal)))
                    if (value is int[] { Length: > 0 } id && entries.TryGetValue(id[0], out var page)) category.Pages.Add(page);
                manual.Categories.Add(category);
            }
        });

        foreach (var (n, entry) in entries)
        {
            var found = new List<(int Part, RectangleF Block, RectangleF Area, string Text, string Bin)>();
            for (var part = 0; middle.TryGetValue($"blyt/Page_{n:000}_middle_{part}.bflyt", out var layout); part++)
            {
                var current = part;
                var flyt = Flyt.Read(layout);
                Flyt.Walk(flyt, (section, at, data, block) =>
                {
                    var area = new RectangleF(at.X, -at.Y, Flyt.Size(section).Width, Flyt.Size(section).Height);
                    if (Flyt.Is(section, "txt1") && texts.TryGetValue($"Page_{n:000}_middle_textset_{Flyt.Name(section)}.bin", out var bin))
                    {
                        if (TextRun.Read(bin) is { Length: > 0 } text) found.Add((current, block, area, text, $"middle_textset_{Flyt.Name(section)}.bin"));
                    }
                    else if (Flyt.Is(section, "pic1"))
                    {
                        string? saved = null;
                        if (data.FirstOrDefault(d => d.Name == "JpegFileName").Value is string file)
                        {
                            if (jpegs.TryGetValue(file, out var jpeg) || common.TryGetValue(file, out jpeg)) saved = savePicture(file, jpeg);
                        }
                        else if (flyt.Texture(section) is { } texture && textures.TryGetValue("timg/" + texture, out var bflim))
                        {
                            // A frame is drawn around something, and the dummy stands for nothing.
                            if (texture == Dummy || texture.Contains("frame", StringComparison.OrdinalIgnoreCase)) return;
                            if (Bflim.ToPng(bflim) is { } png) saved = savePicture(texture.Split('^', '.')[0] + ".png", png);
                        }
                        if (saved is null) lost++;
                        else found.Add((current, block, area, $"[img: {saved} {Math.Clamp((int)Math.Round(area.Width), 16, LayoutPage.PictureWidth)}]", ""));
                    }
                });
            }
            var body = new StringBuilder();
            var own = items[n] = [];
            (int Part, float Y, float X, string Text, string Bin, float Width)? last = null;
            foreach (var item in Ordered(found))
            {
                // What is close together is one paragraph, and what is beside each other one line.
                if (last is { } before)
                {
                    var beside = item.Part == before.Part && item.Y - before.Y < 12 && !item.Text.StartsWith('[') && !before.Text.StartsWith('[');
                    body.Append(beside ? " " : item.Part == before.Part && item.Y - before.Y < 48 ? "\n" : "\n\n");
                }
                if (item.Bin != "" && item.Text != "•") own.Add(new(item.Bin, body.Length, item.Text, item.Width));
                body.Append(item.Text == "•" ? "-" : item.Text);
                last = item;
            }
            entry.Body = body.ToString();
        }
        if (lost > 0) notes.Add($"{language}: {lost} picture{(lost == 1 ? "" : "s")} of the layout couldn't be read and {(lost == 1 ? "isn't" : "aren't")} in the text. Pages that keep their layout still have {(lost == 1 ? "it" : "them")}.");
        // Pages no category has.
        var rest = entries.Values.Except(manual.Pages).ToArray();
        if (rest.Length > 0)
        {
            var category = new ManualCategory { Name = "Contents" };
            category.Pages.AddRange(rest);
            manual.Categories.Add(category);
        }
        if (pages is not null)
        {
            // As the text file has them.
            var written = ManualText.Parse(manual.Write());
            foreach (var (category, page, made) in manual.Categories.Zip(written.Categories).SelectMany(c => c.First.Pages.Zip(c.Second.Pages, (p, w) => (c.Second.Name, p, w))))
            {
                var number = entries.First(e => e.Value == page).Key;
                pages.Add(new(number, category, made.Title, made.Body, made.Body == page.Body ? [.. items[number]] : []));
            }
        }
        return manual;
    }

    /// <summary>In reading order: what is in the same group of the layout stays together, and a picture that is in a text (which a page can't have) comes after it.</summary>
    private static IEnumerable<(int Part, float Y, float X, string Text, string Bin, float Width)> Ordered(List<(int Part, RectangleF Block, RectangleF Area, string Text, string Bin)> found)
    {
        static PointF Middle(RectangleF area) => new(area.X + area.Width / 2, area.Y + area.Height / 2);
        // A picture that isn't in a group goes to the one of the text it's in.
        var all = found.Select(f => f.Text[0] == '[' && f.Block == f.Area && found.Find(t => t.Part == f.Part && t.Text[0] != '[' && t.Area.Contains(Middle(f.Area))) is { Text: not null } host ? f with { Block = host.Block } : f);
        foreach (var part in all.GroupBy(f => f.Part).OrderBy(g => g.Key))
            foreach (var block in part.GroupBy(f => f.Block).OrderBy(g => MathF.Round(g.Key.Y)).ThenBy(g => g.Key.X))
            {
                var texts = block.Where(b => b.Text[0] != '[').ToArray();
                var sorted = block.Select(b =>
                {
                    if (b.Text[0] != '[') return (b, b.Area.Y, b.Area.X);
                    var middle = Middle(b.Area);
                    foreach (var t in texts)
                    {
                        if (t.Area.Contains(middle)) return (b, t.Area.Y, t.Area.X + 1);
                        if (b.Area.Right <= t.Area.X && middle.Y >= t.Area.Y && middle.Y < t.Area.Bottom) return (b, t.Area.Y, t.Area.X - 1);
                    }
                    return (b, b.Area.Y, b.Area.X);
                });
                foreach (var (item, y, x) in sorted.OrderBy(s => s.Item2).ThenBy(s => s.Item3)) yield return (item.Part, y, x, item.Text, item.Bin, Room(item));
            }

        // Up to the end of its group or the page, or to what is beside it.
        float Room((int Part, RectangleF Block, RectangleF Area, string Text, string Bin) item)
        {
            var end = item.Block.IsEmpty || item.Block.Right < item.Area.X + 16 ? LayoutPage.Width - 32 : Math.Min(item.Block.Right - 8, LayoutPage.Width - 32);
            foreach (var other in found)
                if (other.Part == item.Part && other.Bin != item.Bin && other.Area.X > item.Area.X + 24 && Math.Min(other.Area.Bottom, item.Area.Y + 40) - Math.Max(other.Area.Y, item.Area.Y) > 6) end = Math.Min(end, other.Area.X - 8);
            return end - item.Area.X;
        }
    }
}

/// <summary>A text as the e-Manual app has it: runs, each with its place, size and color.</summary>
internal static class TextRun
{
    public const int Header = 34;

    /// <summary>How much of their width on the PC texts have on the console, about.</summary>
    private const float Wide = 0.94f;

    public static float Width(float size) => size * 25 / 32;

    /// <summary>One run like the template's, with the same size and color.</summary>
    public static byte[] Write(byte[] template, string text)
    {
        var bytes = new byte[Header + text.Length * 2];
        template.AsSpan(0, Header).CopyTo(bytes);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(4), (ushort)text.Length);
        Encoding.BigEndianUnicode.GetBytes(text, bytes.AsSpan(Header));
        return bytes;
    }

    public static byte[] Write(byte[] template, string text, float size, Color color)
    {
        var bytes = Write(template, text);
        // The y goes with the size, as in retail manuals.
        BinaryPrimitives.WriteSingleBigEndian(bytes.AsSpan(10), BinaryPrimitives.ReadSingleBigEndian(template.AsSpan(10)) * size / BinaryPrimitives.ReadSingleBigEndian(template.AsSpan(18)));
        BinaryPrimitives.WriteSingleBigEndian(bytes.AsSpan(14), Width(size));
        BinaryPrimitives.WriteSingleBigEndian(bytes.AsSpan(18), size);
        (bytes[26], bytes[27], bytes[28]) = (color.R, color.G, color.B);
        return bytes;
    }

    private sealed record Run(byte[] Head, string Text)
    {
        public float X => BinaryPrimitives.ReadSingleBigEndian(Head.AsSpan(6));
        public float Y => BinaryPrimitives.ReadSingleBigEndian(Head.AsSpan(10));
        public float Size => BinaryPrimitives.ReadSingleBigEndian(Head.AsSpan(18));

        public byte[] Write(string text, float x, float y)
        {
            var bytes = new byte[Header + text.Length * 2];
            Head.CopyTo(bytes, 0);
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(4), (ushort)text.Length);
            BinaryPrimitives.WriteSingleBigEndian(bytes.AsSpan(6), x);
            BinaryPrimitives.WriteSingleBigEndian(bytes.AsSpan(10), y);
            Encoding.BigEndianUnicode.GetBytes(text, bytes.AsSpan(Header));
            return bytes;
        }
    }

    private static List<Run> Runs(byte[] data)
    {
        var runs = new List<Run>();
        for (var at = 0; at + Header <= data.Length;)
        {
            int length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at + 4)) * 2;
            if (at + Header + length > data.Length) break;
            runs.Add(new(data[at..(at + Header)], Encoding.BigEndianUnicode.GetString(data, at + Header, length)));
            at += Header + length;
        }
        return runs;
    }

    /// <summary>The runs for drawing them: place, size, color and text.</summary>
    public static IEnumerable<(float X, float Y, float Size, Color Color, string Text)> Drawn(byte[] data) =>
        Runs(data).Select(r => (r.X, r.Y, r.Size, Color.FromArgb(r.Head[26], r.Head[27], r.Head[28]), r.Text.Replace("\0", "")));

    /// <summary>The text with other words, at the same place and as it looked.</summary>
    /// <param name="width">How wide a text of one line may be.</param>
    /// <exception cref="InvalidDataException">There's no room for it; the message says why.</exception>
    public static byte[] Rewrite(byte[] data, string before, IReadOnlyList<OriginalManual.TextLine> lines, float width)
    {
        var runs = Runs(data);
        if (runs.Count == 0 || runs.Any(r => !r.Head.AsSpan(14).SequenceEqual(runs[0].Head.AsSpan(14)))) throw new InvalidDataException("a text with several colors or sizes was changed");
        var rows = runs.GroupBy(r => MathF.Round(r.Y)).OrderByDescending(g => g.Key).Select(g => g.OrderBy(r => r.X).ToArray()).ToArray();
        var plain = rows.All(r => r.Length == 1) && rows.Max(r => r[0].X) - rows.Min(r => r[0].X) <= 4;
        // One line is better than all of them anew, if it has the room.
        byte[] made;
        try { made = Replaced(rows, runs, before, lines, width); }
        catch (InvalidDataException) when (plain) { made = Wrapped(rows, lines, width); }
        // It must read as what was typed.
        static string Plain(string text) => Regex.Replace(Regex.Replace(text, @"(?m)^\s*(## |- )", ""), @"\s+", "");
        if (Plain(Read(made)) != Plain(string.Join('\n', lines.Select(l => l.Text)))) throw new InvalidDataException("a text was changed in a way its layout can't have");
        return made;
    }

    // Whole lines, all at the same place.
    private static byte[] Wrapped(Run[][] rows, IReadOnlyList<OriginalManual.TextLine> lines, float width)
    {
        var first = rows[0][0];
        var size = first.Size;
        var ys = rows.Select(r => r[0].Y).ToArray();
        var steps = ys.Zip(ys.Skip(1), (a, b) => a - b).ToArray();
        var pitch = steps.Length > 0 ? steps.Min() : size * 1.18f;
        var gap = steps.Where(s => s > size * 1.6f).DefaultIfEmpty(pitch * 1.6f).Min();
        var bullet = rows.Select(r => Regex.Match(r[0].Text, @"^\s*[◆♦•]\s*")).FirstOrDefault(m => m.Success)?.Value ?? "◆ ";
        var most = rows.Max(r => LayoutPage.Ems(r[0].Text));
        if (rows.Length == 1) most = Math.Max(most, (width - first.X) / (size * Wide));
        var made = new List<byte[]>();
        var x = rows.Max(r => r[0].X);
        var y = ys[0];
        foreach (var line in lines)
        {
            if (made.Count > 0 && line.Gap) y -= gap - pitch;
            var text = line.Text;
            if (text.StartsWith("## ", StringComparison.Ordinal)) text = text[3..];
            else if (text.StartsWith("- ", StringComparison.Ordinal)) text = bullet + text[2..];
            foreach (var part in LayoutPage.Wrap(text, most + 0.01))
            {
                if (y < ys[^1] - 1) throw new InvalidDataException("a text is too long for its place in the layout");
                made.Add(first.Write(part, x, y));
                y -= pitch;
            }
        }
        return [.. made.SelectMany(m => m)];
    }

    // Lines around a picture, or of several parts: one of them is changed.
    private static byte[] Replaced(Run[][] rows, List<Run> runs, string before, IReadOnlyList<OriginalManual.TextLine> lines, float width)
    {
        static string Flat(string text) => Regex.Replace(Regex.Replace(text, @"(?m)^\s*(## |- )", ""), @"\s+", " ").Trim();
        string old = Flat(before), now = Flat(string.Join(' ', lines.Select(l => l.Text.StartsWith("- ", StringComparison.Ordinal) ? l.Text[2..] : l.Text)));
        int start = 0, end = 0;
        while (start < Math.Min(old.Length, now.Length) && old[start] == now[start]) start++;
        while (end < Math.Min(old.Length, now.Length) - start && old[^(end + 1)] == now[^(end + 1)]) end++;
        // Whole words.
        while (start > 0 && old[start - 1] != ' ') start--;
        while (end > 0 && old[^end] != ' ') end--;
        string gone = old[start..(old.Length - end)].Trim(), come = now[start..Math.Max(start, now.Length - end)].Trim();
        // With nothing to find, the word before.
        if (gone == "")
        {
            var from = start > 1 ? old.LastIndexOf(' ', start - 2) + 1 : 0;
            (gone, come) = (old[from..start].Trim(), (now[from..start] + come).Trim());
        }
        string Shown(Run run) => ManualButtons.FromGlyphs(run.Text.Replace('\u00A0', ' ').Replace("\0", ""));
        var places = runs.Where(r => gone != "" && Shown(r).Contains(gone, StringComparison.Ordinal)).ToArray();
        if (places.Length != 1 || Shown(places[0]).Split(gone).Length != 2) throw new InvalidDataException("a text around a picture was changed in several lines");
        var run = places[0];
        var text = ManualButtons.ToGlyphs(Shown(run).Replace(gone, come, StringComparison.Ordinal));
        var row = rows.First(r => r.Contains(run));
        var wider = (float)(LayoutPage.Ems(text) - LayoutPage.Ems(run.Text)) * run.Size * Wide;
        float End(Run[] of) => of[^1].X + (float)LayoutPage.Ems(of[^1].Text) * of[^1].Size * Wide;
        // The widths aren't the console's, so a little more is as good as the same.
        if (wider > 0 && End(row) + wider > Math.Max(rows.Max(End) * 1.015f, rows.Length == 1 ? width : 0)) throw new InvalidDataException("a text is too long for its place in the layout");
        var after = row.SkipWhile(r => r != run).Skip(1).ToHashSet();
        return [.. runs.SelectMany(r => r == run ? r.Write(text, r.X, r.Y) : after.Contains(r) ? r.Write(r.Text, r.X + wider, r.Y) : r.Write(r.Text, r.X, r.Y))];
    }

    /// <summary>The text with what it means to an editor: big text is a heading, a gap is a new paragraph.</summary>
    public static string Read(byte[] data)
    {
        var runs = new List<(float X, float Y, float Size, string Text)>();
        for (var at = 0; at + Header <= data.Length;)
        {
            float F(int offset) => BinaryPrimitives.ReadSingleBigEndian(data.AsSpan(at + offset));
            int length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at + 4)) * 2;
            if (at + Header + length > data.Length) break;
            runs.Add((F(6), F(10), F(18), Encoding.BigEndianUnicode.GetString(data, at + Header, length).Replace(' ', ' ').Replace("\0", "")));
            at += Header + length;
        }
        if (runs.Count == 0) return "";
        var size = runs.Max(r => r.Size);
        var lines = runs.GroupBy(r => MathF.Round(r.Y)).OrderByDescending(g => g.Key).Select(g => (Y: g.Key, Text: string.Concat(g.OrderBy(r => r.X).Select(r => r.Text)))).ToArray();
        var text = new StringBuilder(lines[0].Text.Trim());
        for (var i = 1; i < lines.Length; i++)
        {
            var between = lines[i - 1].Y - lines[i].Y;
            var mark = lines[i].Text.TrimStart();
            text.Append(between > size * 1.6 ? "\n\n" : mark.Length > 0 && "◆♦•".Contains(mark[0]) || mark.StartsWith("- ", StringComparison.Ordinal) ? "\n" : " ").Append(lines[i].Text.Trim());
        }
        var shown = ManualButtons.FromGlyphs(text.ToString());
        shown = Regex.Replace(shown, @"(?m)^[◆♦•]\s*(?=\S)", "- ");
        shown = Regex.Replace(shown, " {2,}", " ").Trim();
        return size >= 35 && lines.Length < 3 && !shown.Contains('{') && shown.Length > 1 ? "## " + shown.Replace('\n', ' ') : shown;
    }
}

/// <summary>A layout file (BFLYT): a header and sections, which are kept as bytes.</summary>
internal sealed class Flyt(byte[] header, List<byte[]> sections)
{
    public List<byte[]> Sections => sections;

    public static Flyt Read(byte[] data)
    {
        try
        {
            int at = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(6)), count = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(16));
            var head = data[..at];
            var found = new List<byte[]>();
            for (var i = 0; i < count; i++)
            {
                var size = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(at + 4));
                found.Add(data[at..(at + size)]);
                at += size;
            }
            return new Flyt(head, found);
        }
        catch (Exception e) when (e is ArgumentException or OverflowException) { throw new InvalidDataException("A layout of the manual is damaged.", e); }
    }

    public byte[] Write(IReadOnlyList<byte[]> content)
    {
        var bytes = new BigEndian().Bytes(header);
        foreach (var section in content) bytes.Bytes(section);
        var data = bytes.ToArray();
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(12), data.Length);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(16), (ushort)content.Count);
        return data;
    }

    public byte[] Find(string kind, string? name = null) => sections.Find(s => Is(s, kind) && (name is null || Name(s) == name)) ?? throw new InvalidDataException($"The SDK's default manual has no {kind} {name}.");

    public static bool Is(byte[] section, string kind) => section.AsSpan(0, 4).SequenceEqual(Encoding.ASCII.GetBytes(kind));

    public static string Name(byte[] pane) => Encoding.ASCII.GetString(pane, 12, 24).TrimEnd('\0');

    public static SizeF Size(byte[] pane) => new(BinaryPrimitives.ReadSingleBigEndian(pane.AsSpan(76)), BinaryPrimitives.ReadSingleBigEndian(pane.AsSpan(80)));

    public static byte[] Pane(byte[] from, string? name = null, PointF? position = null, SizeF? size = null)
    {
        var pane = (byte[])from.Clone();
        if (name is not null)
        {
            pane.AsSpan(12, 24).Clear();
            Encoding.ASCII.GetBytes(name, pane.AsSpan(12, 24));
        }
        if (position is { } at)
        {
            BinaryPrimitives.WriteSingleBigEndian(pane.AsSpan(44), at.X);
            BinaryPrimitives.WriteSingleBigEndian(pane.AsSpan(48), at.Y);
        }
        if (size is { } area)
        {
            BinaryPrimitives.WriteSingleBigEndian(pane.AsSpan(76), area.Width);
            BinaryPrimitives.WriteSingleBigEndian(pane.AsSpan(80), area.Height);
        }
        return pane;
    }

    public static byte[] TextPane(byte[] from, string name, string text, int? material = null, PointF? position = null, SizeF? size = null)
    {
        var bytes = new BigEndian().Bytes(Pane(from[..0xA0], name, position, size));
        var length = text == "" ? 0 : text.Length * 2 + 2;
        if (length > 0) bytes.Bytes(Encoding.BigEndianUnicode.GetBytes(text + "\0"));
        var pane = bytes.Align().ToArray();
        BinaryPrimitives.WriteInt32BigEndian(pane.AsSpan(4), pane.Length);
        BinaryPrimitives.WriteUInt16BigEndian(pane.AsSpan(84), (ushort)length);
        BinaryPrimitives.WriteUInt16BigEndian(pane.AsSpan(86), (ushort)length);
        if (material is { } number) BinaryPrimitives.WriteUInt16BigEndian(pane.AsSpan(88), (ushort)number);
        return pane;
    }

    public static void FontSize(byte[] textPane, float width, float height)
    {
        BinaryPrimitives.WriteSingleBigEndian(textPane.AsSpan(0x70), width);
        BinaryPrimitives.WriteSingleBigEndian(textPane.AsSpan(0x74), height);
    }

    /// <summary>The text stored in a text pane itself.</summary>
    public static string Text(byte[] pane)
    {
        int length = BinaryPrimitives.ReadUInt16BigEndian(pane.AsSpan(84)), at = BinaryPrimitives.ReadInt32BigEndian(pane.AsSpan(100));
        return length == 0 || at < 0 || at + length > pane.Length ? "" : Encoding.BigEndianUnicode.GetString(pane, at, length).TrimEnd('\0');
    }

    public static byte[] Layout(byte[] from, string name, SizeF size) =>
        Sized(new BigEndian().Bytes(from[..12]).F32(size.Width).F32(size.Height).Bytes(from[20..28]).Text(name + "\0"));

    public static byte[] FirstMaterial(byte[] section)
    {
        var at = BinaryPrimitives.ReadInt32BigEndian(section.AsSpan(12));
        return section[at..(at + 40)];
    }

    public static byte[] Named(byte[] material, string name) => new BigEndian().Text(name).PadTo(28).Bytes(material[28..]).ToArray();

    /// <summary>Materials like the first one of a section, with these names.</summary>
    public static byte[] Materials(byte[] section, IEnumerable<string> names) => MaterialList([.. names.Select(n => Named(FirstMaterial(section), n))]);

    public static byte[] MaterialList(IReadOnlyList<byte[]> materials)
    {
        var bytes = new BigEndian().Text("mat1").U32(0).U16(materials.Count).U16(0);
        var at = bytes.Length + 4 * materials.Count;
        foreach (var material in materials)
        {
            bytes.U32((uint)at);
            at += material.Length;
        }
        foreach (var material in materials) bytes.Bytes(material);
        return Sized(bytes);
    }

    public static byte[] Textures(IReadOnlyList<string> names)
    {
        var bytes = new BigEndian().Text("txl1").U32(0).U16(names.Count).U16(0);
        var at = 4 * names.Count;
        foreach (var name in names)
        {
            bytes.U32((uint)at);
            at += name.Length + 1;
        }
        foreach (var name in names) bytes.Text(name + "\0");
        return Sized(bytes);
    }

    /// <summary>User data: numbers (int[]) and texts (string) with names. The numbers come first, then each entry's text and name.</summary>
    public static byte[] UserData(IReadOnlyList<(string Name, object Value)> entries)
    {
        var head = 4 + 12 * entries.Count;
        var numbers = new BigEndian();
        foreach (var value in entries.Select(e => e.Value).OfType<int[]>().SelectMany(v => v)) numbers.U32((uint)value);
        var texts = new BigEndian();
        var number = head;
        var bytes = new BigEndian().Text("usd1").U32(0).U16(entries.Count).U16(0);
        for (var i = 0; i < entries.Count; i++)
        {
            var (name, value) = entries[i];
            int data, count, kind;
            if (value is string text)
            {
                data = head + numbers.Length + texts.Length;
                texts.Text(text + "\0");
                (count, kind) = (Encoding.UTF8.GetByteCount(text), 0);
            }
            else
            {
                (data, count, kind) = (number, ((int[])value).Length, 1);
                number += 4 * count;
            }
            var entry = 4 + 12 * i;
            bytes.U32((uint)(head + numbers.Length + texts.Length - entry)).U32((uint)(data - entry)).U16(count).Bytes([(byte)kind, 0]);
            texts.Text(name + "\0");
        }
        return Sized(bytes.Bytes(numbers.ToArray()).Bytes(texts.ToArray()));
    }

    /// <summary>The texture of a picture pane, as a file name.</summary>
    public string? Texture(byte[] picture) => Texture(BinaryPrimitives.ReadUInt16BigEndian(picture.AsSpan(100)));

    /// <summary>The texture of a material, as a file name.</summary>
    public string? Texture(int number)
    {
        if (sections.Find(x => Is(x, "mat1")) is not { } materials || sections.Find(x => Is(x, "txl1")) is not { } textures) return null;
        if (number >= BinaryPrimitives.ReadUInt16BigEndian(materials.AsSpan(8))) return null;
        var material = BinaryPrimitives.ReadInt32BigEndian(materials.AsSpan(12 + 4 * number));
        if ((BinaryPrimitives.ReadInt32BigEndian(materials.AsSpan(material + 36)) & 3) == 0) return null;
        int texture = BinaryPrimitives.ReadUInt16BigEndian(materials.AsSpan(material + 40));
        if (texture >= BinaryPrimitives.ReadUInt16BigEndian(textures.AsSpan(8))) return null;
        var name = 12 + BinaryPrimitives.ReadInt32BigEndian(textures.AsSpan(12 + 4 * texture));
        return Encoding.ASCII.GetString(textures, name, Array.IndexOf(textures, (byte)0, name) - name);
    }

    /// <summary>What black and white become in a material.</summary>
    public (Color Black, Color White)? Colors(int number)
    {
        if (sections.Find(x => Is(x, "mat1")) is not { } materials || number >= BinaryPrimitives.ReadUInt16BigEndian(materials.AsSpan(8))) return null;
        var at = BinaryPrimitives.ReadInt32BigEndian(materials.AsSpan(12 + 4 * number)) + 28;
        Color Of(int k) => Color.FromArgb(materials[k + 3], materials[k], materials[k + 1], materials[k + 2]);
        return (Of(at), Of(at + 4));
    }

    /// <summary>Every pane with where it is on the page, its user data and the group it's in (a part of the page's area).</summary>
    /// <param name="textsInParent">Whether a text's place gets that of the pane it's in, which its runs then make up for.</param>
    public static void Walk(Flyt layout, Action<byte[], PointF, List<(string Name, object? Value)>, RectangleF> pane, bool textsInParent = false)
    {
        // A pane's place is relative to the one it's in, but a text's to the whole area.
        var parents = new Stack<(PointF At, PointF Area, RectangleF Block)>([(PointF.Empty, PointF.Empty, RectangleF.Empty)]);
        var last = parents.Peek();
        for (var i = 0; i < layout.Sections.Count; i++)
        {
            var section = layout.Sections[i];
            if (Is(section, "pas1")) parents.Push(last);
            else if (Is(section, "pae1")) { if (parents.Count > 1) parents.Pop(); }
            else if (new[] { "pan1", "txt1", "pic1", "wnd1", "prt1", "bnd1" }.Any(k => Is(section, k)))
            {
                var parent = parents.Peek();
                var from = Is(section, "txt1") && !textsInParent ? parent.Area : parent.At;
                var at = new PointF(from.X + BinaryPrimitives.ReadSingleBigEndian(section.AsSpan(44)), from.Y + BinaryPrimitives.ReadSingleBigEndian(section.AsSpan(48)));
                var isArea = parents.Count == 1 || Name(section).StartsWith("__AREA", StringComparison.Ordinal);
                // What is directly in the area is a group of its own.
                var block = isArea ? RectangleF.Empty : parent.Block == RectangleF.Empty ? new RectangleF(at.X, -at.Y, Size(section).Width, Size(section).Height) : parent.Block;
                last = (at, isArea ? at : parent.Area, block);
                pane(section, at, i + 1 < layout.Sections.Count && Is(layout.Sections[i + 1], "usd1") ? ReadUserData(layout.Sections[i + 1]) : [], block);
            }
        }
    }

    private static List<(string, object?)> ReadUserData(byte[] section)
    {
        var found = new List<(string, object?)>();
        int count = BinaryPrimitives.ReadUInt16BigEndian(section.AsSpan(8));
        for (var i = 0; i < count; i++)
        {
            var entry = 12 + 12 * i;
            int name = entry + BinaryPrimitives.ReadInt32BigEndian(section.AsSpan(entry)), data = entry + BinaryPrimitives.ReadInt32BigEndian(section.AsSpan(entry + 4));
            int length = BinaryPrimitives.ReadUInt16BigEndian(section.AsSpan(entry + 8));
            var key = Encoding.UTF8.GetString(section, name, Array.IndexOf(section, (byte)0, name) - name);
            found.Add((key, section[entry + 10] switch
            {
                0 => Encoding.UTF8.GetString(section, data, length),
                1 => Enumerable.Range(0, length).Select(k => BinaryPrimitives.ReadInt32BigEndian(section.AsSpan(data + 4 * k))).ToArray(),
                _ => null,
            }));
        }
        return found;
    }

    private static byte[] Sized(BigEndian section)
    {
        var bytes = section.Align().ToArray();
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(4), bytes.Length);
        return bytes;
    }
}
