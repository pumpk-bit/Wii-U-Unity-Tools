using System.Globalization;

namespace WiiUUnityTools;

/// <summary>
/// Shows and plays the build's boot movie, which the Wii U Menu plays at the top of the GamePad while the game starts,
/// and makes a new one from any video, within what the Wii U Menu takes (see <see cref="BootMovie"/>).
/// </summary>
internal sealed class BootMoviePage : UserControl
{
    private readonly UnityBuild build;
    private readonly TempFolder temp = new();
    private readonly BackgroundWork working = new();

    private readonly MoviePlayer currentPlayer = new() { Dock = DockStyle.Fill, Empty = "This build has no boot movie", Margin = new Padding(0, 6, 0, 0) };
    private readonly MoviePlayer newPlayer = new() { Dock = DockStyle.Fill, Empty = "Choose a video, or drop one here", Margin = new Padding(0, 6, 0, 6) };
    private readonly Label currentInfo = Ui.Info();
    private readonly Label fileName = Ui.Info();
    private readonly Label newInfo = Ui.Info();
    private readonly Label message = Ui.Info();
    private readonly TextBox start = Ui.NumberField();
    private readonly TextBox length = Ui.NumberField();
    private readonly CheckBox fill = new() { Text = "Fill and crop", AutoSize = true, ForeColor = MainForm.Ink, Margin = new Padding(0, 5, 14, 0) };
    // Nothing to keep for new builds: the project's WiiUMetaFiles.cs doesn't copy the movie.
    private readonly CheckBox keep = new() { Visible = false };
    private readonly Button currentSave, newSave, put;
    private readonly ToolTip tips = new() { AutoPopDelay = 20000 };
    private readonly System.Windows.Forms.Timer typing = new() { Interval = 600 };

    private byte[]? made;
    private string? madeFile;       // made, for the player
    private string? currentFile;    // a copy of the build's, for the player
    private string? video;          // the chosen video
    private double videoSeconds;
    private bool filling;
    private CancellationTokenSource? loading, converting, reading;

    public BootMoviePage(UnityGame game, UnityBuild build)
    {
        _ = game;
        this.build = build;
        Dock = DockStyle.Fill;
        BackColor = MainForm.Canvas;
        AllowDrop = true;
        DragEnter += (_, e) => { if (Ui.Dropped(e) is not null) e.Effect = DragDropEffects.Copy; };
        DragDrop += (_, e) => { if (Ui.Dropped(e) is { } file) Ui.Fire(LoadAsync(file), this); };

        currentSave = Ui.PlainButton("Save as…", SaveCurrentAs);
        newSave = Ui.PlainButton("Save as…", () => SaveAs(made));
        put = MainForm.PrimaryButton("Put in build", 0, 0, (_, _) => Put());
        newPlayer.MouseClick += (_, _) => { if (video is null) Choose(); };
        foreach (var box in new[] { start, length }) box.TextChanged += (_, _) => { if (!filling) Changed(); };
        fill.CheckedChanged += (_, _) => Changed();
        typing.Tick += (_, _) => { typing.Stop(); Ui.Fire(ConvertAsync(), this); };
        tips.SetToolTip(length, $"At most {BootMovie.MostSeconds} s. The game only starts when the movie is over, so short is better; longer ones also look rougher, as all must fit in {BootMovie.MostBytes:N0} bytes.");
        tips.SetToolTip(fill, "The picture covers the movie and what is too much is cut off; otherwise the whole picture, with black around it");
        tips.SetToolTip(start, "Where in the video the boot movie begins, in seconds");
        tips.SetToolTip(currentSave, "Saves the build's bootMovie.h264 to a file of your choice");
        tips.SetToolTip(newSave, "Saves the converted movie as an .h264 file, without putting it in the build");
        tips.SetToolTip(put, $"Writes the new movie to the build's bootMovie.h264 (in meta); the old one is kept in {BuildFiles.MetaBackupFolder}. Make a new image to see it on the console.");
        tips.SetToolTip(currentPlayer, "Click to play or pause. The Wii U Menu shows it at the top of the GamePad while the game starts; the boot sound plays with it.");
        tips.SetToolTip(newPlayer, $"Click to choose a video, or drop one here. It is made {BootMovie.Width} × {BootMovie.Height} at 29.97 frames a second, without sound.");
        BuildLayout();
        SetUsable();
        Ui.Fire(ReadCurrentAsync(), this);
        Say($"The Wii U Menu takes a {BootMovie.Width} × {BootMovie.Height} movie of at most {BootMovie.MostBytes:N0} bytes. The build's movie is kept in {BuildFiles.MetaBackupFolder} when it is replaced.");
    }

    internal Action<string> Refuse = text => MessageBox.Show(text, "Boot movie", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private string BuildFile => Path.Combine(build.Folder, "meta", "bootMovie.h264");

    // ------------------------------------------------------------ the build's

    private async Task ReadCurrentAsync()
    {
        reading?.Cancel();
        var token = (reading = new CancellationTokenSource()).Token;
        // The player reads it while it plays: a copy, so the build's can be replaced.
        var copy = temp.NewFile(".h264");
        var (info, text) = await Work<(MovieInfo?, string)>(() =>
        {
            try
            {
                if (!File.Exists(BuildFile)) return (null, "None");
                File.Copy(BuildFile, copy, overwrite: true);
                var movie = BootMovie.Read(copy, token);
                return (movie, movie.Describe() + ((movie.Problem ?? movie.Note) is { } why ? $"; {why}" : ""));
            }
            catch (OperationCanceledException) { return (null, ""); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { return (null, e.Message.ReplaceLineEndings(" ")); }
        });
        if (token.IsCancellationRequested || IsDisposed)
        {
            TempFolder.Delete(copy);
            return;
        }
        // The copy before is let go first, so that it can be deleted.
        currentPlayer.Show(null, null);
        if (currentFile is not null) TempFolder.Delete(currentFile);
        currentFile = copy;
        currentPlayer.Show(info is null ? null : copy, info);
        currentInfo.Text = text;
        currentInfo.ForeColor = info is null && text != "None" || info?.Problem is not null ? Ui.Warning : MainForm.Muted;
        currentSave.Enabled = File.Exists(BuildFile);
    }

    // ------------------------------------------------------------ a new movie

    internal async Task LoadAsync(string file)
    {
        loading?.Cancel();
        converting?.Cancel();
        typing.Stop();
        var token = (loading = new CancellationTokenSource()).Token;
        Say($"Reading {Path.GetFileName(file)}…");
        try
        {
            var seconds = await Work(() => Path.GetExtension(file).Equals(".h264", StringComparison.OrdinalIgnoreCase)
                ? BootMovie.Read(file, token).Seconds
                : Video.Read(file, token).Seconds);
            if (token.IsCancellationRequested || IsDisposed) return;
            video = file;
            videoSeconds = seconds;
            fileName.Text = $"{Path.GetFileName(file)}  ·  {Number(seconds)} s";
            tips.SetToolTip(fileName, file);
            filling = true;
            start.Text = Number(0);
            length.Text = Number(Math.Min(seconds > 0 ? seconds : 5, 5));
            filling = false;
            Say(seconds > 5 ? "The first 5 seconds are used: set the start and length. A longer movie makes the game start later." : "");
        }
        catch (OperationCanceledException) { return; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            if (token.IsCancellationRequested || IsDisposed) return;
            Say("");
            Refuse($"{Path.GetFileName(file)}\n\n{e.Message}");
            return;
        }
        Changed();
        typing.Stop();
        await ConvertAsync();
    }

    /// <summary>Something was typed: the new movie no longer fits it.</summary>
    private void Changed()
    {
        converting?.Cancel();
        made = null;
        newPlayer.Show(null, null);
        SetUsable();
        if (video is null) return;
        if (Typed() is { } problem)
        {
            newInfo.Text = problem;
            newInfo.ForeColor = Ui.Warning;
            return;
        }
        newInfo.Text = "";
        typing.Stop();
        typing.Start();
    }

    private string? Typed() =>
        Ui.ParseNumber(start) is not { } from || videoSeconds > 0 && from >= videoSeconds ? $"The start must be before {Number(videoSeconds)} s." :
        Ui.ParseNumber(length) is not { } seconds || seconds < 0.1 || seconds > BootMovie.MostSeconds ? $"The length must be from 0.1 to {BootMovie.MostSeconds} s." :
        null;

    private async Task ConvertAsync()
    {
        if (video is not { } file || Typed() is not null) return;
        converting?.Cancel();
        var token = (converting = new CancellationTokenSource()).Token;
        var from = Ui.ParseNumber(start)!.Value;
        var seconds = Ui.ParseNumber(length)!.Value;
        if (videoSeconds > 0) seconds = Math.Min(seconds, videoSeconds - from);
        var crop = fill.Checked;
        newInfo.Text = "Converting…";
        newInfo.ForeColor = MainForm.Muted;
        try
        {
            var (data, at, info) = await Work(() =>
            {
                var result = BootMovie.Convert(file, from, seconds, crop, temp, token);
                var to = temp.NewFile(".h264");
                File.WriteAllBytes(to, result);
                return (result, to, BootMovie.Read(to, token));
            });
            if (token.IsCancellationRequested || IsDisposed) return;
            newPlayer.Show(null, null);
            if (madeFile is not null) TempFolder.Delete(madeFile);
            madeFile = at;
            made = info.Problem is null ? data : null;
            newPlayer.Show(at, info);
            newInfo.Text = info.Describe() + ((info.Problem ?? info.Note) is { } why ? $"; {why}" : "");
            newInfo.ForeColor = info.Problem is null ? MainForm.Muted : Ui.Warning;
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            if (token.IsCancellationRequested || IsDisposed) return;
            newInfo.Text = e.Message.ReplaceLineEndings(" ");
            newInfo.ForeColor = Ui.Warning;
        }
        SetUsable();
    }

    private void SetUsable()
    {
        newSave.Enabled = put.Enabled = made is not null;
        start.Enabled = length.Enabled = fill.Enabled = video is not null;
    }

    // ------------------------------------------------------------ saving

    private void Put()
    {
        if (made is null) return;
        currentPlayer.Stop();
        try
        {
            Say(BuildFiles.Replace(build.Folder, BuildFile, made) ? "Saved in the build. Make a new image to use it." : "The build already has this movie.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Refuse(e.Message); }
        Ui.Fire(ReadCurrentAsync(), this);
    }

    private void SaveCurrentAs()
    {
        byte[] data;
        // The file can have gone, or be in use, since the page read it.
        try { data = File.ReadAllBytes(BuildFile); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Refuse(e.Message);
            return;
        }
        SaveAs(data);
    }

    private void SaveAs(byte[]? data)
    {
        if (data is null) return;
        using var dialog = new SaveFileDialog { Filter = "Boot movie|*.h264", FileName = "bootMovie", AddExtension = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            File.WriteAllBytes(dialog.FileName, data);
            Say($"Saved {Path.GetFileName(dialog.FileName)}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Refuse(e.Message); }
    }

    private void Choose()
    {
        using var dialog = new OpenFileDialog { Filter = Video.Filter.Replace("*.ogv", "*.ogv;*.gif;*.h264"), Title = "Choose a video" };
        if (dialog.ShowDialog(this) == DialogResult.OK) Ui.Fire(LoadAsync(dialog.FileName), this);
    }

    private Task<T> Work<T>(Func<T> job) => working.Run(job);

    private void Say(string text)
    {
        message.Text = text;
        message.ForeColor = MainForm.Muted;
    }

    private static string Number(double seconds) => seconds.ToString("0.###", CultureInfo.CurrentCulture);

    // ------------------------------------------------------------ the layout

    private void BuildLayout()
    {
        var layout = Ui.Table((SizeType.Percent, 42), (SizeType.Percent, 58), (SizeType.Absolute, 56));

        var top = Ui.Card((SizeType.AutoSize, 0), (SizeType.Percent, 100));
        top.Margin = new Padding(0, 0, 0, 10);
        top.Controls.Add(Ui.Row("In this build", currentInfo, currentSave), 0, 0);
        top.Controls.Add(currentPlayer, 0, 1);

        var bottom = Ui.Card((SizeType.AutoSize, 0), (SizeType.Percent, 100), (SizeType.AutoSize, 0), (SizeType.Absolute, 24));
        var choose = Ui.PlainButton("Choose file…", Choose);
        tips.SetToolTip(choose, "Any video ffmpeg reads, or a GIF or .h264. Only the picture is used, not the sound.");
        bottom.Controls.Add(Ui.Row("New movie", fileName, choose, newSave), 0, 0);
        bottom.Controls.Add(newPlayer, 0, 1);
        var fields = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = Padding.Empty };
        foreach (var (name, box) in new[] { ("Start", start), ("Length", length) })
        {
            // Together, so that a narrow window doesn't part them.
            var field = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 14, 0) };
            field.Controls.Add(new Label { Text = name, AutoSize = true, ForeColor = MainForm.Muted, Margin = new Padding(0, 6, 4, 0) });
            field.Controls.Add(box);
            field.Controls.Add(new Label { Text = "s", AutoSize = true, ForeColor = MainForm.Muted, Margin = new Padding(0, 6, 0, 0) });
            fields.Controls.Add(field);
        }
        fields.Controls.Add(fill);
        bottom.Controls.Add(fields, 0, 2);
        bottom.Controls.Add(newInfo, 0, 3);

        layout.Controls.Add(top, 0, 0);
        layout.Controls.Add(bottom, 0, 1);
        layout.Controls.Add(Ui.Bottom(keep, message, put), 0, 2);
        Controls.Add(layout);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            loading?.Cancel();
            converting?.Cancel();
            reading?.Cancel();
            currentPlayer.Stop();
            newPlayer.Stop();
            typing.Dispose();
            tips.Dispose();
            working.WhenIdle(temp.Dispose);
        }
        base.Dispose(disposing);
    }
}
