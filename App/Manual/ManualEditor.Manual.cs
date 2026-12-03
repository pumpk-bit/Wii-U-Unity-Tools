using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace WiiUUnityTools;

/// <summary>Languages, importing, the kind of manual, and making and putting it in the build.</summary>
internal sealed partial class ManualEditor
{
    // ------------------------------------------------------------ the manual

    private void AddLanguage()
    {
        var free = ManualProject.Regions.SelectMany(r => r.Languages.Select(l => $"{r.Region}_{l}")).Except(Manual.AllLanguages).ToArray();
        if (free.Length == 0)
        {
            page.Refuse("The manual has every language already.");
            return;
        }
        using var form = new AskForm("Add a language", "Add");
        var box = form.Choice("Language", free.Select(ManualProject.Describe));
        var copy = form.Check(code == "" ? "" : $"Start with a copy of {ManualProject.Describe(code)}", code != "");
        copy.Visible = code != "";
        if (form.ShowDialog(this) == DialogResult.OK) AddLanguage(free[box.SelectedIndex], copy.Checked);
    }

    internal void AddLanguage(string fresh, bool copy)
    {
        Flush();
        Try(() =>
        {
            if (copy && code != "") Manual.CopyLanguage(code, fresh);
            else Manual.WriteText(fresh, ManualProject.Starter(build.Title));
            FillLanguages(fresh);
        });
    }

    internal void RemoveLanguage()
    {
        if (code == "" || !page.Confirm($"Move {ManualProject.Describe(code)} to the Recycle Bin?")) return;
        Flush();
        var gone = code;
        // Nothing may be written into it any more.
        (text, file, entry, category, code) = (null, null, null, null, "");
        Try(() => Manual.RemoveLanguage(gone));
        FillLanguages(null);
    }

    private void ChooseImport()
    {
        using var dialog = new OpenFileDialog { Filter = NewManualDialog.Filter, Title = "Import a language" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var chosen = dialog.FileName;
        if (Path.GetExtension(chosen).Equals(".bfma", StringComparison.OrdinalIgnoreCase))
        {
            Import(chosen, "", false);
            return;
        }
        var codes = ManualProject.Regions.SelectMany(r => r.Languages.Select(l => $"{r.Region}_{l}")).Union(Manual.AllLanguages).ToArray();
        using var form = new AskForm($"Import {Path.GetFileName(chosen)}", "Import");
        var box = form.Choice("Language", codes.Select(c => ManualProject.Describe(c) + (Manual.AllLanguages.Contains(c) ? " – replace" : "")), Math.Max(0, Array.IndexOf(codes, code)));
        var isHtml = Path.GetExtension(chosen).ToLowerInvariant() is ".html" or ".htm" or ".xhtml";
        var look = form.Check("As XHTML files that keep their look", false);
        look.Visible = isHtml && IsXhtml;
        if (form.ShowDialog(this) == DialogResult.OK) Import(chosen, codes[box.SelectedIndex], look.Visible && look.Checked);
    }

    /// <summary>Takes languages from a file. Those that were there before go to the Recycle Bin, when it worked.</summary>
    internal void Import(string from, string into, bool keepLook)
    {
        Flush();
        var notes = new HashSet<string>();
        UseWaitCursor = true;
        try
        {
            var bfma = Path.GetExtension(from).Equals(".bfma", StringComparison.OrdinalIgnoreCase) ? File.ReadAllBytes(from) : null;
            if (!IsXhtml && (Path.GetExtension(from).Equals(".epub", StringComparison.OrdinalIgnoreCase) || bfma is not null && ManualInfo.Read(bfma).Kind == ManualKind.Xhtml))
                throw new InvalidDataException("This is an XHTML manual. Make this one an XHTML manual first (Manual ▾).");
            var codes = bfma is null ? [into] : ManualBuild.LanguagesOf(bfma);
            if (codes.Length == 0) throw new InvalidDataException("The manual has no language that this app knows.");
            var replaced = codes.Where(Manual.AllLanguages.Contains).ToArray();
            if (replaced.Length > 0 && !page.Confirm($"Replace {string.Join(", ", replaced.Select(ManualProject.Describe))}? What was there goes to the Recycle Bin.")) return;
            Replacing(replaced, codes, () =>
            {
                if (bfma is not null) ManualBuild.TakeBfma(Manual, bfma, notes, Path.GetDirectoryName(Path.GetFullPath(from)));
                else ManualPage.Import(Manual, from, into, keepLook, notes);
            });
            (text, file, entry, category) = (null, null, null, null);
            FillLanguages(codes[0]);
            Say($"Imported {Path.GetFileName(from)}.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or KeyNotFoundException)
        {
            page.Refuse(e.Message);
            return;
        }
        finally { UseWaitCursor = false; }
        if (notes.Count > 0) Tell(notes);
    }

    private void Replacing(string[] replaced, string[] codes, Action import)
    {
        using var aside = new AsideFolder(Manual.Folder);
        foreach (var c in replaced) foreach (var path in new[] { Manual.TextFile(c), Manual.BookFolder(c) }.Concat(OriginalManual.FilesOf(Manual.Folder, c))) aside.Put(path);
        try { import(); }
        catch
        {
            foreach (var c in codes)
            {
                if (File.Exists(Manual.TextFile(c))) File.Delete(Manual.TextFile(c));
                foreach (var original in OriginalManual.FilesOf(Manual.Folder, c)) File.Delete(original);
                if (Directory.Exists(Manual.BookFolder(c))) Directory.Delete(Manual.BookFolder(c), recursive: true);
            }
            aside.Back();
            throw;
        }
        aside.Recycle();
    }

    /// <summary>Files that are put back when something fails, and recycled otherwise.</summary>
    private sealed class AsideFolder(string root) : IDisposable
    {
        private readonly string folder = Path.Combine(root, "before import");
        private readonly List<(string From, string To)> moved = [];

        public void Put(string path)
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return;
            Directory.CreateDirectory(folder);
            var to = Path.Combine(folder, Path.GetFileName(path));
            Directory.Move(path, to);
            moved.Add((path, to));
        }

        public void Back()
        {
            foreach (var (from, to) in moved) Directory.Move(to, from);
            moved.Clear();
        }

        public void Recycle()
        {
            if (moved.Count > 0) ManualProject.Recycle(folder);
        }

        public void Dispose()
        {
            if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }
    }

    private void ChangeLook()
    {
        using var form = new AskForm("Look", "OK");
        var title = IsXhtml ? form.Line("Title on the first page", Manual.Title) : null;
        var accent = form.Pick(IsXhtml ? "Headings and bars" : "Headings", Manual.Accent);
        var back = IsXhtml ? form.Pick("Background", Manual.Background) : null;
        var ink = IsXhtml ? form.Pick("Text", Manual.TextColor) : null;
        if (form.ShowDialog(this) != DialogResult.OK) return;
        if (title is not null) Manual.Title = title.Text.Trim();
        Manual.Accent = accent.BackColor;
        if (back is not null) Manual.Background = back.BackColor;
        if (ink is not null) Manual.TextColor = ink.BackColor;
        Try(Manual.Save);
        Preview();
    }

    /// <summary>From normal to XHTML or back. The texts stay as they are.</summary>
    internal void ChangeKind()
    {
        if (IsXhtml && Manual.BookLanguages.Length > 0)
        {
            page.Refuse($"These languages are XHTML files, which a normal manual can't have: {string.Join(", ", Manual.BookLanguages.Select(ManualProject.Describe))}");
            return;
        }
        Manual.Kind = IsXhtml ? ManualKind.Normal : ManualKind.Xhtml;
        Try(Manual.Save);
        ShowName();
        ShowLanguage(code);
        if (IsXhtml) page.AskTitleId();
        ShowTitleId();
    }

    /// <summary>The editor's pages of this language, as files that can be changed freely.</summary>
    internal void TurnIntoFiles()
    {
        if (text is null || !IsXhtml || !page.Confirm("Turn this language into XHTML files? You can change everything about them then, but no longer with the page editor. The text goes to the Recycle Bin.")) return;
        Flush();
        UseWaitCursor = true;
        var target = Manual.BookFolder(code);
        try
        {
            Epub.FromText(text, Manual, code, target, pictures, CancellationToken.None);
            text = null;
            ManualProject.Recycle(Manual.TextFile(code));
            FillLanguages(code);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or OperationCanceledException)
        {
            if (text is not null && Directory.Exists(target)) Directory.Delete(target, recursive: true);
            page.Refuse(e.Message);
        }
        finally { UseWaitCursor = false; }
    }

    /// <summary>What an import left out or couldn't find.</summary>
    internal void Tell(IReadOnlyCollection<string> notes) =>
        page.Refuse("Imported. Please check:\n\n" + string.Join("\n", notes.Take(12).Select(n => "•  " + n)) + (notes.Count > 12 ? $"\n… and {notes.Count - 12} more" : ""));

    internal void Welcome(string said) => Say(said);

    /// <summary>Says whether the build's title ID suits the manual.</summary>
    internal void ShowTitleId()
    {
        var id = ManualPage.TitleIdOf(build);
        if (id == "") return;
        if (IsXhtml && !TitleId.OpensXhtml(id)) Say($"The build's title ID {id} isn't in the XHTML range: the console would show error 150-1021.", warning: true);
        else if (!IsXhtml && TitleId.OpensXhtml(id)) Say($"The build's title ID {id} is in the XHTML range: the console would open a normal manual in the browser.", warning: true);
        else Say("Everything is saved as you type.");
    }

    // ------------------------------------------------------------ making it

    private async Task<byte[]?> MakeAsync(MetaVideos? videos = null)
    {
        if (!Flush()) return null;
        string product;
        try { product = BuildXml.Read(build.Folder).ProductCode; }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            page.Refuse(e.Message);
            return null;
        }
        put.Enabled = saveAs.Enabled = false;
        UseWaitCursor = true;
        Say("Making the manual…");
        try { return await Work(() => ManualBuild.Make(Manual, product, pictures, closing.Token, videos)); }
        catch (OperationCanceledException) { return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or XmlException or KeyNotFoundException)
        {
            if (IsDisposed) return null;
            Say("");
            page.Refuse(e.Message);
            return null;
        }
        finally
        {
            if (!IsDisposed)
            {
                put.Enabled = saveAs.Enabled = true;
                UseWaitCursor = false;
            }
        }
    }

    private readonly CancellationTokenSource closing = new();

    /// <summary>
    /// The console opens the manual of its own region: without any language of that region, an XHTML manual crashes the
    /// console's browser and a normal one gives error 150-1021 ("There is no applicable" in the e-Manual app's log). All
    /// regions are looked at, as a region-free console runs any game. Within a region the console finds another
    /// language (Paper Mario Color Splash's has no Portuguese for the Americas). Whether to go on, maybe with copies for
    /// those regions.
    /// </summary>
    private bool MissingRegionsAnswered()
    {
        if (AppSettings.Load().NoRegionWarning) return true;
        var missing = ManualProject.Regions.Where(r => !Manual.AllLanguages.Any(l => l.StartsWith(r.Region + "_", StringComparison.Ordinal))).ToArray();
        if (missing.Length == 0) return true;
        var copies = missing.Select(r => CopyFor(r.Region, r.Languages)).ToArray();
        var names = string.Join(", ", missing.Select(r => r.Name));
        var one = missing.Length == 1;
        var what = IsXhtml ? "the console's browser crashes" : "the console shows error 150-1021 instead of it";
        var add = new TaskDialogButton("Add copies");
        var anyway = new TaskDialogButton("Put in anyway");
        var never = new TaskDialogVerificationCheckBox("Don't show this again");
        var answer = TaskDialog.ShowDialog(FindForm() ?? (IWin32Window)this, new TaskDialogPage
        {
            Caption = "Wii U Manual",
            Heading = $"No manual for {names}",
            Text = $"The manual has no language for {names}. When a console of {(one ? "that region" : "those regions")} opens it, {what}. "
                + $"This happens even when the build isn't for {(one ? "that region" : "them")}, as on a region-free console.\n\n"
                + $"Add copies adds {string.Join(", ", copies.Select(c => $"{ManualProject.Describe(c.To)} as a copy of {ManualProject.Describe(c.From)}"))}. You can translate {(one ? "it" : "them")} later.",
            Icon = TaskDialogIcon.Warning,
            Buttons = { add, anyway, TaskDialogButton.Cancel },
            DefaultButton = add,
            Verification = never,
        });
        if (answer != add && answer != anyway) return false;
        if (never.Checked)
        {
            var settings = AppSettings.Load();
            settings.NoRegionWarning = true;
            settings.Save();
        }
        if (answer == anyway) return true;
        Flush();
        var done = false;
        Try(() =>
        {
            foreach (var (from, to) in copies) Manual.CopyLanguage(from, to);
            done = true;
        });
        FillLanguages(null);
        return done;
    }

    /// <summary>The language to copy for a region without any, and what it becomes: the same language where the region has it, as English for both the Americas and Europe.</summary>
    private (string From, string To) CopyFor(string region, string[] languages)
    {
        var all = Manual.AllLanguages;
        var same = all.Where(c => languages.Contains(c[4..])).OrderBy(c => c[4..] == "en" ? 0 : 1).ThenBy(c => c == code ? 0 : 1).FirstOrDefault();
        if (same is not null) return (same, $"{region}_{same[4..]}");
        return (code != "" ? code : all[0], $"{region}_{languages[0]}");
    }

    /// <summary>Yes, No, or null for Cancel.</summary>
    private bool? AskTitle(string question) => MessageBox.Show(FindForm() ?? (IWin32Window)this, question, "Wii U Manual", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning) switch { DialogResult.Yes => true, DialogResult.No => false, _ => null };

    internal async Task PutAsync()
    {
        if (!put.Enabled) return;
        var id = ManualPage.TitleIdOf(build);
        if (IsXhtml && id != "" && !TitleId.OpensXhtml(id))
        {
            switch (AskTitle($"The build's title ID {id} isn't in the XHTML range, so the console would show error 150-1021 instead of this manual.\n\nChange the title ID now? (No puts the manual in the build anyway.)"))
            {
                case null: return;
                case true when !page.AskTitleId(): return;
            }
        }
        else if (!IsXhtml && TitleId.OpensXhtml(id))
        {
            var (other, isNew) = page.NormalTitleId();
            var offer = isNew ? $"The Unity project's is too, or can't be read. Change both to {other}, which no game in this folder has?" : $"The Unity project has {other}, which is for normal manuals. Change the build's to that?";
            switch (AskTitle($"The build's title ID {id} is in the XHTML range, so the console opens its manual in the browser and may not open a normal manual at all.\n\n{offer} With it, it's installed as another title, with its own save data.\n\n(No puts the manual in the build anyway.)"))
            {
                case null: return;
                case true when !page.SetTitleId(other, isNew): return;
            }
        }
        if (!IsXhtml && Flush() && Manual.AllLanguages.Select(c => (Code: c, Text: Manual.ReadText(c))).FirstOrDefault(l => l.Text.Pages.Count() > LayoutManual.MostTitles || l.Text.Categories.Count(c => c.Pages.Count > 0) > LayoutManual.MostTitles) is { Code: { } much } over
            && !page.Confirm($"{LayoutManual.LanguageName(much)} has {over.Text.Pages.Count()} pages in {over.Text.Categories.Count(c => c.Pages.Count > 0)} categories. The console's e-Manual app has room for the titles of {LayoutManual.MostTitles} pages and as many categories, and stops with an error at the next one.\n\nPut it in the build anyway?")) return;
        if (!MissingRegionsAnswered()) return;
        // The title ID can have been changed just now.
        id = ManualPage.TitleIdOf(build);
        using var videos = IsXhtml && id != "" ? new MetaVideos(id) : null;
        var data = await MakeAsync(videos);
        if (data is null || IsDisposed) return;
        var size = data.Length + (videos?.Size ?? 0);
        if (size > ManualBuild.MostSize && !page.Confirm($"The manual has {Ui.ShowSize(size)}. Nintendo's tools take at most {Ui.ShowSize(ManualBuild.MostSize)}, and it's not known whether the console opens more. Videos and GIFs usually are the biggest.\n\nPut it in the build anyway?"))
        {
            Say($"Not put in the build ({Sized(size)}).", warning: true);
            return;
        }
        if (videos is { Files.Count: > 0 })
        {
            string[] doubtful;
            try { doubtful = await Work(() => videos.Files.Keys.Select(f => (Name: videos.NameOf(f), Video.Read(f, closing.Token).Problem)).Where(v => v.Problem is not null).Select(v => $"•  {v.Name}: {v.Problem}").ToArray()); }
            catch (OperationCanceledException) { return; }
            // Without ffprobe nothing is known.
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException or KeyNotFoundException) { doubtful = []; }
            if (IsDisposed) return;
            if (doubtful.Length > 0 && !page.Confirm($"The console may not play these videos properly:\n\n{string.Join("\n", doubtful.Take(12))}\n\nA video that's added again is converted. Put the manual in the build anyway?"))
            {
                Say("Not put in the build.", warning: true);
                return;
            }
        }
        try
        {
            var backup = new BuildBackup(build.Folder);
            // A normal manual has none, but the one before can have had some.
            var moved = await Work(() =>
            {
                using var none = new MetaVideos(id);
                return (videos ?? none).Put(build.Folder, data, backup);
            });
            if (IsDisposed) return;
            var said = BuildFiles.Replace(build.Folder, Path.Combine(build.Folder, "meta", "Manual.bfma"), data, backup: backup) || moved ? "Saved in the build. Make a new image to use it." : "The build already has this manual.";
            if (keep.Checked)
            {
                var folder = Path.Combine(game.Folder, "WiiUMeta");
                Directory.CreateDirectory(folder);
                BuildFiles.Replace(build.Folder, Path.Combine(folder, "Manual.bfma"), data, "WiiUMeta", backup);
                said += videos is { Files.Count: > 0 } ? " Also saved in the Unity project, without its videos: put it in each new build." : " Also saved in the Unity project.";
            }
            Say($"{said} ({Sized(size)})", size > KnownSize);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say("");
            page.Refuse(e.Message);
        }
    }

    // Super Mario Maker's, the biggest one known.
    private const long KnownSize = 71_000_000;

    private static string Sized(long size) => Ui.ShowSize(size) + (size > ManualBuild.MostSize ? $", over Nintendo's limit of {Ui.ShowSize(ManualBuild.MostSize)}" : size > KnownSize ? ", more than any manual known to work" : "");

    private async Task SaveAsAsync()
    {
        using var dialog = new SaveFileDialog { Filter = "Wii U manual|*.bfma", FileName = "Manual.bfma", AddExtension = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var data = await MakeAsync();
        if (data is null || IsDisposed) return;
        try
        {
            File.WriteAllBytes(dialog.FileName, data);
            Say($"Saved {Path.GetFileName(dialog.FileName)} ({Sized(data.Length)})", data.Length > KnownSize);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { page.Refuse(e.Message); }
    }

    // The temporary folder is only deleted after the last one.
    private Task<T> Work<T>(Func<T> job) => working.Run(job);

    private void Try(Action action)
    {
        try { action(); }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { page.Refuse(e.Message); }
    }

    private void Open(string shown) => Try(() =>
    {
        try { Ui.Start(new ProcessStartInfo(shown) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception e) { throw new IOException(e.Message, e); }
    });

    private void Say(string said, bool warning = false)
    {
        message.Text = said;
        message.ForeColor = warning ? Ui.Warning : MainForm.Muted;
        tips.SetToolTip(message, said);
    }
}
