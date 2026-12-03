using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace WiiUUnityTools;

/// <summary>The XHTML manual: a Manual.bfma with an EPUB for each language, which the console's browser shows.</summary>
internal static partial class Epub
{
    public const string Mimetype = "application/epub+zip";
    /// <summary>The GamePad's screen.</summary>
    public const int PageWidth = 854, PageHeight = 480;
    private const int BarHeight = 64;
    private const string Suffix = "_Manual.epub";
    private const string Xhtml = "application/xhtml+xml";
    private const long MostUnpacked = 512L << 20;

    public static readonly XNamespace Html = "http://www.w3.org/1999/xhtml";
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg", XLink = "http://www.w3.org/1999/xlink";
    /// <summary>On a button's picture: which one it is.</summary>
    public const string ButtonName = "data-button";
    public static readonly XNamespace Opf = "http://www.idpf.org/2007/opf";
    private static readonly XNamespace Container = "urn:oasis:names:tc:opendocument:xmlns:container";
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    // ------------------------------------------------------------ packing

    public static byte[] Build(IReadOnlyDictionary<string, string> bookFolders, string product, byte[]? music)
    {
        var files = bookFolders.ToDictionary(b => b.Key + Suffix, b => Zip(b.Value));
        if (music is not null) files[ManualProject.MusicFile] = music;
        var languages = bookFolders.Keys.OrderBy(Rank).ThenBy(l => l, StringComparer.Ordinal).ToArray();
        files["BfmaInfo.xml"] = LayoutManual.InfoXml(languages, product == "" ? "WUP-X-XXXX-XXX" : $"{product}-{languages[0][..3]}-00", l => l[4..], lastLineEnd: true);
        return Sarc.Write(files);
    }

    // As in Nintendo's manuals.
    internal static int Rank(string code)
    {
        var region = Array.IndexOf(["JPN", "USA", "EUR", "CHN", "TWN", "KOR"], code[..3]);
        return region * 100 + Math.Max(0, Array.IndexOf(["ja", "en", "fr", "de", "es", "it", "nl", "pt", "ru"], code[4..]));
    }

    private static byte[] Zip(string folder)
    {
        using var data = new MemoryStream();
        using (var zip = new ZipArchive(data, ZipArchiveMode.Create, leaveOpen: true))
        {
            var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).Order(StringComparer.Ordinal);
            // An EPUB begins with its type, not compressed.
            foreach (var file in files.OrderBy(f => f != "mimetype"))
            {
                var entry = zip.CreateEntry(file, file == "mimetype" || TypeOf(file)[..6] is "video/" or "audio/" ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
                entry.LastWriteTime = new DateTimeOffset(2015, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var stream = entry.Open();
                stream.Write(File.ReadAllBytes(Path.Combine(folder, file)));
            }
        }
        return data.ToArray();
    }

    public static bool IsXhtml(IReadOnlyDictionary<string, byte[]> files) => files.Keys.Any(IsBook);

    /// <summary>Whether a file of a Manual.bfma is one language's EPUB.</summary>
    public static bool IsBook(string file) => file.EndsWith(Suffix, StringComparison.Ordinal);

    public static string[] Languages(IReadOnlyDictionary<string, byte[]> files) =>
        [.. files.Keys.Where(IsBook).Select(f => f[..^Suffix.Length]).Order(StringComparer.Ordinal)];

    public static byte[] Book(IReadOnlyDictionary<string, byte[]> files, string language) => files[language + Suffix];

    /// <summary>Unpacks an EPUB. Nothing is written outside the folder.</summary>
    public static void Unpack(byte[] epub, string folder)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(epub), ZipArchiveMode.Read);
            if (zip.Entries.Sum(e => e.Length) > MostUnpacked) throw new InvalidDataException("This EPUB is too big.");
            if (zip.GetEntry("META-INF/container.xml") is null) throw new InvalidDataException("This isn't an EPUB: it has no META-INF/container.xml.");
            foreach (var entry in zip.Entries.Where(e => !e.FullName.EndsWith('/')))
            {
                var path = ManualProject.Inside(folder, entry.FullName);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var from = entry.Open();
                using var to = File.Create(path);
                from.CopyTo(to);
            }
        }
        catch (InvalidDataException e) when (e.Message.Contains("central directory", StringComparison.OrdinalIgnoreCase)) { throw new InvalidDataException("This isn't an EPUB.", e); }
    }

    // ------------------------------------------------------------ a book's files

    /// <summary>The path of the package file (content.opf), relative to the book's folder.</summary>
    public static string PackageFile(string folder)
    {
        var file = Path.Combine(folder, "META-INF", "container.xml");
        if (!File.Exists(file)) throw new InvalidDataException("META-INF/container.xml is missing.");
        return Load(file).Descendants(Container + "rootfile").FirstOrDefault()?.Attribute("full-path")?.Value ?? throw new InvalidDataException("META-INF/container.xml doesn't name the book's package file.");
    }

    /// <summary>The pages in reading order, relative to the book's folder, then the table of contents if it isn't one of them.</summary>
    public static List<string> Pages(string folder)
    {
        var package = PackageFile(folder);
        var from = package.Contains('/') ? package[..(package.LastIndexOf('/') + 1)] : "";
        var root = Load(ManualProject.Inside(folder, package)).Root!;
        var items = root.Descendants(Opf + "item").Where(i => i.Attribute("id") is not null && i.Attribute("href") is not null).ToArray();
        var pages = root.Descendants(Opf + "itemref").Select(r => items.FirstOrDefault(i => i.Attribute("id")!.Value == r.Attribute("idref")?.Value)).OfType<XElement>().ToList();
        pages.AddRange(items.Where(i => i.Attribute("media-type")?.Value is Xhtml or "text/html" && !pages.Contains(i)));
        return [.. pages.Select(i => from + Uri.UnescapeDataString(i.Attribute("href")!.Value)).Distinct()];
    }

    /// <summary>What the package says each file is. Pages can be XHTML, which must be well-formed, or HTML, as in Paper Mario: Color Splash.</summary>
    public static Dictionary<string, string> Types(string folder)
    {
        var package = PackageFile(folder);
        var from = package.Contains('/') ? package[..(package.LastIndexOf('/') + 1)] : "";
        var types = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in Load(ManualProject.Inside(folder, package)).Root!.Descendants(Opf + "item"))
            if (item.Attribute("href")?.Value is { } href && item.Attribute("media-type")?.Value is { Length: > 0 } type) types[from + Uri.UnescapeDataString(href)] = type;
        return types;
    }

    /// <summary>Whether a page must be well-formed XML.</summary>
    public static bool IsXml(string folder, string file)
    {
        try { return (Types(folder).TryGetValue(file, out var type) ? type : TypeOf(file)) != "text/html"; }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { return TypeOf(file) != "text/html"; }
    }

    private static XDocument LoadPage(string file, string type)
    {
        if (type != "text/html") return Load(file);
        return new XDocument(HtmlReader.Parse(HtmlReader.ReadText(file)));
    }

    public static string TypeOf(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".xhtml" => Xhtml, ".html" or ".htm" => "text/html", ".css" => "text/css", ".js" => "text/javascript", ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif", ".svg" => "image/svg+xml", ".bmp" => "image/bmp", ".ttf" => "font/ttf", ".otf" => "font/otf", ".woff" => "font/woff", ".json" => "application/json",
        ".xml" => "application/xml", ".mp3" => "audio/mpeg", ".ogg" => "audio/ogg", ".m4a" => "audio/mp4", ".wav" => "audio/wav", ".mp4" or ".m4v" => "video/mp4", ".webm" => "video/webm", ".webp" => "image/webp", ".woff2" => "font/woff2", ".ncx" => "application/x-dtbncx+xml", _ => "application/octet-stream",
    };

    /// <summary>Writes a book's fixed files for the pages and other files that are in its OEBPS folder.</summary>
    /// <param name="pages">In reading order, relative to OEBPS.</param>
    public static void WritePackage(string folder, string code, string title, IReadOnlyList<(string File, string Title)> pages)
    {
        var language = Language(code);
        var content = Path.Combine(folder, "OEBPS");
        Directory.CreateDirectory(Path.Combine(folder, "META-INF"));
        File.WriteAllBytes(Path.Combine(folder, "mimetype"), Encoding.ASCII.GetBytes(Mimetype));
        Save(new XElement(Container + "container", new XAttribute("version", "1.0"), new XElement(Container + "rootfiles",
            new XElement(Container + "rootfile", new XAttribute("full-path", "OEBPS/content.opf"), new XAttribute("media-type", "application/oebps-package+xml")))), Path.Combine(folder, "META-INF", "container.xml"));
        SavePage(Path.Combine(content, "nav.xhtml"), title, language, [], [
            new XElement(Html + "nav", new XAttribute(XNamespace.Xmlns + "epub", "http://www.idpf.org/2007/ops"), new XAttribute((XNamespace)"http://www.idpf.org/2007/ops" + "type", "toc"), new XAttribute("id", "toc"),
                new XElement(Html + "ol", pages.Select(p => new XElement(Html + "li", new XElement(Html + "a", new XAttribute("href", Link(p.File)), p.Title)))))]);
        WriteManifest(folder, "OEBPS/content.opf", title, language, [.. pages.Select(p => p.File)]);
    }

    private static void WriteManifest(string folder, string package, string title, string language, IReadOnlyList<string> pages)
    {
        XNamespace dc = "http://purl.org/dc/elements/1.1/";
        var content = Path.GetDirectoryName(Path.Combine(folder, package))!;
        var files = Directory.EnumerateFiles(content, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(content, f).Replace('\\', '/')).Where(f => !f.EndsWith(".opf", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal).ToArray();
        XElement Item(string file, int n)
        {
            var item = new XElement(Opf + "item", new XAttribute("id", $"item_{n:000}"), new XAttribute("href", Link(file)), new XAttribute("media-type", TypeOf(file)));
            var properties = file == "nav.xhtml" ? "nav" : TypeOf(file) is Xhtml or "text/html" && HasScript(Path.Combine(content, file), TypeOf(file)) ? "scripted" : "";
            if (properties != "") item.Add(new XAttribute("properties", properties));
            return item;
        }
        Save(new XElement(Opf + "package", new XAttribute("unique-identifier", "BookId"), new XAttribute("version", "3.0"),
            new XElement(Opf + "metadata", new XAttribute(XNamespace.Xmlns + "dc", dc.NamespaceName),
                new XElement(dc + "identifier", new XAttribute("id", "BookId"), "urn:uuid:" + Guid.NewGuid()), new XElement(dc + "title", title), new XElement(dc + "language", language),
                new XElement(Opf + "meta", new XAttribute("property", "dcterms:modified"), DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture))),
            new XElement(Opf + "manifest", files.Select(Item)),
            new XElement(Opf + "spine", pages.Select(p => new XElement(Opf + "itemref", new XAttribute("idref", $"item_{Array.IndexOf(files, p):000}"))))), Path.Combine(folder, package));
    }

    private static bool HasScript(string page, string type)
    {
        try { return LoadPage(page, type).Descendants().Any(e => e.Name.LocalName == "script"); }
        catch (Exception e) when (e is InvalidDataException or IOException) { return false; }
    }

    // ------------------------------------------------------------ pages from the editor

    /// <summary>Writes a book from the editor's pages: a first page with a menu, and a page for each.</summary>
    /// <param name="videos">Takes the videos, which then aren't in the book.</param>
    /// <param name="preview">The book is only read, so it needn't have copies of large files.</param>
    public static void FromText(ManualText text, ManualProject manual, string code, string folder, PictureCache pictures, CancellationToken cancel, MetaVideos? videos = null, bool preview = false)
    {
        // A page can have the same picture many times.
        var written = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var content = Path.Combine(folder, "OEBPS");
        Directory.CreateDirectory(Path.Combine(content, "css"));
        Directory.CreateDirectory(Path.Combine(content, "img"));
        File.WriteAllText(Path.Combine(content, "css", "manual.css"), Css(manual), Utf8);
        var language = Language(code);
        var pages = text.Categories.Where(c => c.Pages.Count > 0).SelectMany(c => c.Pages.Select(p => (Category: c, Page: p))).ToArray();
        if (pages.Length == 0) throw new InvalidDataException($"{code} has no pages.");
        string FileOf(int n) => $"page_{n + 1:000}.xhtml";
        var title = manual.Title == "" ? manual.Name : manual.Title;

        var menu = new List<XElement> { new(Html + "div", new XAttribute("class", "header"), new XElement(Html + "h1", title)) };
        var body = new XElement(Html + "div", new XAttribute("class", "content"));
        foreach (var category in pages.GroupBy(p => p.Category))
        {
            if (category.Key.Name != "") body.Add(new XElement(Html + "h2", Rich(category.Key.Name)));
            body.Add(new XElement(Html + "ul", new XAttribute("class", "menu"), category.Select(p => new XElement(Html + "li", new XElement(Html + "a", new XAttribute("href", FileOf(Array.IndexOf(pages, p))), Rich(PageTitle(p.Page)))))));
        }
        menu.Add(body);
        SavePage(Path.Combine(content, "index.xhtml"), title, language, ["css/manual.css"], menu);

        for (var n = 0; n < pages.Length; n++)
        {
            cancel.ThrowIfCancellationRequested();
            var lines = pages[n].Page.Lines;
            // A page that is only a picture fills the screen with it.
            var only = lines is [{ Kind: LineKind.Picture }];
            var parts = new List<XElement>();
            if (!only) parts.Add(new(Html + "div", new XAttribute("class", "header"), new XElement(Html + "p", Rich(pages[n].Category.Name)), new XElement(Html + "h1", Rich(PageTitle(pages[n].Page)))));
            var area = new XElement(Html + "div", new XAttribute("class", only ? "whole" : "content"), Body(lines, line =>
            {
                PictureCache.Made made;
                try { made = pictures.Web(ManualProject.Inside(manual.Folder, line.Text), only ? PageWidth : line.Width, only ? PageWidth : PageWidth - 64, cancel); }
                catch (Exception e) when (e is IOException or InvalidDataException) { throw new InvalidDataException($"“{pages[n].Page.Title}”: {line.Text}\n\n{e.Message}"); }
                cancel.ThrowIfCancellationRequested();
                var stem = $"{Path.GetFileNameWithoutExtension(line.Text)}_{made.Size.Width}";
                var name = stem + made.Extension;
                // Two can differ only in what they were before.
                for (var other = 2; written.TryGetValue(name, out var of) && !of.Equals(line.Text, StringComparison.OrdinalIgnoreCase); other++) name = $"{stem}_{other}{made.Extension}";
                if (written.TryAdd(name, line.Text)) made.Write(Path.Combine(content, "img", name), preview);
                return (Link("img/" + name), made.Size);
            }, line =>
            {
                try { return PutVideo(line, manual, content, pictures, videos, preview, cancel); }
                catch (Exception e) when (e is IOException or InvalidDataException) { throw new InvalidDataException($"“{pages[n].Page.Title}”: {line.Text}\n\n{e.Message}"); }
            }, ManualButtons.Plain(PageTitle(pages[n].Page))));
            parts.Add(area);
            if (lines.Any(l => l.Kind == LineKind.Link)) File.WriteAllText(Path.Combine(content, "img", "web.svg"), WebLink.Icon(OnAccent(manual)), Utf8);
            var bar = new XElement(Html + "div", new XAttribute("class", "bar"));
            if (n > 0) bar.Add(new XElement(Html + "a", new XAttribute("class", "prev"), new XAttribute("href", FileOf(n - 1)), "◀"));
            bar.Add(new XElement(Html + "a", new XAttribute("class", "home"), new XAttribute("href", "index.xhtml"), title));
            if (n < pages.Length - 1) bar.Add(new XElement(Html + "a", new XAttribute("class", "next"), new XAttribute("href", FileOf(n + 1)), "▶"));
            parts.Add(bar);
            var plays = lines.Any(l => l.Kind == LineKind.Video);
            if (plays)
            {
                Directory.CreateDirectory(Path.Combine(content, "js"));
                File.WriteAllText(Path.Combine(content, "js", "video.js"), Video.Player.ReplaceLineEndings("\n"), Utf8);
            }
            SavePage(Path.Combine(content, FileOf(n)), ManualButtons.Plain(PageTitle(pages[n].Page)), language, ["css/manual.css"], parts, plays ? "js/video.js" : null);
        }
        WritePackage(folder, code, title, [("index.xhtml", title), .. pages.Select((p, n) => (FileOf(n), ManualButtons.Plain(PageTitle(p.Page))))]);
    }

    /// <summary>Takes the videos of a book's pages out of it, and gives the pages their new addresses. A page's script isn't looked at.</summary>
    public static void TakeVideos(string folder, MetaVideos videos, string place)
    {
        var taken = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // The app's player before only knew one address.
        var several = Directory.EnumerateFiles(folder, "*.js", SearchOption.AllDirectories).Any(f => File.ReadAllText(f).Contains("getAttribute('data-video').split(' ')"));
        Directory.CreateDirectory(place);
        foreach (var page in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".xhtml" or ".html" or ".htm").ToArray())
        {
            var text = File.ReadAllText(page);
            var changed = VideoSource().Replace(text, m =>
            {
                var link = System.Net.WebUtility.HtmlDecode(m.Groups[2].Value).Trim();
                if (link == "" || Scheme().IsMatch(link) || link.StartsWith('/') || Path.GetExtension(link).ToLowerInvariant() is not (".mp4" or ".m4v")) return m.Value;
                var file = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(page)!, Uri.UnescapeDataString(link)));
                if (!file.StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(file)) return m.Value;
                if (!taken.TryGetValue(file, out var copy))
                {
                    // Videos can be large, so they're hashed as they're read.
                    using (var video = File.OpenRead(file)) taken[file] = copy = Path.Combine(place, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(video)) + ".mp4");
                    if (!File.Exists(copy)) File.Copy(file, copy);
                    videos.Call(copy, Path.GetFileName(file));
                }
                var places = videos.Add(copy);
                return m.Groups[1].Value + (several && m.Value.Contains("data-video", StringComparison.OrdinalIgnoreCase) ? string.Join(' ', places) : places[0]) + m.Groups[3].Value;
            });
            if (changed != text) File.WriteAllText(page, changed, Utf8);
        }
        foreach (var file in taken.Keys)
        {
            File.Delete(file);
            RemoveFile(folder, Path.GetRelativePath(folder, file).Replace('\\', '/'));
        }
    }

    private static string PageTitle(ManualEntry page) => page.Title == "" ? "Page" : page.Title;

    /// <summary>A video in the book: where it is, its picture if it has one, and how big it's shown.</summary>
    private static (string Link, string? Poster, Size Size) PutVideo(ManualLine line, ManualProject manual, string content, PictureCache pictures, MetaVideos? videos, bool preview, CancellationToken cancel)
    {
        const int Most = PageWidth - 64;
        var width = Math.Min(line.Width > 0 ? line.Width : 640, Most);
        if (ManualText.IsAddress(line.Text)) return (line.Text, null, new Size(width, width * 9 / 16));
        var file = ManualProject.Inside(manual.Folder, line.Text);
        if (!File.Exists(file)) throw new InvalidDataException("The video isn't there.");
        var name = line.Text.StartsWith(ManualProject.VideoFolder + "/", StringComparison.Ordinal) ? Path.GetFileName(file) : line.Text.Replace('/', '_');
        string link;
        if (videos is not null) link = string.Join(' ', videos.Add(file));
        else
        {
            Directory.CreateDirectory(Path.Combine(content, "video"));
            var place = Path.Combine(content, "video", name);
            if (!File.Exists(place)) PictureCache.Place(file, place, preview);
            link = Link("video/" + name);
        }
        // Without a picture of its own it's the first one.
        var made = pictures.Jpeg(File.Exists(ManualProject.PosterOf(file)) ? ManualProject.PosterOf(file) : file, width, Most, cancel);
        var poster = $"video_{Path.GetFileNameWithoutExtension(name)}_{made.Size.Width}{made.Extension}";
        if (!File.Exists(Path.Combine(content, "img", poster))) made.Write(Path.Combine(content, "img", poster));
        return (link, Link("img/" + poster), made.Size);
    }

    private static IEnumerable<XElement> Body(IReadOnlyList<ManualLine> lines, Func<ManualLine, (string Link, Size Size)> picture, Func<ManualLine, (string Link, string? Poster, Size Size)> video, string title)
    {
        for (var i = 0; i < lines.Count;)
        {
            var kind = lines[i].Kind;
            if (kind is LineKind.Text or LineKind.Bullet)
            {
                var same = lines.Skip(i).TakeWhile(l => l.Kind == kind).ToArray();
                i += same.Length;
                yield return kind == LineKind.Bullet
                    ? new XElement(Html + "ul", same.Select(l => new XElement(Html + "li", Rich(l.Text))))
                    : new XElement(Html + "p", same.SelectMany((l, n) => n == 0 ? Rich(l.Text) : Rich(l.Text).Prepend(new XElement(Html + "br"))));
                continue;
            }
            var line = lines[i++];
            if (kind == LineKind.Heading) yield return new XElement(Html + "h2", Rich(line.Text));
            else if (kind == LineKind.Video)
            {
                var (link, poster, size) = video(line);
                var box = new XElement(Html + "div", new XAttribute("class", "video"), new XAttribute("tabindex", "0"), new XAttribute("data-video", link), new XAttribute("style", $"width: {size.Width}px; height: {size.Height}px;"));
                if (line.Full) box.Add(new XAttribute("data-full", "true"));
                if (poster is not null) box.Add(new XElement(Html + "img", new XAttribute("src", poster), new XAttribute("width", size.Width), new XAttribute("height", size.Height), new XAttribute("alt", title)));
                box.Add(new XElement(Html + "span", new XAttribute("class", "play")));
                yield return new XElement(Html + "div", new XAttribute("class", "picture"), box);
            }
            else if (kind == LineKind.Link)
                yield return new XElement(Html + "div", new XAttribute("class", "link"),
                    new XElement(Html + "a", new XAttribute("href", line.Text), new XElement(Html + "img", new XAttribute("src", "img/web.svg"), new XAttribute("alt", "")), Rich(line.Label)));
            else if (kind == LineKind.Picture)
            {
                var (link, size) = picture(line);
                yield return new XElement(Html + "div", new XAttribute("class", "picture"),
                    new XElement(Html + "img", new XAttribute("src", link), new XAttribute("width", size.Width), new XAttribute("height", size.Height), new XAttribute("alt", title)));
            }
        }
    }

    /// <summary>Text with the buttons as pictures or small signs, which don't need the console's font.</summary>
    private static IEnumerable<object> Rich(string text)
    {
        var plain = new StringBuilder();
        foreach (var c in ManualButtons.ToGlyphs(text))
        {
            if (ManualButtons.Find(c) is not { } symbol)
            {
                plain.Append(c);
                continue;
            }
            // Also without text: before the first one it's what keeps the file's line breaks from coming between the buttons.
            yield return new XText(plain.ToString());
            plain.Clear();
            yield return symbol.Icon is { } icon ? Picture(symbol, icon) : new XElement(Html + "span", new XAttribute("class", "button"), symbol.Shown);
        }
        if (plain.Length > 0) yield return new XText(plain.ToString());
    }

    private static XElement Picture(ManualButtons.Symbol symbol, ButtonIcon icon) =>
        new(Svg + "svg", new XAttribute("class", "button"), new XAttribute(ButtonName, symbol.Name), new XAttribute("viewBox", $"{ButtonIcon.From} {ButtonIcon.From} {ButtonIcon.Size} {ButtonIcon.Size}"),
            new XElement(Svg + "g", new XAttribute("id", $"button{(int)symbol.Glyph:X4}"), icon.Shapes.Select(s => new XElement(Svg + "path", new XAttribute("d", s.Path), s.Color is { } color ? new XAttribute("fill", ManualProject.ToHtml(color)) : null))));

    /// <summary>A page has each picture once; the others use it.</summary>
    private static void Share(XElement page)
    {
        var first = new HashSet<string>();
        foreach (var picture in page.Descendants(Svg + "svg").Where(e => e.Attribute(ButtonName) is not null).ToArray())
        {
            var id = picture.Element(Svg + "g")!.Attribute("id")!.Value;
            if (!first.Add(id)) picture.ReplaceNodes(new XElement(Svg + "use", new XAttribute(XLink + "href", "#" + id)));
        }
        if (first.Count > 0) page.Add(new XAttribute(XNamespace.Xmlns + "xlink", XLink.NamespaceName));
    }

    private static string OnAccent(ManualProject manual) => manual.Accent.GetBrightness() > 0.65 ? "#222222" : "#FFFFFF";

    private static string Css(ManualProject manual)
    {
        string accent = ManualProject.ToHtml(manual.Accent), back = ManualProject.ToHtml(manual.Background), text = ManualProject.ToHtml(manual.TextColor);
        var onAccent = OnAccent(manual);
        return $$"""
            /* Pages are {{PageWidth}} px wide: the GamePad's screen. */
            html, body { margin: 0; padding: 0; background: {{back}}; }
            body { width: {{PageWidth}}px; min-height: {{PageHeight}}px; color: {{text}}; font-family: sans-serif; font-size: 24px; line-height: 1.45; }
            h1, h2, p, ul { margin: 0; padding: 0; }
            .header { padding: 14px 32px; background: {{accent}}; color: {{onAccent}}; }
            .header h1 { font-size: 34px; line-height: 1.2; }
            .header p { font-size: 18px; opacity: 0.8; }
            .content { padding: 20px 32px 28px; }
            .content h2 { margin: 18px 0 8px; color: {{accent}}; font-size: 28px; line-height: 1.25; }
            .content h2:first-child { margin-top: 0; }
            .content p { margin: 0 0 14px; }
            .content ul { margin: 0 0 14px; padding-left: 32px; }
            .content ul.menu { padding: 0; list-style: none; }
            .menu li a { display: block; margin-bottom: 10px; padding: 12px 20px; border: 2px solid {{accent}}; border-radius: 10px; color: {{text}}; text-decoration: none; }
            .picture { margin: 0 0 14px; text-align: center; }
            .picture img { max-width: 100%; }
            .link { margin: 0 0 14px; text-align: center; }
            .link a { display: inline-block; max-width: 100%; padding: 12px 28px; border-radius: 12px; background: {{accent}}; color: {{onAccent}}; text-decoration: none; word-wrap: break-word; -webkit-box-sizing: border-box; box-sizing: border-box; }
            .link a:active { opacity: 0.7; }
            .link img { width: 30px; height: 30px; margin-right: 14px; vertical-align: -6px; }
            .video { position: relative; display: inline-block; max-width: 100%; background: #000000; overflow: hidden; vertical-align: top; }
            .video img, .video video { position: absolute; left: 0; top: 0; width: 100%; height: 100%; }
            .video .play { position: absolute; left: 50%; top: 50%; width: 84px; height: 84px; margin: -45px 0 0 -45px; border: 3px solid #FFFFFF; border-radius: 45px; background: rgba(0, 0, 0, 0.55); }
            .video .play:before { content: ""; position: absolute; left: 30px; top: 20px; border: solid transparent; border-width: 22px 0 22px 34px; border-left-color: #FFFFFF; }
            .video.playing .play, .video.playing img { display: none; }
            .video.failed .play:before { content: "✕"; left: 0; top: 0; width: 84px; border: 0; color: #FFFFFF; font-size: 48px; line-height: 84px; text-align: center; }
            .video .controls { position: absolute; left: 0; right: 0; bottom: 0; height: 48px; background: rgba(0, 0, 0, 0.6); }
            .controls .sign { position: absolute; left: 22px; top: 12px; width: 0; height: 24px; border: solid transparent; border-width: 12px 0 12px 20px; border-left-color: #FFFFFF; -webkit-box-sizing: border-box; box-sizing: border-box; }
            .controls .sign.pause { width: 20px; border: solid #FFFFFF; border-width: 0 7px; }
            .controls .line { position: absolute; left: 66px; right: 24px; top: 20px; height: 8px; border-radius: 4px; background: rgba(255, 255, 255, 0.35); overflow: hidden; }
            .controls .done { width: 0; height: 8px; background: #FFFFFF; }
            .controls .full { position: absolute; right: 18px; top: 10px; width: 28px; height: 28px; border: 3px solid #FFFFFF; border-radius: 3px; -webkit-box-sizing: border-box; box-sizing: border-box; }
            .controls .full:before { content: ""; position: absolute; left: 4px; top: 4px; width: 14px; height: 14px; background: #FFFFFF; }
            .video.whole-screen { position: fixed; left: 0; top: 0; width: 100% !important; height: 100% !important; max-width: none; z-index: 100; }
            .video.whole-screen .controls .full:before { left: 7px; top: 7px; width: 8px; height: 8px; }
            .whole { background: #000000; min-height: {{PageHeight - BarHeight}}px; }
            .whole .picture { margin: 0; font-size: 0; }
            svg.button { width: 1.3em; height: 1.3em; margin: 0 1px; vertical-align: -0.3em; fill: currentColor; }
            span.button { display: inline-block; min-width: 24px; padding: 0 7px; border: 2px solid currentColor; border-radius: 18px; font-size: 18px; font-weight: bold; line-height: 24px; text-align: center; vertical-align: 2px; }
            .bar { position: relative; height: {{BarHeight}}px; background: {{accent}}; text-align: center; overflow: hidden; }
            .bar a { color: {{onAccent}}; font-size: 22px; line-height: {{BarHeight}}px; text-decoration: none; }
            .bar .prev, .bar .next { position: absolute; top: 0; width: 120px; height: {{BarHeight}}px; background: rgba(0, 0, 0, 0.18); }
            .bar .prev { left: 0; }
            .bar .next { right: 0; }
            .bar .home { display: block; margin: 0 130px; height: {{BarHeight}}px; overflow: hidden; white-space: nowrap; text-overflow: ellipsis; }

            """.ReplaceLineEndings("\n");
    }

    // ------------------------------------------------------------ checking

    /// <summary>What would break a book on the console. The viewer shows a page that isn't XML as an empty one.</summary>
    public static List<(bool Error, string Text)> Check(string folder)
    {
        var found = new List<(bool, string)>();
        void Error(string text) => found.Add((true, text));
        void Warn(string text) => found.Add((false, text));
        try
        {
            if (!File.Exists(Path.Combine(folder, "mimetype")) || File.ReadAllText(Path.Combine(folder, "mimetype")) != Mimetype) Error($"mimetype must be exactly “{Mimetype}”");
            var package = PackageFile(folder);
            var file = ManualProject.Inside(folder, package);
            if (!File.Exists(file)) { Error($"{package} is missing"); return found; }
            var root = Load(file).Root!;
            var content = Path.GetDirectoryName(file)!;
            var items = new Dictionary<string, XElement>(StringComparer.Ordinal);
            foreach (var item in root.Descendants(Opf + "item"))
                if (!items.TryAdd(item.Attribute("id")?.Value ?? "", item)) Error($"{package} lists two files with the id “{item.Attribute("id")?.Value}”");
            var listed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in items.Values)
            {
                var href = Uri.UnescapeDataString(item.Attribute("href")?.Value ?? "");
                string path;
                try { path = ManualProject.Inside(folder, Path.GetRelativePath(folder, Path.GetFullPath(Path.Combine(content, href)))); }
                catch (InvalidDataException) { Error($"{href} is listed in {package}, but is outside the book"); continue; }
                listed.Add(path);
                if (!Exists(path)) { Error($"{href} is listed in {package}, but isn't there"); continue; }
                var type = item.Attribute("media-type")?.Value;
                if (type is not (Xhtml or "text/html")) continue;
                XDocument page;
                try { page = LoadPage(path, type); }
                catch (InvalidDataException e) { Error(e.Message); continue; }
                if (page.Descendants().Any(e => e.Name.LocalName == "script") && item.Attribute("properties")?.Value.Contains("scripted", StringComparison.Ordinal) != true) Warn($"{href} has a script, but {package} doesn't say properties=\"scripted\"");
                if (page.Descendants().Any(e => e.Name.LocalName is "video" or "audio" && !e.HasAttributes)) Warn($"{href} has a video or audio element without any attribute, at which the console's browser crashes: give it a class");
                foreach (var link in Links(page).Distinct())
                {
                    var target = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, link));
                    if (!Exists(target)) Error($"{href} needs {link}, which isn't there");
                }
            }
            foreach (var other in Directory.EnumerateFiles(content, "*", SearchOption.AllDirectories).Where(f => f != file && !listed.Contains(f))) Warn($"{Path.GetRelativePath(folder, other).Replace('\\', '/')} isn't listed in {package}");
            var spine = root.Descendants(Opf + "itemref").ToArray();
            if (spine.Length == 0) Error("The manual has no pages");
            foreach (var entry in spine.Where(s => !items.ContainsKey(s.Attribute("idref")?.Value ?? ""))) Error($"{package} has an unknown page: {entry.Attribute("idref")?.Value}");
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException) { Error(e.Message); }
        return found;
    }

    /// <summary>Whether a file is there under exactly this name: the console cares about case.</summary>
    private static bool Exists(string path) => File.Exists(path) && Directory.EnumerateFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path)).Any(f => Path.GetFileName(f) == Path.GetFileName(path));

    /// <summary>The links of a page to other files of the book.</summary>
    public static IEnumerable<string> Links(XDocument page) => page.Descendants().Attributes().Where(a => a.Name.LocalName is "src" or "href" or "poster" or "data-video").Select(a => a.Value.Trim())
        .Where(v => v != "" && v[0] != '#' && !v.StartsWith("//", StringComparison.Ordinal) && !Scheme().IsMatch(v)).Select(v => Uri.UnescapeDataString(v.Split('#')[0].Split('?')[0])).Where(v => v != "");

    /// <summary>Takes a file out of the package.</summary>
    public static void RemoveFile(string folder, string relative)
    {
        var file = ManualProject.Inside(folder, PackageFile(folder));
        var document = Load(file);
        var content = Path.GetDirectoryName(file)!;
        var gone = ManualProject.Inside(folder, relative);
        foreach (var item in document.Descendants(Opf + "item").Where(i => Path.GetFullPath(Path.Combine(content, Uri.UnescapeDataString(i.Attribute("href")?.Value ?? ""))).Equals(gone, StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            if (item.Attribute("id")?.Value is { } id) document.Descendants(Opf + "itemref").Where(r => r.Attribute("idref")?.Value == id).Remove();
            item.Remove();
        }
        Save(document.Root!, file);
    }

    /// <summary>Puts a changed list of files into the package, when the user added some.</summary>
    public static void AddMissing(string folder)
    {
        var package = PackageFile(folder);
        var file = ManualProject.Inside(folder, package);
        var document = Load(file);
        var manifest = document.Descendants(Opf + "manifest").FirstOrDefault() ?? throw new InvalidDataException($"{package} has no manifest.");
        var spine = document.Descendants(Opf + "spine").FirstOrDefault() ?? throw new InvalidDataException($"{package} has no spine.");
        var content = Path.GetDirectoryName(file)!;
        var known = manifest.Elements(Opf + "item").Select(i => Uri.UnescapeDataString(i.Attribute("href")?.Value ?? "")).ToHashSet(StringComparer.Ordinal);
        var ids = manifest.Elements(Opf + "item").Select(i => i.Attribute("id")?.Value).ToHashSet();
        var n = 1;
        foreach (var other in Directory.EnumerateFiles(content, "*", SearchOption.AllDirectories).Where(f => f != file).Select(f => Path.GetRelativePath(content, f).Replace('\\', '/')).Where(f => !known.Contains(f)).Order(StringComparer.Ordinal))
        {
            while (!ids.Add($"added_{n:000}")) n++;
            var item = new XElement(Opf + "item", new XAttribute("id", $"added_{n:000}"), new XAttribute("href", Link(other)), new XAttribute("media-type", TypeOf(other)));
            manifest.Add(item);
            if (TypeOf(other) is Xhtml or "text/html") spine.Add(new XElement(Opf + "itemref", new XAttribute("idref", $"added_{n:000}")));
        }
        // A page with a script must say so.
        foreach (var item in manifest.Elements(Opf + "item").Where(i => i.Attribute("media-type")?.Value is Xhtml or "text/html"))
        {
            var properties = (item.Attribute("properties")?.Value ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (properties.Contains("scripted") || !HasScript(Path.Combine(content, Uri.UnescapeDataString(item.Attribute("href")?.Value ?? "")), item.Attribute("media-type")!.Value)) continue;
            properties.Add("scripted");
            item.SetAttributeValue("properties", string.Join(' ', properties));
        }
        Save(document.Root!, file);
    }

    // ------------------------------------------------------------ XML

    /// <exception cref="InvalidDataException">It isn't XML; the message names the file and line.</exception>
    public static XDocument Load(string file)
    {
        try { return Parse(File.ReadAllText(file)); }
        catch (XmlException e) { throw new InvalidDataException($"{Path.GetFileName(file)} isn't well-formed: {e.Message}"); }
    }

    /// <exception cref="XmlException">It isn't XML.</exception>
    public static XDocument Parse(string text)
    {
        // Nothing is ever loaded from elsewhere. HTML's names for characters aren't XML's, but a browser knows them in XHTML.
        var named = Entity().Replace(text, m => m.Groups[1].Value is "amp" or "lt" or "gt" or "quot" or "apos" ? m.Value : WebUtility.HtmlDecode(m.Value) is var c && c != m.Value ? c : m.Value);
        using var reader = XmlReader.Create(new StringReader(named.TrimStart('﻿')), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    public static void SavePage(string file, string title, string language, IEnumerable<string> styles, IEnumerable<XElement> body, string? script = null) =>
        Save(Page(title, language, styles, body, script), file, page: true);

    private static XElement Page(string title, string language, IEnumerable<string> styles, IEnumerable<XElement> body, string? script)
    {
        var page = new XElement(Html + "html", new XAttribute(XNamespace.Xml + "lang", language), new XAttribute("lang", language),
            new XElement(Html + "head", new XElement(Html + "meta", new XAttribute("charset", "utf-8")), new XElement(Html + "title", title),
                styles.Select(s => new XElement(Html + "link", new XAttribute("rel", "stylesheet"), new XAttribute("href", s))),
                script is null ? null : new XElement(Html + "script", new XAttribute("type", "text/javascript"), new XAttribute("src", script))),
            new XElement(Html + "body", body));
        Share(page);
        return page;
    }

    public static void Save(XElement root, string file, bool page = false, bool indent = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var text = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        if (page) text.Append("<!DOCTYPE html>\n");
        // Elements that browsers must not see as <div /> keep their end tag.
        foreach (var element in root.DescendantsAndSelf().Where(e => e.Name.Namespace == Html && e.IsEmpty && !Void.Contains(e.Name.LocalName))) element.Add("");
        using (var writer = XmlWriter.Create(text, new XmlWriterSettings { OmitXmlDeclaration = true, Indent = indent, NewLineChars = "\n", NewLineHandling = NewLineHandling.None, CheckCharacters = true })) root.WriteTo(writer);
        SafeFile.Write(file, Utf8.GetBytes(text.Append('\n').ToString()));
    }

    public static readonly HashSet<string> Void = ["area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr"];

    public static string Language(string code) => code switch
    {
        // As in Nintendo's manuals.
        "USA_en" => "en-US", "USA_fr" => "fr-CA", "USA_es" => "es-US", "USA_pt" => "pt-BR", _ => code[4..] switch
        {
            "en" => "en-GB", "sc" => "zh-Hans", "tc" => "zh-Hant", "ko" => "ko-KR", "ja" => "ja-JP", var l => $"{l}-{l.ToUpperInvariant()}",
        },
    };

    public static string Link(string file) => string.Join('/', file.Split('/').Select(Uri.EscapeDataString));

    [GeneratedRegex("""((?:<(?:video|source)\b[^>]*?\ssrc|<\w+\b[^>]*?\sdata-video)\s*=\s*["'])([^"']*)(["'])""", RegexOptions.IgnoreCase)]
    private static partial Regex VideoSource();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.-]*:")]
    public static partial Regex Scheme();

    [GeneratedRegex("&([A-Za-z][A-Za-z0-9]*);")]
    private static partial Regex Entity();
}
