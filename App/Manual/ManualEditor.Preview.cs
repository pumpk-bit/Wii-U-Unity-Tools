using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace WiiUUnityTools;

/// <summary>The preview of what is selected, and the status line under it.</summary>
internal sealed partial class ManualEditor
{
    // ------------------------------------------------------------ the preview

    private void Preview()
    {
        making?.Cancel();
        FindPlan();
        ShowStatus();
        var asBook = IsBook || text is not null && IsXhtml;
        var asPicture = file is not null && PictureTypes.Contains(Path.GetExtension(file).ToLowerInvariant());
        layoutView.Visible = !asBook;
        bookView.Visible = asBook && !asPicture;
        pictureView.Visible = asPicture;
        browse.Visible = internet.Visible = asBook;
        if (!asBook) layoutView.Show(Manual.Folder, category?.Name ?? "", entry, Manual.Accent, OriginalPage());
        else if (asPicture) ShowPicture();
        else if (IsBook) Ui.Fire(PreviewBook(), this);
        else Ui.Fire(PreviewText(), this);
    }

    private void FindPlan()
    {
        plan = null;
        if (original is null || text is null || entry is null || IsXhtml) return;
        // As it's saved.
        var saved = ManualText.Parse(text.Write());
        var at = text.Pages.ToList().IndexOf(entry);
        if (at >= 0 && saved.Pages.Count() == text.Pages.Count()) plan = original.Plans(saved, Manual.Folder)[at];
    }

    private OriginalView? OriginalPage()
    {
        if (plan is not { Keeps: true }) return null;
        try { return new OriginalView(original!, plan); }
        catch (InvalidDataException) { return null; }
    }

    private void PutBack()
    {
        if (plan?.From is not { } from || entry is null) return;
        titleBox.Text = from.Title;
        body.SelectAll();
        Put(from.Body);
        body.Select(0, 0);
        Settle();
    }

    private void ShowPicture()
    {
        var old = pictureView.Image;
        pictureView.Image = null;
        old?.Dispose();
        pictureData?.Dispose();
        try
        {
            // An animated one needs its data for as long as it's shown.
            pictureData = new MemoryStream(File.ReadAllBytes(ManualProject.Inside(Manual.BookFolder(code), file!)));
            pictureView.Image = Image.FromStream(pictureData);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or OutOfMemoryException) { }
    }

    private async Task PreviewBook()
    {
        var token = (making = new CancellationTokenSource()).Token;
        var c = code;
        var folder = Manual.BookFolder(c);
        var only = file is not null && Path.GetExtension(file).ToLowerInvariant() is ".xhtml" or ".html" or ".htm" or ".svg" || file is not null && MediaTypes.Contains(Path.GetExtension(file).ToLowerInvariant()) ? file : null;
        var shown = only ?? bookView.PageOf(folder);
        try
        {
            var types = await Work(() =>
            {
                shown ??= Epub.Pages(folder).FirstOrDefault();
                return Epub.Types(folder);
            });
            if (token.IsCancellationRequested || IsDisposed) return;
            if (shown is not null) await bookView.ShowAsync(folder, shown, types, c);
            else bookView.ShowText("The manual has no pages.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (!token.IsCancellationRequested && !IsDisposed) bookView.ShowText(e.Message);
        }
    }

    private async Task PreviewText()
    {
        var token = (making = new CancellationTokenSource()).Token;
        var copy = ManualText.Parse(text!.Write());
        var (c, shownPage) = (code, entry is null ? "OEBPS/index.xhtml" : PageFile(entry));
        var made = Path.Combine(temporary.Folder, $"m{++previews}");
        try
        {
            var types = await Work(() =>
            {
                Epub.FromText(copy, Manual, c, made, pictures, token, preview: true);
                return Epub.Types(made);
            });
            if (token.IsCancellationRequested || IsDisposed) throw new OperationCanceledException();
            var before = generated;
            generated = made;
            await bookView.ShowAsync(made, shownPage, types, c);
            if (before is not null && !IsDisposed) DeleteFolder(before);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or XmlException or OperationCanceledException)
        {
            DeleteFolder(made);
            if (!token.IsCancellationRequested && !IsDisposed) bookView.ShowText(e.Message);
        }
    }

    private static void DeleteFolder(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private string PageFile(ManualEntry of) => $"OEBPS/page_{text!.Pages.ToList().IndexOf(of) + 1:000}.xhtml";

    private void Followed(string shown)
    {
        var node = IsBook ? Nodes().FirstOrDefault(n => string.Equals(n.Tag as string, shown, StringComparison.OrdinalIgnoreCase))
            : text is null ? null
            : shown.EndsWith("index.xhtml", StringComparison.Ordinal) ? Nodes().FirstOrDefault(n => Equals(n.Tag, FirstPage))
            : Nodes().FirstOrDefault(n => n.Tag is ManualEntry p && PageFile(p) == shown);
        if (node is not null) tree.SelectedNode = node;
    }

    private void ShowStatus()
    {
        var (shown, bad) = ("", false);
        // Until it's saved without the rest.
        if (text is { Cuts.Count: > 0 }) (shown, bad) = ($"Too long: {string.Join(". ", text.Cuts)}. Once you change something, the whole text is kept as {Path.GetFileName(Manual.BeforeCut(code))}.", true);
        else if (entry is not null)
        {
            var lines = entry.Lines;
            var missing = lines.Where(l => (l.Kind == LineKind.Picture || l.Kind == LineKind.Video && !ManualText.IsAddress(l.Text)) && !PictureIsThere(l.Text)).Select(l => l.Text).Distinct().Take(20).ToArray();
            if (entry.Body.Length > ManualText.MostInPage) (shown, bad) = ($"{entry.Body.Length:N0} characters: a page can have {ManualText.MostInPage:N0}. Split it.", true);
            else if (!IsXhtml && lines.Any(l => l.Kind == LineKind.Video)) (shown, bad) = ("A normal manual can't have videos: they're left out.", true);
            else if (!IsXhtml && lines.Any(l => l.Kind == LineKind.Link)) (shown, bad) = ("A normal manual can't open websites: the address is shown as text.", true);
            else if (lines.Any(l => l.Kind == LineKind.Text && l.Text.StartsWith("[link:", StringComparison.Ordinal))) (shown, bad) = ("A web link isn't written right, so it's shown as text. Write it as [link: https://example.com Text].", true);
            else if (missing.Length > 0) (shown, bad) = ("Missing: " + string.Join(", ", missing), true);
            else if (!IsXhtml && plan is { Keeps: true }) shown = plan.Changed.Count == 0 ? "The original layout" : "The original layout, with the changed text";
            else if (!IsXhtml)
            {
                var height = (int)Math.Ceiling(layoutView.PageHeight);
                (shown, bad) = height > LayoutPage.MostHeight ? ($"{height} px high: longer than the pages of retail manuals ({LayoutPage.MostHeight} px). Better split it.", true) : ($"{height} of at most {LayoutPage.MostHeight} px high", false);
                if (plan is { Why: not "" }) (shown, bad) = ($"Not the original layout any more: {plan.Why}. {shown}", true);
            }
        }
        else if (file is not null && Path.GetExtension(file).ToLowerInvariant() is ".xhtml" or ".html" or ".htm" or ".opf" or ".xml" or ".ncx")
        {
            try
            {
                if (Epub.IsXml(Manual.BookFolder(code), file))
                {
                    Epub.Parse(body.Text);
                    shown = "Well-formed";
                }
                else shown = "HTML, which needn't be well-formed";
            }
            catch (XmlException e) { (shown, bad) = ($"Not well-formed, so the console shows nothing: {e.Message}", true); }
        }
        else if (file is not null && Video.IsVideo(file)) Ui.Fire(ShowVideoAsync(file), this);
        else if (category is not null && text is not null && category.Pages.Count == 0) shown = "A category without pages isn't shown.";
        status.Text = shown;
        status.ForeColor = bad ? Ui.Warning : MainForm.Muted;
        tips.SetToolTip(status, shown);
    }

    private async Task ShowVideoAsync(string of)
    {
        var path = ManualProject.Inside(Manual.BookFolder(code), of);
        string said;
        var bad = false;
        try
        {
            var info = await Work(() => Video.Read(path, closing.Token));
            said = info.Describe();
            if (info.Problem is { } problem) (said, bad) = ($"{said}: {problem}, so the console may not play it properly. Add it again to convert it.", true);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or KeyNotFoundException) { (said, bad) = (ManualText.OneLine(e.Message), true); }
        if (IsDisposed || file != of) return;
        status.Text = said;
        status.ForeColor = bad ? Ui.Warning : MainForm.Muted;
        tips.SetToolTip(status, said);
    }

    private bool PictureIsThere(string picture)
    {
        try { return File.Exists(ManualProject.Inside(Manual.Folder, picture)); }
        catch (InvalidDataException) { return false; }
    }
}
