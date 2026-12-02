namespace WiiUUnityTools;

/// <summary>What is in a Manual.bfma.</summary>
/// <param name="Kind">Null for the SDK's default one.</param>
internal sealed record ManualInfo(ManualKind? Kind, string[] Languages, int Pages, long Size)
{
    /// <exception cref="InvalidDataException">It isn't a manual.</exception>
    public static ManualInfo Read(byte[] data)
    {
        var files = Sarc.Read(data);
        if (Epub.IsXhtml(files))
        {
            var languages = Epub.Languages(files);
            using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(Epub.Book(files, languages[0])));
            return new(ManualKind.Xhtml, languages, zip.Entries.Count(e => Path.GetExtension(e.Name).ToLowerInvariant() is ".xhtml" or ".html" or ".htm" && e.Name != "nav.xhtml"), data.Length);
        }
        if (!LayoutManual.IsLayout(files)) throw new InvalidDataException("This archive isn't a manual.");
        var codes = LayoutManual.Languages(files);
        int pages;
        try { pages = LayoutManual.PageCount(files, codes[0]); }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or KeyNotFoundException) { throw new InvalidDataException("The manual's contents can't be read: its files are damaged.", e); }
        return new(LayoutManual.SdkDefault() is { } sdk && sdk.AsSpan().SequenceEqual(data) ? null : ManualKind.Normal, codes, pages, data.Length);
    }
}

/// <summary>Makes a Manual.bfma, and fills a manual from other files.</summary>
internal static class ManualBuild
{
    /// <summary>The largest Manual.bfma that Nintendo's Master Editor takes.</summary>
    public const long MostSize = 112L << 20;

    /// <param name="videos">For a manual in a build: takes its videos.</param>
    /// <exception cref="InvalidDataException">It can't be made; the message is for the user.</exception>
    public static byte[] Make(ManualProject manual, string product, PictureCache pictures, CancellationToken cancel, MetaVideos? videos = null)
    {
        var codes = manual.AllLanguages;
        if (codes.Length == 0) throw new InvalidDataException("The manual has no languages.");
        if (manual.Kind == ManualKind.Normal)
        {
            if (manual.BookLanguages.Length > 0) throw new InvalidDataException("A normal manual can't have XHTML files. Make it an XHTML manual, or remove these languages: " + string.Join(", ", manual.BookLanguages));
            return LayoutManual.Build([.. codes.Select(c => new ManualSource(c, Whole(manual, c), OriginalManual.Open(manual.Folder, c)))], manual.Folder, product, manual.Accent, pictures, cancel);
        }
        // The videos are read when the manual is put in the build.
        var temporary = videos is null ? new TempFolder() : videos.Temporary;
        using var mine = videos is null ? temporary : null;
        var books = new Dictionary<string, string>();
        foreach (var code in codes)
        {
            if (!manual.IsBook(code)) Epub.FromText(Whole(manual, code), manual, code, books[code] = Path.Combine(temporary.Folder, code), pictures, cancel, videos);
            else if (videos is null || !Directory.EnumerateFiles(manual.BookFolder(code), "*", SearchOption.AllDirectories).Any(f => Path.GetExtension(f).ToLowerInvariant() is ".mp4" or ".m4v")) books[code] = manual.BookFolder(code);
            else
            {
                CopyFolder(manual.BookFolder(code), books[code] = Path.Combine(temporary.Folder, code), cancel);
                Epub.TakeVideos(books[code], videos, Path.Combine(temporary.Folder, "videos"));
            }
            var errors = Epub.Check(books[code]).Where(c => c.Error).Select(c => c.Text).ToArray();
            if (errors.Length > 0) throw new InvalidDataException($"{ManualProject.Describe(code)}:\n\n" + string.Join("\n", errors.Take(8)) + (errors.Length > 8 ? $"\n… and {errors.Length - 8} more" : ""));
        }
        var music = Path.Combine(manual.Folder, ManualProject.MusicFile);
        if (File.Exists(music) && new FileInfo(music).Length > Bgm.MostSize)
            throw new InvalidDataException($"The music is longer than {Bgm.MostSeconds} s, and the console plays no music that long: the manual would be silent. Use Music… to make it shorter.");
        return Epub.Build(books, product, File.Exists(music) ? File.ReadAllBytes(music) : null);
    }

    // What has been cut without the user having seen it isn't put anywhere.
    private static ManualText Whole(ManualProject manual, string code)
    {
        var text = manual.ReadText(code);
        return text.Cuts.Count == 0 ? text : throw new InvalidDataException($"{ManualProject.Describe(code)} is too long. Open it in the editor and make any change: it's then cut to fit, and the whole text is kept in a “(before)” file beside it.\n\n{string.Join("\n", text.Cuts.Take(8))}");
    }

    private static void CopyFolder(string from, string to, CancellationToken cancel)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            cancel.ThrowIfCancellationRequested();
            var place = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(place)!);
            File.Copy(file, place);
        }
    }

    /// <summary>The regions of a build that the manual has no language for.</summary>
    public static string[] MissingRegions(ManualProject manual, uint regions) =>
        [.. ManualProject.Regions.Where(r => (regions & r.Flag) != 0 && !manual.AllLanguages.Any(l => l.StartsWith(r.Region, StringComparison.Ordinal))).Select(r => r.Name)];

    /// <summary>Takes a Manual.bfma's languages. They must not be in the manual yet.</summary>
    /// <param name="metaFolder">Where the file is, for the videos beside it.</param>
    public static void TakeBfma(ManualProject manual, byte[] data, ICollection<string> notes, string? metaFolder = null)
    {
        var files = Sarc.Read(data);
        if (Epub.IsXhtml(files))
        {
            foreach (var code in Epub.Languages(files).Where(ManualProject.IsCode))
            {
                Epub.Unpack(Epub.Book(files, code), manual.BookFolder(code));
                if (metaFolder is not null) MetaVideos.TakeBack(manual.BookFolder(code), metaFolder, notes);
            }
            if (files.TryGetValue(ManualProject.MusicFile, out var music))
            {
                var place = Path.Combine(manual.Folder, ManualProject.MusicFile);
                if (!File.Exists(place)) File.WriteAllBytes(place, music);
                else if (!File.ReadAllBytes(place).AsSpan().SequenceEqual(music)) notes.Add("The manual has music already, so that of the file was left out.");
            }
            foreach (var other in files.Keys.Where(f => f is not ("BfmaInfo.xml" or ManualProject.MusicFile) && !Epub.IsBook(f))) notes.Add($"Left out, because this app doesn't know it: {other}");
            foreach (var code in Epub.Languages(files).Where(c => !ManualProject.IsCode(c))) notes.Add($"Left out, because this app doesn't know the language: {code}");
        }
        else if (LayoutManual.IsLayout(files))
        {
            foreach (var code in LayoutManual.Languages(files).Where(ManualProject.IsCode))
            {
                var pages = new List<OriginalManual.Page>();
                manual.WriteText(code, LayoutManual.Read(files, code, (name, jpeg) => manual.AddPicture(name, jpeg), notes, pages));
                OriginalManual.Save(manual, code, files, pages);
            }
        }
        else throw new InvalidDataException("This archive isn't a manual.");
    }

    public static string[] LanguagesOf(byte[] data)
    {
        var files = Sarc.Read(data);
        return [.. (Epub.IsXhtml(files) ? Epub.Languages(files) : LayoutManual.Languages(files)).Where(ManualProject.IsCode)];
    }

    /// <summary>A video that needn't be converted, which would take long. Null, and a note, for others.</summary>
    public static string? TakeVideo(string file, ManualProject manual, ICollection<string> notes)
    {
        try
        {
            if (manual.Kind == ManualKind.Xhtml && Video.Read(file, CancellationToken.None).IsReady) return manual.AddVideo(file, CancellationToken.None);
            notes.Add(manual.Kind == ManualKind.Xhtml ? $"This video must be converted. Add it with Video…: {Path.GetFileName(file)}" : $"A normal manual can't have videos: {Path.GetFileName(file)}");
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { notes.Add($"Video left out: {Path.GetFileName(file)} ({ManualText.OneLine(e.Message)})"); }
        return null;
    }

    /// <summary>The text file of wiiumeta.py legacy-pack, with its pictures.</summary>
    public static ManualText TakeText(string file, ManualProject manual, ICollection<string> notes)
    {
        ManualText text;
        using (var reader = new StreamReader(file)) text = ManualText.Parse(reader);
        foreach (var cut in text.Cuts) notes.Add(cut);
        text.Cuts.Clear();
        foreach (var page in text.Pages)
            page.Body = string.Join('\n', page.Body.Split('\n').Select(line =>
            {
                if (ManualText.Video().Match(line.Trim()) is { Success: true } video && !ManualText.IsAddress(video.Groups[1].Value))
                {
                    var from = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!, video.Groups[1].Value);
                    if (TakeVideo(from, manual, notes) is { } taken) return $"[video: {taken}{(video.Groups[2].Success ? " " + video.Groups[2].Value : "")}]";
                    return "";
                }
                if (ManualText.Picture().Match(line.Trim()) is not { Success: true } match) return line;
                var picture = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!, match.Groups[1].Value);
                if (File.Exists(picture)) return $"[img: {manual.AddPicture(picture)}{(match.Groups[2].Success ? " " + match.Groups[2].Value : "")}]";
                notes.Add($"Missing: {match.Groups[1].Value}");
                return "";
            }));
        return text;
    }
}
