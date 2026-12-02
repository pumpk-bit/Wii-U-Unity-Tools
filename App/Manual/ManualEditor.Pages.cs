using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace WiiUUnityTools;

/// <summary>The tree of categories and pages, and the files of an XHTML language.</summary>
internal sealed partial class ManualEditor
{
    // ------------------------------------------------------------ categories and pages

    internal void AddPage()
    {
        if (text is null) return;
        if (text.Pages.Count() >= ManualText.MostPages)
        {
            page.Refuse($"A manual can have {ManualText.MostPages} pages.");
            return;
        }
        if (category is null && text.Categories.Count == 0) text.Categories.Add(new() { Name = "Contents" });
        var into = category ?? text.Categories[^1];
        var fresh = new ManualEntry { Title = "New page" };
        into.Pages.Insert(entry is null ? into.Pages.Count : into.Pages.IndexOf(entry) + 1, fresh);
        changed = true;
        FillTree(fresh);
        titleBox.Focus();
        titleBox.SelectAll();
    }

    internal void AddCategory()
    {
        if (text is null) return;
        var fresh = new ManualCategory { Name = "New category" };
        text.Categories.Insert(category is null ? text.Categories.Count : text.Categories.IndexOf(category) + 1, fresh);
        changed = true;
        FillTree(fresh);
        titleBox.Focus();
        titleBox.SelectAll();
    }

    internal void Remove()
    {
        if (IsBook)
        {
            RemoveFile();
            return;
        }
        if (text is null || category is null) return;
        if (entry is not null)
        {
            if (entry.Body != "" && !page.Confirm($"Remove the page “{Shown(entry.Title, "Page")}”?")) return;
            var at = category.Pages.IndexOf(entry);
            category.Pages.Remove(entry);
            changed = true;
            FillTree(category.Pages.Count == 0 ? category : category.Pages[Math.Min(at, category.Pages.Count - 1)]);
        }
        else
        {
            if (category.Pages.Count > 0 && !page.Confirm($"Remove “{Shown(category.Name, "Category")}” and its {category.Pages.Count} page{(category.Pages.Count == 1 ? "" : "s")}?")) return;
            text.Categories.Remove(category);
            changed = true;
            FillTree();
        }
        Flush();
    }

    /// <summary>One up (-1) or down (1). A page goes on into the next category.</summary>
    internal void MoveBy(int step)
    {
        if (text is null || category is null) return;
        var c = text.Categories.IndexOf(category);
        if (entry is null)
        {
            if (c + step < 0 || c + step >= text.Categories.Count) return;
            text.Categories.RemoveAt(c);
            text.Categories.Insert(c + step, category);
        }
        else
        {
            var at = category.Pages.IndexOf(entry);
            if (at + step >= 0 && at + step < category.Pages.Count)
            {
                category.Pages.RemoveAt(at);
                category.Pages.Insert(at + step, entry);
            }
            else if (c + step >= 0 && c + step < text.Categories.Count)
            {
                category.Pages.RemoveAt(at);
                var next = text.Categories[c + step].Pages;
                next.Insert(step > 0 ? 0 : next.Count, entry);
            }
            else return;
        }
        changed = true;
        FillTree(entry is not null ? entry : category);
        Flush();
    }

    // ------------------------------------------------------------ files

    internal void AddFiles(string[] files) => Ui.Fire(AddFilesAsync(files), this);

    /// <summary>Adds files to the book. Videos that the console couldn't be expected to play are converted.</summary>
    internal async Task AddFilesAsync(string[] files)
    {
        if (!IsBook) return;
        var c = code;
        var folder = Manual.BookFolder(c);
        using var made = new TempFolder();
        try
        {
            for (var i = 0; i < files.Length; i++)
            {
                if (!Video.IsVideo(files[i])) continue;
                var from = files[i];
                Say($"Looking at {Path.GetFileName(from)}…");
                var to = Path.Combine(made.Folder, i.ToString(CultureInfo.InvariantCulture), Path.ChangeExtension(Path.GetFileName(from), ".mp4"));
                var ready = await Work(() => Video.Read(from, closing.Token).IsReady);
                if (IsDisposed) return;
                if (!ready)
                {
                    Say($"Converting {Path.GetFileName(from)}… This can take a while.");
                    await Work(() =>
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                        Video.Convert(from, to, closing.Token);
                        return true;
                    });
                    if (IsDisposed) return;
                    files[i] = to;
                }
                // Only those are taken to the console's player.
                else if (!Path.GetExtension(from).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Copy(from, to, overwrite: true);
                    files[i] = to;
                }
                Say("Everything is saved as you type.");
            }
            if (!Directory.Exists(folder)) return;
            var content = Path.GetDirectoryName(ManualProject.Inside(folder, Epub.PackageFile(folder)))!;
            string? last = null;
            foreach (var f in files)
            {
                var type = Path.GetExtension(f).ToLowerInvariant();
                var into = PictureTypes.Contains(type) && Directory.Exists(Path.Combine(content, "img")) ? Path.Combine(content, "img") : type == ".css" && Directory.Exists(Path.Combine(content, "css")) ? Path.Combine(content, "css") : type == ".js" && Directory.Exists(Path.Combine(content, "js")) ? Path.Combine(content, "js") : type == ".mp4" ? Path.Combine(content, "video") : content;
                Directory.CreateDirectory(into);
                var to = Path.Combine(into, Path.GetFileName(f));
                if (string.Equals(Path.GetFullPath(f), Path.GetFullPath(to), StringComparison.OrdinalIgnoreCase)) continue;
                if (File.Exists(to) && !page.Confirm($"{Path.GetFileName(f)} is already there. Replace it?")) continue;
                File.Copy(f, to, overwrite: true);
                last = Path.GetRelativePath(folder, to).Replace('\\', '/');
            }
            Epub.AddMissing(folder);
            if (code == c) FillTree(last ?? file);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (!IsDisposed) page.Refuse(e.Message);
        }
    }

    private void RemoveFile()
    {
        if (file is null) return;
        var folder = Manual.BookFolder(code);
        try
        {
            if (file == Epub.PackageFile(folder))
            {
                page.Refuse("The book can't be without this file.");
                return;
            }
            if (!page.Confirm($"Move {Path.GetFileName(file)} to the Recycle Bin?")) return;
            changed = false;
            settling.Stop();
            ManualProject.Recycle(ManualProject.Inside(folder, file));
            Epub.RemoveFile(folder, file);
            FillTree();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { page.Refuse(e.Message); }
        catch (OperationCanceledException) { }
    }

    private void CheckBook()
    {
        Flush();
        var found = Epub.Check(Manual.BookFolder(code));
        page.Refuse(found.Count == 0 ? "No problems found." : string.Join("\n", found.Take(20).Select(f => (f.Error ? "✕  " : "!  ") + f.Text)) + (found.Count > 20 ? $"\n… and {found.Count - 20} more" : ""));
    }
}
