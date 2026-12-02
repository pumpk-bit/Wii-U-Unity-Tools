using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace WiiUUnityTools;

/// <summary>Reads HTML as browsers do, also when tags are missing, and gives it as XML.</summary>
internal static partial class HtmlReader
{
    private const int MostDepth = 300;
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg", MathMl = "http://www.w3.org/1998/Math/MathML", XLink = "http://www.w3.org/1999/xlink";
    private static readonly HashSet<string> InHead = ["title", "meta", "link", "base", "style", "script"];
    private static readonly HashSet<string> EndsParagraph = ["address", "article", "aside", "blockquote", "center", "details", "dialog", "dd", "div", "dl", "dt", "fieldset", "figcaption", "figure", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6", "header", "hr", "li", "main", "menu", "nav", "ol", "p", "pre", "section", "table", "ul"];
    // What an element ends when it begins, and where that stops.
    private static readonly Dictionary<string, (string[] Ends, string[] Within)> Implied = new()
    {
        ["li"] = (["li"], ["ul", "ol", "menu"]), ["dt"] = (["dt", "dd"], ["dl"]), ["dd"] = (["dt", "dd"], ["dl"]), ["option"] = (["option"], ["select"]),
        ["td"] = (["td", "th"], ["tr", "table"]), ["th"] = (["td", "th"], ["tr", "table"]), ["tr"] = (["tr", "td", "th"], ["table"]),
        ["tbody"] = (["thead", "tbody", "tfoot"], ["table"]), ["thead"] = (["thead", "tbody", "tfoot"], ["table"]), ["tfoot"] = (["thead", "tbody", "tfoot"], ["table"]),
    };

    /// <summary>The text of a file, in the encoding it says it has.</summary>
    public static string ReadText(string file)
    {
        if (new FileInfo(file).Length > 20 << 20) throw new InvalidDataException($"{Path.GetFileName(file)} has {Ui.ShowSize(new FileInfo(file).Length)}, which is too much for a page.");
        var data = File.ReadAllBytes(file);
        if (data is [0xEF, 0xBB, 0xBF, ..]) return Encoding.UTF8.GetString(data, 3, data.Length - 3);
        if (data is [0xFF, 0xFE, ..]) return Encoding.Unicode.GetString(data, 2, data.Length - 2);
        if (data is [0xFE, 0xFF, ..]) return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var start = Encoding.ASCII.GetString(data, 0, Math.Min(data.Length, 2048));
        if (Charset().Match(start) is { Success: true } charset)
        {
            try { return Encoding.GetEncoding(charset.Groups[1].Value).GetString(data); }
            catch (ArgumentException) { }
        }
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(data); }
        catch (DecoderFallbackException) { return Encoding.GetEncoding(1252).GetString(data); }
    }

    /// <summary>An html element with a head and a body.</summary>
    public static XElement Parse(string html)
    {
        XElement root = new(Epub.Html + "html"), head = new(Epub.Html + "head"), body = new(Epub.Html + "body");
        root.Add(head, body);
        var open = new List<XElement> { body };
        var inBody = false;
        var at = 0;

        void Text(string text, bool decode = true)
        {
            if (text == "") return;
            text = Clean(decode ? WebUtility.HtmlDecode(text) : text);
            if (!inBody && string.IsNullOrWhiteSpace(text)) return;
            inBody = true;
            open[^1].Add(new XText(text));
        }
        void Close(int index) => open.RemoveRange(index, open.Count - index);

        while (at < html.Length)
        {
            var tag = html.IndexOf('<', at);
            if (tag < 0) { Text(html[at..]); break; }
            if (tag > at) Text(html[at..tag]);
            if (string.CompareOrdinal(html, tag, "<!--", 0, 4) == 0)
            {
                var end = html.IndexOf("-->", tag + 4, StringComparison.Ordinal);
                at = end < 0 ? html.Length : end + 3;
                continue;
            }
            if (tag + 1 < html.Length && html[tag + 1] is '!' or '?')
            {
                var cdata = string.CompareOrdinal(html, tag, "<![CDATA[", 0, 9) == 0;
                var end = html.IndexOf(cdata ? "]]>" : ">", tag + 1, StringComparison.Ordinal);
                if (cdata) Text(html[(tag + 9)..(end < 0 ? html.Length : end)], decode: false);
                at = end < 0 ? html.Length : end + (cdata ? 3 : 1);
                continue;
            }
            var match = Tag().Match(html, tag);
            if (!match.Success || match.Index != tag)
            {
                Text("<", decode: false);
                at = tag + 1;
                continue;
            }
            at = tag + match.Length;
            var written = match.Groups["name"].Value;
            var name = written.ToLowerInvariant();

            if (match.Groups["end"].Success)
            {
                if (name is "html" or "body" or "head") continue;
                var found = open.FindLastIndex(e => e.Name.LocalName.Equals(written, StringComparison.OrdinalIgnoreCase));
                // A table's cells aren't ended from inside it.
                if (found > 0 && (name is "table" || open.FindLastIndex(e => e.Name.LocalName == "table") <= found)) Close(found);
                continue;
            }
            if (name is "html" or "body" or "head")
            {
                Attributes(name == "html" ? root : name == "body" ? body : head, match, foreign: false);
                inBody |= name == "body";
                continue;
            }

            var outer = open[^1].Name.Namespace;
            var space = name == "svg" ? Svg : name == "math" ? MathMl : outer != Epub.Html && open[^1].Name.LocalName is not ("foreignObject" or "desc" or "annotation-xml") ? outer : Epub.Html;
            var foreign = space != Epub.Html;
            if (!foreign)
            {
                if (EndsParagraph.Contains(name))
                {
                    var paragraph = open.FindLastIndex(e => e.Name.LocalName == "p");
                    if (paragraph > 0 && !open.Skip(paragraph).Any(e => e.Name.LocalName is "table" or "button" or "object" or "td" or "th")) Close(paragraph);
                }
                if (Implied.TryGetValue(name, out var rule))
                {
                    var stop = open.FindLastIndex(e => rule.Within.Contains(e.Name.LocalName));
                    var ended = open.FindIndex(Math.Max(1, stop + 1), Math.Max(0, open.Count - Math.Max(1, stop + 1)), e => rule.Ends.Contains(e.Name.LocalName));
                    if (ended > 0) Close(ended);
                }
            }

            var element = new XElement(space + (foreign ? Plain(written) : Plain(name)));
            Attributes(element, match, foreign);
            var toHead = !inBody && !foreign && InHead.Contains(name);
            if (!toHead) inBody = true;
            (toHead ? head : open[^1]).Add(element);
            var closed = foreign ? match.Groups["self"].Success : Epub.Void.Contains(name);
            if (closed) continue;
            if (!foreign && name is "script" or "style" or "title" or "textarea" or "xmp" or "noembed" or "noframes")
            {
                // Searched from here, without copying the rest of a large page for each element.
                var end = new Regex($@"</{name}\s*/?>", RegexOptions.IgnoreCase).Match(html, at);
                var text = end.Success ? html[at..end.Index] : html[at..];
                at = end.Success ? end.Index + end.Length : html.Length;
                if (text != "") element.Add(new XText(Clean(name is "title" or "textarea" ? WebUtility.HtmlDecode(text) : text)));
                continue;
            }
            if (open.Count < MostDepth) open.Add(element);
        }
        return root;
    }

    private static void Attributes(XElement element, Match tag, bool foreign)
    {
        foreach (Match attribute in Attribute().Matches(tag.Groups["attributes"].Value))
        {
            var written = attribute.Groups["name"].Value;
            var name = foreign ? written : written.ToLowerInvariant();
            if (name.StartsWith("xmlns", StringComparison.OrdinalIgnoreCase)) continue;
            XName known;
            if (name.Contains(':'))
            {
                var (prefix, local) = (name[..name.IndexOf(':')], name[(name.IndexOf(':') + 1)..]);
                if (!IsName(local)) continue;
                if (prefix == "xlink") known = XLink + local;
                else if (prefix == "xml" && local is "lang" or "space") known = XNamespace.Xml + local;
                else if (prefix == "epub") known = (XNamespace)"http://www.idpf.org/2007/ops" + local;
                else continue;
            }
            else if (IsName(name)) known = name;
            else continue;
            var value = attribute.Groups["double"].Success ? attribute.Groups["double"].Value : attribute.Groups["single"].Success ? attribute.Groups["single"].Value : attribute.Groups["bare"].Success ? attribute.Groups["bare"].Value : name;
            if (element.Attribute(known) is null) element.Add(new XAttribute(known, Clean(WebUtility.HtmlDecode(value))));
        }
    }

    private static string Plain(string name) => IsName(name) ? name : name.Contains(':') && IsName(name[(name.LastIndexOf(':') + 1)..]) ? name[(name.LastIndexOf(':') + 1)..] : "span";

    private static bool IsName(string name)
    {
        try { XmlConvert.VerifyNCName(name); return true; }
        catch (Exception e) when (e is XmlException or ArgumentException) { return false; }
    }

    /// <summary>Without the characters XML doesn't allow.</summary>
    private static string Clean(string text)
    {
        StringBuilder? clean = null;
        for (var i = 0; i < text.Length; i++)
        {
            var pair = i + 1 < text.Length && XmlConvert.IsXmlSurrogatePair(text[i + 1], text[i]);
            if (pair || XmlConvert.IsXmlChar(text[i])) clean?.Append(text, i, pair ? 2 : 1);
            else clean ??= new StringBuilder(text[..i]);
            if (pair) i++;
        }
        return (clean?.ToString() ?? text).ReplaceLineEndings("\n");
    }

    [GeneratedRegex("""\G<(?<end>/)?(?<name>[A-Za-z][^\s/>]*)(?<attributes>(?:[^>"']|"[^"]*"|'[^']*')*?)(?<self>/)?>""")]
    private static partial Regex Tag();

    [GeneratedRegex("""(?<name>[^\s"'<>/=]+)(?:\s*=\s*(?:"(?<double>[^"]*)"|'(?<single>[^']*)'|(?<bare>[^\s"'=<>`]+)))?""")]
    private static partial Regex Attribute();

    [GeneratedRegex("""(?:charset|encoding)\s*=\s*["']?\s*([A-Za-z0-9_.:-]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex Charset();
}

/// <summary>Takes web pages from a PC into a manual. Only files in the first page's folder are used.</summary>
internal sealed partial class HtmlImport
{
    private const int MostPages = 300;
    private static readonly string[] PageTypes = [".html", ".htm", ".xhtml"];
    private const string ScriptNote = "The pages have scripts. The console's browser is old, so check that they work there.";

    private readonly string first;
    private readonly string root;
    private readonly List<(string File, XElement Html)> pages = [];
    private readonly HashSet<string> notes;

    /// <param name="notes">What the user should know; filled on the way.</param>
    private HtmlImport(string file, HashSet<string> notes)
    {
        first = Path.GetFullPath(file);
        root = Path.GetDirectoryName(first)!;
        this.notes = notes;
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { first };
        for (var queue = new Queue<string>([first]); queue.TryDequeue(out var next);)
        {
            var html = ReadPage(next);
            pages.Add((next, html));
            var links = html.Descendants().Where(e => e.Name.LocalName is "a" or "area" or "iframe" or "frame").Select(e => (e.Attribute("href") ?? e.Attribute("src"))?.Value).OfType<string>().Select(l => Local(next, l));
            // Scripts can open pages too.
            foreach (var target in links.Concat(Scripts(next, html)).OfType<string>())
                if (PageTypes.Contains(Path.GetExtension(target).ToLowerInvariant()) && File.Exists(target) && found.Count < MostPages && found.Add(target)) queue.Enqueue(target);
        }
        if (found.Count >= MostPages) notes.Add($"Only the first {MostPages} pages were taken.");
    }

    private static XElement ReadPage(string file)
    {
        var text = HtmlReader.ReadText(file);
        // What is XHTML already stays as it is.
        if (text.Contains("http://www.w3.org/1999/xhtml", StringComparison.Ordinal))
        {
            try { if (Epub.Parse(text).Root is { } parsed && parsed.Name == Epub.Html + "html" && parsed.Element(Epub.Html + "body") is not null && parsed.Element(Epub.Html + "head") is not null) return parsed; }
            catch (XmlException) { }
        }
        return HtmlReader.Parse(text);
    }

    /// <summary>The files that the scripts of a page name, and that are there.</summary>
    private List<string> Scripts(string page, XElement html)
    {
        var texts = html.Descendants().Where(e => e.Name.LocalName == "script").Select(e => e.Value).Concat(html.DescendantsAndSelf().Attributes().Where(a => a.Name.LocalName.StartsWith("on", StringComparison.OrdinalIgnoreCase) || a.Name.LocalName.StartsWith("data-", StringComparison.OrdinalIgnoreCase)).Select(a => $"'{a.Value}' {a.Value}")).Select(t => (Text: t, From: page)).ToList();
        foreach (var source in html.Descendants().Where(e => e.Name.LocalName == "script").Select(e => e.Attribute("src")?.Value).OfType<string>())
            if (Local(page, source, quiet: true) is { } script && File.Exists(script) && new FileInfo(script).Length < 4 << 20) texts.Add((HtmlReader.ReadText(script), page));
        var files = new List<string>();
        foreach (var (text, from) in texts)
            foreach (Match named in Named().Matches(text))
                if (Local(from, named.Groups[2].Value, quiet: true) is { } file && !files.Contains(file, StringComparer.OrdinalIgnoreCase) && File.Exists(file)) files.Add(file);
        return files;
    }

    /// <summary>The file a link means, when it's one in the folder; null for the web and for other folders.</summary>
    private string? Local(string from, string link, bool quiet = false)
    {
        link = link.Trim();
        if (link == "" || link[0] == '#' || link.StartsWith("//", StringComparison.Ordinal) || Epub.Scheme().IsMatch(link)) return null;
        var path = link.Split('#')[0].Split('?')[0];
        if (path == "") return null;
        try
        {
            path = Uri.UnescapeDataString(path);
            var full = path[0] is '/' or '\\' ? Path.GetFullPath(root + '\\' + path.TrimStart('/', '\\')) : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(from)!, path));
            if (full.StartsWith(root + '\\', StringComparison.OrdinalIgnoreCase)) return full;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        if (!quiet) notes.Add($"Left out, because it isn't in the page's folder: {link}");
        return null;
    }

    private static string TitleOf(XElement html, string file)
    {
        var title = ManualText.OneLine(html.Descendants(Epub.Html + "title").FirstOrDefault()?.Value ?? "");
        return title == "" ? Path.GetFileNameWithoutExtension(file) : title;
    }

    // ------------------------------------------------------------ a manual of pictures

    [GeneratedRegex("""pages\[\d+\]\s*=\s*\[\s*"([^"]+)"\s*,\s*"([^"]*)" """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex PictureList();

    [GeneratedRegex("""imageRoot\s*=\s*"([^"]+)" """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex PictureRoot();

    /// <summary>The offline manuals of newer games: index.html has a list of pictures, which a script shows.</summary>
    private static ManualText? Pictures(string file, ManualProject manual, HashSet<string> notes)
    {
        var html = HtmlReader.ReadText(file);
        var list = PictureList().Matches(html);
        if (list.Count == 0) return null;
        var folder = Path.GetDirectoryName(Path.GetFullPath(file))!;
        var parameters = Path.Combine(folder, "rsc", "parameter.js");
        var place = PictureRoot().Match(html);
        if (!place.Success && File.Exists(parameters)) place = PictureRoot().Match(HtmlReader.ReadText(parameters));
        // Pictures from the internet or another folder aren't taken: then it's read as a normal page.
        if (Within(folder, place.Success ? place.Groups[1].Value : "img") is not { } pictures) return null;

        var text = new ManualText();
        foreach (Match match in list)
        {
            var name = ManualText.OneLine(WebUtility.HtmlDecode(match.Groups[2].Value));
            if (Within(pictures, match.Groups[1].Value) is not { } picture || !File.Exists(picture))
            {
                notes.Add($"Missing: {match.Groups[1].Value}");
                continue;
            }
            if (text.Categories.Count == 0 || text.Categories[^1].Name != name) text.Categories.Add(new() { Name = name });
            text.Categories[^1].Pages.Add(new() { Title = name, Body = $"[img: {manual.AddPicture(picture)}]" });
        }
        foreach (var category in text.Categories.Where(c => c.Pages.Count > 1))
            for (var i = 0; i < category.Pages.Count; i++) category.Pages[i].Title += $" ({i + 1})";
        return text.Pages.Any() ? text : null;
    }

    private static string? Within(string folder, string relative)
    {
        try { return ManualProject.Inside(folder, relative); }
        catch (InvalidDataException) { return null; }
    }

    // ------------------------------------------------------------ as pages for the editor

    /// <summary>The texts and pictures of a page, and of the ones it links to.</summary>
    public static ManualText ToText(string file, ManualProject manual, HashSet<string> notes)
    {
        if (Pictures(file, manual, notes) is { } pictures) return pictures;
        var import = new HtmlImport(file, notes);
        var text = new ManualText();
        foreach (var (page, html) in import.pages) text.Categories.Add(import.Category(page, html, manual));
        text.Categories.RemoveAll(c => c.Pages.Count == 0);
        // A site of small pages is one category.
        if (text.Categories.Count > 1 && text.Categories.All(c => c.Pages.Count == 1))
        {
            var all = new ManualCategory { Name = text.Categories[0].Name };
            foreach (var category in text.Categories) all.Pages.Add(category.Pages[0]);
            text.Categories.Clear();
            text.Categories.Add(all);
        }
        if (!text.Pages.Any()) throw new InvalidDataException("There is no text and no picture in this page. If a script makes its content, save the page from a browser first.");
        return text;
    }

    private ManualCategory Category(string file, XElement html, ManualProject manual)
    {
        var body = html.Element(Epub.Html + "body") ?? html;
        int Count(string heading) => body.Descendants(Epub.Html + heading).Count();
        var split = Count("h1") > 1 ? "h1" : Count("h2") > 1 ? "h2" : "";
        var category = new ManualCategory { Name = split == "h2" && Count("h1") == 1 && Plain(body.Descendants(Epub.Html + "h1").First()) is { Length: > 0 } name ? name : TitleOf(html, file) };
        var page = new ManualEntry { Title = split == "" && Count("h1") == 1 ? Plain(body.Descendants(Epub.Html + "h1").First()) : category.Name };
        var text = new StringBuilder();
        var line = new StringBuilder();
        var mark = "";

        void Flush(bool gap = false)
        {
            var value = ManualText.OneLine(line.ToString());
            line.Clear();
            if (value != "")
            {
                text.Append(mark).Append(value).Append('\n');
                mark = "";
            }
            if (gap && text.Length > 0 && !text.ToString().EndsWith("\n\n", StringComparison.Ordinal)) text.Append('\n');
        }
        void EndPage()
        {
            Flush();
            page.Body = text.ToString().Trim('\n');
            text.Clear();
            if (page.Body != "") category.Pages.Add(page);
        }
        void Heading(XElement element)
        {
            Flush(gap: true);
            mark = "## ";
            Walk(element);
            Flush();
            mark = "";
        }
        void Walk(XElement element)
        {
            foreach (var node in element.Nodes())
            {
                if (node is XText value) line.Append(value.Value);
                if (node is not XElement e || e.Attribute("hidden") is not null || Hidden().IsMatch(e.Attribute("style")?.Value ?? "")) continue;
                var name = e.Name.LocalName;
                switch (name)
                {
                    case "svg" when e.Attribute(Epub.ButtonName) is { } button:
                        line.Append($"{{{button.Value}}}");
                        break;
                    case "script" or "style" or "noscript" or "template" or "svg" or "math" or "nav" or "select" or "textarea" or "input" or "iframe" or "object" or "canvas" or "audio":
                        break;
                    case "video":
                        if (VideoOf(file, e, manual) is { } film)
                        {
                            Flush();
                            text.Append(film).Append('\n');
                        }
                        break;
                    case "h1" when split == "" || split == "h2":
                        Flush(gap: true);      // it's the page's or the category's name
                        if (Plain(e) != page.Title && Plain(e) != category.Name) Heading(e);
                        break;
                    case "h1" or "h2" when name == split:
                        EndPage();
                        page = new() { Title = Plain(e) };
                        break;
                    case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                        Heading(e);
                        break;
                    case "br":
                        Flush();
                        break;
                    case "hr":
                        Flush(gap: true);
                        break;
                    case "li" or "dd":
                        Flush();
                        mark = "- ";
                        Walk(e);
                        Flush();
                        mark = "";
                        break;
                    case "tr":
                        Flush();
                        var cells = e.Elements().Where(c => c.Name.LocalName is "td" or "th").ToArray();
                        // A picture in a cell is on its own line.
                        if (cells.Any(c => c.Descendants(Epub.Html + "img").Any())) foreach (var cell in cells) { Walk(cell); Flush(); }
                        else line.Append(string.Join(cells.Length == 2 ? ": " : "  ", cells.Select(Plain).Where(c => c != "")));
                        Flush();
                        break;
                    case "img":
                        if (Picture(file, e, manual) is { } picture)
                        {
                            Flush();
                            text.Append(picture).Append('\n');
                        }
                        else line.Append(' ').Append(e.Attribute("alt")?.Value).Append(' ');
                        break;
                    case "p" or "ul" or "ol" or "dl" or "table" or "blockquote" or "pre" or "figure" or "section" or "article":
                        Flush(gap: name is not ("ul" or "ol") || e.Parent?.Name.LocalName != "li");
                        Walk(e);
                        Flush(gap: name is not ("ul" or "ol") || e.Parent?.Name.LocalName != "li");
                        break;
                    case "div" or "header" or "footer" or "main" or "aside" or "center" or "form" or "dt" or "figcaption" or "address" or "details" or "summary":
                        Flush();
                        Walk(e);
                        Flush();
                        break;
                    default:
                        Walk(e);
                        break;
                }
            }
        }
        Walk(body);
        EndPage();
        return category;
    }

    private static string Plain(XElement element) => ManualText.OneLine(string.Concat(element.DescendantNodes().Select(n =>
        n is XText text && text.Parent?.Name.LocalName is not ("script" or "style") ? text.Value : n is XElement e && e.Attribute(Epub.ButtonName) is { } button ? $"{{{button.Value}}}" : "")));

    private string? VideoOf(string page, XElement element, ManualProject manual)
    {
        var sources = element.DescendantsAndSelf().Where(e => e.Name.LocalName is "video" or "source").Select(e => e.Attribute("src")?.Value).OfType<string>().ToArray();
        var width = int.TryParse(element.Attribute("width")?.Value.Replace("px", ""), NumberStyles.None, CultureInfo.InvariantCulture, out var w) && w is > 15 and < 2000 ? $" {w}" : "";
        foreach (var source in sources)
            if (Local(page, source) is { } file && File.Exists(file) && ManualBuild.TakeVideo(file, manual, notes) is { } added) return $"[video: {added}{width}]";
        if (manual.Kind == ManualKind.Xhtml && sources.FirstOrDefault(s => ManualText.IsAddress(s) && !s.Contains(' ') && !s.Contains(']')) is { } address) return $"[video: {address}{width}]";
        if (sources.Length > 0) notes.Add($"Video left out: {sources[0]}");
        return null;
    }

    private string? Picture(string page, XElement img, ManualProject manual)
    {
        if (img.Attribute("src")?.Value is not { } source) return null;
        if (Local(page, source) is not { } file || !File.Exists(file))
        {
            if (!source.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) notes.Add($"Picture left out: {source}");
            return null;
        }
        // Icons in the text.
        try
        {
            using var image = Image.FromFile(file);
            if (image.Width < 40 && image.Height < 40) return null;
        }
        catch (Exception e) when (e is OutOfMemoryException or ArgumentException) { }
        var width = int.TryParse(img.Attribute("width")?.Value.Replace("px", ""), NumberStyles.None, CultureInfo.InvariantCulture, out var w) && w is > 15 and < 2000 ? $" {w}" : "";
        return $"[img: {manual.AddPicture(file)}{width}]";
    }

    // ------------------------------------------------------------ as a book that keeps its look

    /// <summary>The pages as XHTML, with everything they need.</summary>
    public static void ToBook(string file, string folder, string code, HashSet<string> notes)
    {
        var import = new HtmlImport(file, notes);
        var content = Path.Combine(folder, "OEBPS");
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (page, _) in import.pages)
        {
            // HTML stays HTML, which its scripts may count on; Paper Mario: Color Splash has such pages too.
            var name = Safe(Path.GetRelativePath(import.root, page));
            if (name.Equals("nav.xhtml", StringComparison.OrdinalIgnoreCase)) name = "nav_page.xhtml";
            var plain = name;
            for (var n = 2; names.Values.Contains(name, StringComparer.OrdinalIgnoreCase); n++) name = $"{Path.ChangeExtension(plain, null)}_{n}{Path.GetExtension(plain)}";
            names[page] = name;
        }
        var copied = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? Copy(string from, string link)
        {
            if (import.Local(from, link) is not { } target) return null;
            if (!File.Exists(target))
            {
                notes.Add($"Missing: {link}");
                return null;
            }
            if (!copied.TryGetValue(target, out var name))
            {
                name = Safe(Path.GetRelativePath(import.root, RealCase(target)));
                for (var n = 2; copied.Values.Concat(names.Values).Contains(name, StringComparer.OrdinalIgnoreCase); n++) name = Path.ChangeExtension(name, null) + $"_{n}" + Path.GetExtension(name);
                copied[target] = name;
                var to = ManualProject.Inside(content, name);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(target, to, overwrite: true);
                if (Path.GetExtension(target).Equals(".css", StringComparison.OrdinalIgnoreCase))
                    File.WriteAllText(to, Css(HtmlReader.ReadText(target), target, name), new UTF8Encoding(false));
                if (Path.GetExtension(target).Equals(".js", StringComparison.OrdinalIgnoreCase)) notes.Add(ScriptNote);
            }
            return name;
        }
        // A link to a file from where the page or style sheet is in the book.
        static string From(string place, string name) => Epub.Link(Path.GetRelativePath("X:\\" + Path.GetDirectoryName(place.Replace('/', '\\')), "X:\\" + name.Replace('/', '\\')).Replace('\\', '/'));
        string Css(string css, string source, string place) => CssLink().Replace(css, m =>
        {
            var link = m.Groups["url"].Success ? m.Groups["url"].Value : m.Groups["import"].Value;
            return Copy(source, link) is { } name ? m.Value.Replace(link, From(place, name)) : m.Value;
        });

        foreach (var (page, html) in import.pages)
        {
            var place = names[page];
            var root = new XElement(html);
            var isXml = Path.GetExtension(page).Equals(".xhtml", StringComparison.OrdinalIgnoreCase);
            var changes = new Dictionary<string, string>(StringComparer.Ordinal);
            if (isXml)
            {
                root.Descendants(Epub.Html + "base").Remove();
                root.Descendants(Epub.Html + "meta").Where(m => m.Attribute("charset") is not null || m.Attribute("http-equiv")?.Value.Equals("content-type", StringComparison.OrdinalIgnoreCase) == true).Remove();
                var head = root.Element(Epub.Html + "head")!;
                head.AddFirst(new XElement(Epub.Html + "meta", new XAttribute("charset", "utf-8")));
                if (!head.Elements(Epub.Html + "title").Any()) head.Add(new XElement(Epub.Html + "title", TitleOf(html, page)));
            }
            foreach (var named in import.Scripts(page, html).Where(f => !names.ContainsKey(f)))
            {
                var relative = Path.GetRelativePath(Path.GetDirectoryName(page)!, named).Replace('\\', '/');
                if (Copy(page, Epub.Link(relative)) is { } name && name != Path.GetRelativePath(import.root, named).Replace('\\', '/')) notes.Add($"A script names {relative}, which is called {name} now.");
            }
            foreach (var element in root.DescendantsAndSelf())
            {
                if (element.Name.LocalName == "style" && element.Value != "") element.Value = Css(element.Value, page, place);
                if (element.Name.LocalName == "script" && element.Attribute("src") is null) notes.Add(ScriptNote);
                foreach (var attribute in element.Attributes().ToArray())
                {
                    switch (attribute.Name.LocalName)
                    {
                        case "srcset" or "imagesrcset" or "integrity" or "crossorigin":
                            attribute.Remove();
                            break;
                        case "style":
                            attribute.Value = Css(attribute.Value, page, place);
                            break;
                        case "href" or "src" or "poster" or "background" or "data":
                            var link = attribute.Value.Trim();
                            var isLink = element.Name.LocalName is "a" or "area";
                            if (Regex.IsMatch(link, "^(https?:)?//", RegexOptions.IgnoreCase))
                            {
                                if (!isLink) notes.Add($"Loaded from the internet, so it's only there when the console is online: {link}");
                                break;
                            }
                            var before = attribute.Value;
                            if (import.Local(page, link) is { } target && names.TryGetValue(target, out var other))
                            {
                                var hash = link.IndexOf('#');
                                attribute.Value = From(place, other) + (hash < 0 ? "" : link[hash..]);
                            }
                            else if (Copy(page, link) is { } name)
                            {
                                var hash = link.IndexOf('#');
                                attribute.Value = From(place, name) + (hash < 0 ? "" : link[hash..]);
                            }
                            else if (attribute.Name.LocalName is "src" or "poster" or "background" or "data" && !Epub.Scheme().IsMatch(link) && link != "" && link[0] != '#') attribute.Remove();
                            if (attribute.Value != before) changes[before] = attribute.Value;
                            break;
                    }
                }
            }
            if (isXml) Epub.Save(root, ManualProject.Inside(content, place), page: true, indent: false);
            else
            {
                var to = ManualProject.Inside(content, place);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.WriteAllText(to, Raw(HtmlReader.ReadText(page), changes, css => Css(css, page, place)), new UTF8Encoding(false));
            }
        }
        Epub.WritePackage(folder, code, TitleOf(import.pages[0].Html, file), [.. import.pages.Select(p => (names[p.File], TitleOf(p.Html, p.File)))]);
    }

    /// <summary>A page as it was written, but for links to files that are called something else now, and as UTF-8.</summary>
    private static string Raw(string html, Dictionary<string, string> changes, Func<string, string> css)
    {
        html = StyleText().Replace(html, m => m.Groups[1].Value + css(m.Groups[2].Value) + m.Groups[3].Value);
        html = StyleAttribute().Replace(html, m => m.Groups[1].Value + css(m.Groups[2].Value) + m.Groups[3].Value);
        html = Base().Replace(html, "");
        // The links that are used are the plain ones.
        html = Unused().Replace(html, "");
        foreach (var (before, after) in changes)
            foreach (var written in new[] { before, before.Replace("&", "&amp;") }.Distinct())
                html = Regex.Replace(html, $"""(=\s*["']?){Regex.Escape(written)}(?=["'\s>])""", m => m.Groups[1].Value + after.Replace("&", "&amp;"));
        if (MetaCharset().IsMatch(html)) return MetaCharset().Replace(html, "$1utf-8");
        var head = Head().Match(html);
        var at = head.Success ? head.Index + head.Length : Doctype().Match(html).Length;
        return html.Insert(at, "<meta charset=\"utf-8\">");
    }

    [GeneratedRegex("(<style\\b[^>]*>)(.*?)(</style)", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex StyleText();

    [GeneratedRegex("""(\sstyle\s*=\s*")([^"<>]*)(")""", RegexOptions.IgnoreCase)]
    private static partial Regex StyleAttribute();

    [GeneratedRegex("""(?<=<[A-Za-z][^<>]*)\s(?:srcset|imagesrcset|integrity|crossorigin)\s*=\s*(?:"[^"<>]*"|'[^'<>]*')""", RegexOptions.IgnoreCase)]
    private static partial Regex Unused();

    [GeneratedRegex(@"<base\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex Base();

    [GeneratedRegex("""(<meta\b[^>]*?charset\s*=\s*["']?\s*)[A-Za-z0-9_.:-]+""", RegexOptions.IgnoreCase)]
    private static partial Regex MetaCharset();

    [GeneratedRegex(@"<head\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex Head();

    [GeneratedRegex(@"^\s*(<!doctype\b[^>]*>)?", RegexOptions.IgnoreCase)]
    private static partial Regex Doctype();

    // Names of files in scripts.
    [GeneratedRegex("""(["'])([^"'\s<>|*?:\\]+?\.(?:png|jpe?g|gif|svg|webp|mp4|m4v|webm|mp3|m4a|ogg|wav|json|css|js|html?|xhtml|ttf|otf|woff2?))(?:[?#][^"']*)?\1""", RegexOptions.IgnoreCase)]
    private static partial Regex Named();

    // Names without spaces and such, which then don't need escaping anywhere.
    private static string Safe(string path) => string.Join('/', path.Split('\\').Select(p => Regex.Replace(p, "[^A-Za-z0-9._-]+", "_")));

    // The console cares about case, Windows doesn't: the file's own name is used.
    private static string RealCase(string path) => Path.Combine(Path.GetDirectoryName(path)!, Directory.EnumerateFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path)).Select(Path.GetFileName).FirstOrDefault(f => f!.Equals(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase)) ?? Path.GetFileName(path));

    [GeneratedRegex("""url\(\s*["']?(?<url>[^"')]+?)["']?\s*\)|@import\s+["'](?<import>[^"']+)["']""", RegexOptions.IgnoreCase)]
    private static partial Regex CssLink();

    [GeneratedRegex(@"display\s*:\s*none|visibility\s*:\s*hidden", RegexOptions.IgnoreCase)]
    private static partial Regex Hidden();
}
