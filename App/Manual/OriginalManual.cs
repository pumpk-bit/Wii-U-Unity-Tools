using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WiiUUnityTools;

/// <summary>
/// One language of a normal manual as it was imported: its archives, and what they became as text. Pages that weren't
/// changed keep their layout, and small changes of the text are written into it.
/// </summary>
internal sealed class OriginalManual
{
    public const string FolderName = "original";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>A text of a page.</summary>
    /// <param name="Bin">Its file in the language's textset archive, after "Page_000_".</param>
    /// <param name="Start">Where it is in the page's body.</param>
    /// <param name="Width">How wide it may be, in the console's pixels.</param>
    public sealed record Item(string Bin, int Start, string Text, float Width);

    /// <param name="Number">Its number in the archives.</param>
    public sealed record Page(int Number, string Category, string Title, string Body, Item[] Items);

    private sealed record Saved
    {
        public Page[] Pages { get; init; } = [];
        /// <summary>The manual's pictures, as they were.</summary>
        public Dictionary<string, string> Pictures { get; init; } = [];
    }

    /// <summary>What becomes of a page.</summary>
    /// <param name="From">The original page it is, or was; null for a new one.</param>
    /// <param name="Keeps">Whether it keeps the layout.</param>
    /// <param name="Changed">The texts that are written into it.</param>
    /// <param name="Why">Why it doesn't keep it.</param>
    public sealed record Plan(Page? From, bool Keeps, IReadOnlyDictionary<string, byte[]> Changed, string Why);

    private readonly string code;
    private readonly Saved saved;
    private readonly Dictionary<string, Dictionary<string, byte[]>> read = [];

    private OriginalManual(string code, Dictionary<string, byte[]> files, Saved saved)
    {
        this.code = code;
        Files = files;
        this.saved = saved;
    }

    /// <summary>The language's archives, and those all languages share, as they are in the Manual.bfma.</summary>
    public Dictionary<string, byte[]> Files { get; }

    /// <summary>In reading order.</summary>
    public IReadOnlyList<Page> Pages => saved.Pages;

    /// <summary>What is in an archive; empty when there is none.</summary>
    public Dictionary<string, byte[]> Arc(string name)
    {
        lock (read)
        {
            if (!read.TryGetValue(name, out var files)) read[name] = files = Files.TryGetValue(name, out var data) ? Sarc.ReadPacked(data) : [];
            return files;
        }
    }

    public Dictionary<string, byte[]> Own(string kind) => Arc($"{code}_{kind}.arc");

    // ------------------------------------------------------------ saving

    private static string BfmaFile(string folder, string code) => Path.Combine(folder, FolderName, code + ".bfma");
    private static string TextFile(string folder, string code) => Path.Combine(folder, FolderName, code + ".json");

    /// <summary>The files of a language, if it has them.</summary>
    public static string[] FilesOf(string folder, string code) => [.. new[] { BfmaFile(folder, code), TextFile(folder, code) }.Where(File.Exists)];

    public static void Save(ManualProject manual, string code, IReadOnlyDictionary<string, byte[]> files, IReadOnlyList<Page> pages)
    {
        Directory.CreateDirectory(Path.Combine(manual.Folder, FolderName));
        var own = files.Where(f => f.Key.StartsWith(code + "_", StringComparison.Ordinal) || f.Key.StartsWith("Common_", StringComparison.Ordinal) || f.Key.StartsWith("BfmaInfo", StringComparison.Ordinal)).ToDictionary(f => f.Key, f => f.Value);
        var pictures = new Dictionary<string, string>();
        foreach (var picture in pages.SelectMany(p => Pictures(p.Body)).Distinct()) pictures[picture] = Hash(manual.Folder, picture);
        SafeFile.Write(TextFile(manual.Folder, code), JsonSerializer.SerializeToUtf8Bytes(new Saved { Pages = [.. pages], Pictures = pictures }, Json));
        SafeFile.Write(BfmaFile(manual.Folder, code), Sarc.Write(own));
    }

    /// <summary>Null when the language has no original, or it can't be read.</summary>
    public static OriginalManual? Open(string folder, string code)
    {
        try
        {
            if (FilesOf(folder, code).Length < 2) return null;
            var saved = JsonSerializer.Deserialize<Saved>(File.ReadAllBytes(TextFile(folder, code)));
            var files = Sarc.Read(File.ReadAllBytes(BfmaFile(folder, code)));
            return saved is { Pages: not null, Pictures: not null } && files.ContainsKey(code + "_index.arc") ? new(code, files, saved) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException) { return null; }
    }

    /// <summary>The same for another language, when one is copied.</summary>
    public static void Copy(string folder, string from, string to)
    {
        if (FilesOf(folder, from).Length < 2) return;
        var files = Sarc.Read(File.ReadAllBytes(BfmaFile(folder, from))).ToDictionary(f => f.Key.StartsWith(from + "_", StringComparison.Ordinal) ? to + f.Key[from.Length..] : f.Key, f => f.Value);
        SafeFile.Write(BfmaFile(folder, to), Sarc.Write(files));
        File.Copy(TextFile(folder, from), TextFile(folder, to), overwrite: true);
    }

    private static IEnumerable<string> Pictures(string body) => body.Split('\n').Select(l => ManualText.Picture().Match(l.Trim())).Where(m => m.Success).Select(m => m.Groups[1].Value);

    private static readonly Dictionary<string, (DateTime Time, string Hash)> Hashes = [];

    private static string Hash(string folder, string picture)
    {
        try
        {
            var file = ManualProject.Inside(folder, picture);
            var time = File.GetLastWriteTimeUtc(file);
            lock (Hashes) if (Hashes.TryGetValue(file, out var known) && known.Time == time) return known.Hash;
            var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
            lock (Hashes) Hashes[file] = (time, hash);
            return hash;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return ""; }
    }

    // ------------------------------------------------------------ what becomes of the pages

    /// <summary>For each page of the text. The pictures are in the folder.</summary>
    public Plan[] Plans(ManualText text, string folder)
    {
        var now = text.Pages.ToArray();
        var pairs = new Page?[now.Length];
        var left = saved.Pages.ToList();
        void Pair(Func<ManualEntry, Page, bool> same)
        {
            for (var i = 0; i < now.Length; i++)
                if (pairs[i] is null && left.Find(p => same(now[i], p)) is { } found)
                {
                    pairs[i] = found;
                    left.Remove(found);
                }
        }
        Pair((e, p) => e.Title == p.Title && Same(e.Body, p.Body));
        Pair((e, p) => e.Body.Trim() != "" && Same(e.Body, p.Body));
        Pair((e, p) => e.Title == p.Title);
        Pair((e, p) => Alike(e.Body, p.Body));
        return [.. now.Select((e, i) => pairs[i] is { } page ? Follow(e, page, folder) : new Plan(null, false, new Dictionary<string, byte[]>(), ""))];
    }

    /// <summary>Whether everything is as it was, so that the archives can be too.</summary>
    public bool IsWhole(ManualText text, Plan[] plans)
    {
        var pages = text.Categories.Where(c => c.Pages.Count > 0).SelectMany(c => c.Pages.Select(p => (Category: c.Name, p.Title))).ToArray();
        return plans.All(p => p.Keeps && p.Changed.Count == 0) && HasSameIndex(pages) && plans.Select(p => p.From).SequenceEqual(saved.Pages) && !HasNamesTwice();
    }

    /// <summary>This app's manuals used to have the category's name on each page, which makes the viewer show wrong ones.</summary>
    private bool HasNamesTwice()
    {
        var titles = Own("text_title");
        return saved.Pages.Zip(saved.Pages.Skip(1)).Any(p => p.First.Category == p.Second.Category && titles.ContainsKey($"Page_{p.First.Number:000}_title_text_TextBox_01.bin") && titles.ContainsKey($"Page_{p.Second.Number:000}_title_text_TextBox_01.bin"));
    }

    /// <summary>Whether the contents are as they were.</summary>
    public bool HasSameIndex(IReadOnlyList<(string Category, string Title)> pages) => pages.SequenceEqual(saved.Pages.Select(p => (p.Category, p.Title)));

    private static IReadOnlyList<ManualLine> Lines(string body) => new ManualEntry { Body = body }.Lines;

    private static bool Same(string a, string b) => a == b || Lines(a).SequenceEqual(Lines(b));

    private static bool Alike(string a, string b)
    {
        var one = Lines(a).Where(l => l.Kind != LineKind.Blank).ToHashSet();
        var two = Lines(b).Where(l => l.Kind != LineKind.Blank).ToHashSet();
        return one.Count > 0 && two.Count > 0 && one.Intersect(two).Count() * 2 > Math.Max(one.Count, two.Count);
    }

    private Plan Follow(ManualEntry entry, Page page, string folder)
    {
        var none = new Dictionary<string, byte[]>();
        Plan Lost(string why) => new(page, false, none, why);
        if (Pictures(page.Body).Any(p => saved.Pictures.GetValueOrDefault(p) is not { } hash || hash != Hash(folder, p))) return Lost("one of its pictures is another one now");
        if (Same(entry.Body, page.Body)) return new(page, true, none, "");
        try
        {
            var changed = new Dictionary<string, byte[]>();
            var texts = Own("textset");
            foreach (var (item, lines) in Edits(page, entry.Body))
            {
                var bin = texts[$"Page_{page.Number:000}_{item.Bin}"];
                changed[item.Bin] = TextRun.Rewrite(bin, item.Text, lines, item.Width);
            }
            return new(page, true, changed, "");
        }
        catch (InvalidDataException e) { return Lost(e.Message); }
        catch (KeyNotFoundException) { return Lost("a text wasn't found"); }
    }

    /// <summary>A line of a text.</summary>
    /// <param name="Gap">Whether there's an empty line before it.</param>
    public sealed record TextLine(string Text, bool Gap);

    private sealed record BodyLine(string Text, int Start, bool Gap);

    private static List<BodyLine> Split(string body)
    {
        var lines = new List<BodyLine>();
        var (at, gap) = (0, false);
        foreach (var raw in body.Split('\n'))
        {
            var text = raw.Trim();
            if (text == "") gap = true;
            else
            {
                lines.Add(new(text, at + raw.IndexOf(text, StringComparison.Ordinal), gap && lines.Count > 0));
                gap = false;
            }
            at += raw.Length + 1;
        }
        return lines;
    }

    /// <summary>The texts that are different now.</summary>
    /// <exception cref="InvalidDataException">The layout has no place for the change; the message says why.</exception>
    private static List<(Item Item, List<TextLine> Lines)> Edits(Page page, string body)
    {
        List<BodyLine> old = Split(page.Body), now = Split(body);
        Item[] Of(BodyLine line) => [.. page.Items.Where(i => i.Start < line.Start + line.Text.Length && i.Start + i.Text.Length > line.Start)];
        // Each text as the lines it has, which then get changed.
        var texts = new Dictionary<Item, List<(int Line, TextLine Text)>>();
        for (var n = 0; n < old.Count; n++)
            foreach (var item in Of(old[n]))
            {
                if (!texts.TryGetValue(item, out var lines)) texts[item] = lines = [];
                int from = Math.Max(old[n].Start, item.Start), to = Math.Min(old[n].Start + old[n].Text.Length, item.Start + item.Text.Length);
                lines.Add((n, new(page.Body[from..to].Trim(), old[n].Gap && lines.Count > 0)));
            }
        var touched = new List<Item>();
        void Touch(Item item)
        {
            if (!touched.Contains(item)) touched.Add(item);
        }

        foreach (var (from, to, nowFrom, nowTo) in Enumerable.Reverse(Hunks(old, now)))
        {
            var gone = old[from..to];
            var come = now[nowFrom..nowTo];
            if (gone.Concat(come).Any(l => ManualText.Picture().IsMatch(l.Text))) throw new InvalidDataException("pictures were added, removed or changed");
            if (gone.Any(l => Of(l).Length == 0)) throw new InvalidDataException("a line was changed that isn't a text of the layout");
            if (gone.Count == come.Count)
            {
                for (var i = 0; i < gone.Count; i++)
                {
                    var (line, text) = (gone[i].Text, come[i].Text);
                    var fits = Of(gone[i]).Select(item =>
                    {
                        // Texts beside each other are one line; only one of them may have changed.
                        var part = texts[item].Find(l => l.Line == from + i).Text.Text;
                        var at = Math.Max(0, item.Start - gone[i].Start);
                        string before = line[..Math.Min(at, line.Length)], after = line[Math.Min(line.Length, at + part.Length)..];
                        return text.Length >= before.Length + after.Length && text.StartsWith(before, StringComparison.Ordinal) && text.EndsWith(after, StringComparison.Ordinal) ? (Item: item, Text: text[before.Length..^after.Length].Trim()) : default;
                    }).Where(f => f.Item is not null && f.Text != "").ToArray();
                    if (fits.Length == 0) throw new InvalidDataException("several texts of one line were changed");
                    var lines = texts[fits[0].Item];
                    var k = lines.FindIndex(l => l.Line == from + i);
                    lines[k] = (from + i, new(fits[0].Text, lines[k].Text.Gap));
                    Touch(fits[0].Item);
                }
                continue;
            }
            // Other numbers of lines are only possible within one text.
            var items = gone.SelectMany(Of).Distinct().ToArray();
            if (gone.Count == 0)
            {
                var before = from > 0 ? Of(old[from - 1]) : [];
                var after = from < old.Count ? Of(old[from]) : [];
                items = [.. before.Where(b => after.Contains(b))];
                if (items.Length == 0 && before.Length == 1 && come.All(l => !l.Gap)) items = before;
            }
            if (items.Length != 1 || Enumerable.Range(from, to - from).Any(n => Of(old[n]).Length != 1)) throw new InvalidDataException("lines were added or removed");
            var all = texts[items[0]];
            var place = gone.Count == 0 ? all.FindIndex(l => l.Line >= from) is >= 0 and var p ? p : all.Count : all.FindIndex(l => l.Line == from);
            all.RemoveRange(place, gone.Count);
            all.InsertRange(place, come.Select(l => (from, new TextLine(l.Text, l.Gap && place > 0))));
            if (all.Count == 0) throw new InvalidDataException("a text was removed");
            Touch(items[0]);
        }
        return [.. touched.Select(i => (i, texts[i].Select((l, n) => n == 0 ? l.Text with { Gap = false } : l.Text).ToList()))];
    }

    /// <summary>Where the lines differ.</summary>
    private static List<(int From, int To, int NowFrom, int NowTo)> Hunks(List<BodyLine> old, List<BodyLine> now)
    {
        var length = new int[old.Count + 1, now.Count + 1];
        for (var i = old.Count - 1; i >= 0; i--)
            for (var k = now.Count - 1; k >= 0; k--)
                length[i, k] = old[i].Text == now[k].Text ? length[i + 1, k + 1] + 1 : Math.Max(length[i + 1, k], length[i, k + 1]);
        var hunks = new List<(int, int, int, int)>();
        int a = 0, b = 0;
        while (a < old.Count || b < now.Count)
        {
            int fromA = a, fromB = b;
            while (a < old.Count && b < now.Count && old[a].Text == now[b].Text && (a, b) == (fromA, fromB)) (fromA, fromB) = (++a, ++b);
            while ((a < old.Count || b < now.Count) && !(a < old.Count && b < now.Count && old[a].Text == now[b].Text))
            {
                if (b >= now.Count || a < old.Count && length[a + 1, b] >= length[a, b + 1]) a++;
                else b++;
            }
            if (a > fromA || b > fromB) hunks.Add((fromA, a, fromB, b));
        }
        return hunks;
    }

    // ------------------------------------------------------------ the archives

    /// <summary>The files of a page under another number.</summary>
    public IEnumerable<(string Name, byte[] Data)> Renumbered(string kind, string prefix, Page page, int number)
    {
        string from = $"Page_{page.Number:000}_", to = $"Page_{number:000}_";
        foreach (var (name, data) in Own(kind))
        {
            if (!name.StartsWith(prefix + from, StringComparison.Ordinal)) continue;
            var copy = data;
            // A layout has its name in its first section.
            if (from != to && name.EndsWith(".bflyt", StringComparison.Ordinal))
            {
                copy = (byte[])data.Clone();
                var head = copy.AsSpan(0, Math.Min(copy.Length, 0x80));
                var at = head.IndexOf(Encoding.ASCII.GetBytes(from));
                if (at >= 0) Encoding.ASCII.GetBytes(to, copy.AsSpan(at));
            }
            yield return (prefix + to + name[(prefix.Length + from.Length)..], copy);
        }
    }

    /// <summary>How many layouts a page is split into.</summary>
    public int Splits(Page page)
    {
        var count = 1;
        if (Own("index").TryGetValue("blyt/Index.bflyt", out var index))
            Flyt.Walk(Flyt.Read(index), (_, _, data, _) =>
            {
                if (data.Find(d => d.Name == "SplitNumM").Value is int[] numbers && page.Number < numbers.Length) count = numbers[page.Number];
            });
        return count;
    }

    /// <summary>The name of a category for pages outside of all, if the original has one.</summary>
    public string? NoCategory()
    {
        string? found = null;
        if (Own("index").TryGetValue("blyt/Index.bflyt", out var index))
            Flyt.Walk(Flyt.Read(index), (section, _, data, _) =>
            {
                if (Flyt.Is(section, "txt1") && data.Find(d => d.Name == "IsValid").Value is int[] and [0]) found ??= Flyt.Text(section);
            });
        return found;
    }
}
