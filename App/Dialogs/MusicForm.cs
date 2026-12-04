using System.Diagnostics;
using System.Globalization;
using System.Media;

namespace WiiUUnityTools;

/// <summary>Shows and plays an XHTML manual's background music, and makes a new one from any sound file.</summary>
internal sealed class MusicForm : Form
{
    /// <summary>About as loud as the music of Paper Mario: Color Splash's manual, on average (RMS).</summary>
    private const double Loudness = 0.042;

    private readonly string file;
    private readonly SoundConverter converter = new();
    private readonly Waveform currentWave = new() { Empty = "This manual has no music" };
    private readonly Waveform newWave = new() { Empty = "Choose a sound or video file, or drop one here", CanChoose = true, CanPick = true };
    private readonly Label currentInfo = Ui.Info();
    private readonly Label fileName = Ui.Info();
    private readonly Label newInfo = Ui.Info();
    private readonly Label message = Ui.Info();
    private readonly Button currentPlay;
    private readonly Button currentSave;
    private readonly Button remove;
    private readonly Button newPlay;
    private readonly Button use;
    private readonly TextBox start = Ui.NumberField();
    private readonly TextBox length = Ui.NumberField();
    private readonly TextBox fade = Ui.NumberField();
    private readonly TextBox volume = Ui.NumberField();
    private readonly TextBox loop = Ui.NumberField();
    private readonly CheckBox loops = new() { Text = "Loop from", Checked = true, AutoSize = true, ForeColor = MainForm.Muted, Margin = new Padding(0, 5, 2, 0) };
    private readonly ToolTip tips = new() { AutoPopDelay = 20000 };
    private readonly System.Windows.Forms.Timer typing = new() { Interval = 250 };
    private readonly CancellationTokenSource closing = new();
    private readonly BackgroundWork working = new();

    private Music? current;
    private Sound? source;
    private Music? made;
    private SoundCut? cut;      // what made is, or is about to be
    private bool filling, encoding;
    private CancellationTokenSource? loading;
    private CancellationTokenSource? cutting;
    private readonly SoundPreview preview;

    /// <param name="file">The manual's bgm.sqsa, which need not be there.</param>
    public MusicForm(string manual, string file)
    {
        this.file = file;
        Text = $"Background music – {manual}";
        Font = new Font("Segoe UI", 9.5f);
        BackColor = MainForm.Canvas;
        ForeColor = MainForm.Ink;
        StartPosition = FormStartPosition.CenterParent;
        Icon = AppLogo.Icon;
        ClientSize = new Size(820, 540);
        MinimumSize = new Size(700, 480);
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        AllowDrop = true;
        DragEnter += (_, e) => { if (Ui.Dropped(e) is not null && !encoding) e.Effect = DragDropEffects.Copy; };
        DragDrop += (_, e) => { if (Ui.Dropped(e) is { } dropped && !encoding) Ui.Fire(LoadAsync(dropped), this); };

        currentPlay = Ui.PlainButton("Play", () => PlayOrStop(currentPlay!, current, currentWave, 0, 1));
        currentSave = Ui.PlainButton("Save as WAV…", SaveAs);
        remove = Ui.PlainButton("Remove", Remove);
        newPlay = Ui.PlainButton("Play", () => PlayOrStop(newPlay!, made, newWave, cut?.Start ?? 0, Sound.Rate / (double)Bgm.Rate));
        use = MainForm.PrimaryButton("Use this music", 0, 0, (_, _) => Ui.Fire(UseAsync(), this));
        ChooseFile = OpenDialog;
        BuildLayout();

        foreach (var box in new[] { start, length, fade, volume, loop }) box.TextChanged += (_, _) => { if (!filling) Changed(); };
        loops.CheckedChanged += (_, _) => { if (!filling) Changed(); };
        newWave.Picked += PickStart;
        newWave.LoopPicked += PickLoop;
        newWave.Trimmed += Trim;
        currentWave.Seeked += frame => Seek(currentPlay!, current, currentWave, 0, 1, frame);
        newWave.Seeked += frame => Seek(newPlay!, made, newWave, cut?.Start ?? 0, Sound.Rate / (double)Bgm.Rate, frame);
        newWave.EmptyClicked += () => ChooseFile();
        preview = new SoundPreview(text => Say(text, warn: true));
        typing.Tick += (_, _) => { typing.Stop(); Ui.Fire(CutAsync(), this); };
        ReadCurrent();
        Changed();
        Say("It plays while the manual is open, in all languages.");
    }

    // How it asks for a file and shows problems and questions, kept in one place.
    internal Action ChooseFile;
    internal Action<string> Refuse = text => MessageBox.Show(text, "Background music", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    internal Func<string, bool> Confirm = text => MessageBox.Show(text, "Background music", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;

    // ------------------------------------------------------------ the music

    private void ReadCurrent()
    {
        current = null;
        var there = File.Exists(file);
        try
        {
            if (there) current = Bgm.Read(File.ReadAllBytes(file));
            currentInfo.Text = current is null ? "None" : Describe(current, new FileInfo(file).Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { currentInfo.Text = e.Message; }
        currentInfo.ForeColor = there && current is null ? Ui.Warning : MainForm.Muted;
        currentWave.Empty = there ? "The music can't be read" : "This manual has no music";
        currentWave.Show(current is null ? null : new Sound(current.Interleaved(), current.Loop ?? 0));
        if (current is not null) currentWave.Mark(0, current.Frames, current.Loop ?? -1);
        currentPlay.Enabled = currentSave.Enabled = current is not null;
        remove.Enabled = there;
    }

    internal async Task LoadAsync(string path)
    {
        loading?.Cancel();
        cutting?.Cancel();
        typing.Stop();
        var token = (loading = CancellationTokenSource.CreateLinkedTokenSource(closing.Token)).Token;
        Say($"Reading {Path.GetFileName(path)}…");
        UseWaitCursor = true;
        SetUsable(false);
        try
        {
            var read = await Work(() => converter.Load(path, token));
            if (token.IsCancellationRequested || IsDisposed) return;
            StopPlaying();
            source = read;
            newWave.Show(read);
            fileName.Text = Path.GetFileName(path);
            tips.SetToolTip(fileName, path);
            filling = true;
            start.Text = Ui.ShowSeconds(0);
            length.Text = Ui.ShowSeconds(Math.Min(read.Frames, Most) / (double)Sound.Rate);
            fade.Text = Ui.ShowSeconds(0);
            var loud = Math.Sqrt(read.Samples.Sum(s => (double)s * s) / read.Samples.Length) / 32768;
            volume.Text = loud < 0.0005 ? "100" : Math.Clamp(Math.Round(Loudness / loud * 100), 5, 400).ToString(CultureInfo.CurrentCulture);
            loops.Checked = true;
            loop.Text = Ui.ShowSeconds(read.Loop < Most ? read.Loop / (double)Sound.Rate : 0);
            filling = false;
            Say(read.Seconds >= SoundConverter.MaxSeconds ? $"Only the first {SoundConverter.MaxSeconds / 60} minutes were read. Drag the blue part or its edges to choose it; right-click for more."
                : read.Frames > Most ? $"It's longer than {Bgm.MostSeconds} s, the most the console plays. Drag the blue part or its edges to choose it; right-click for more." : "The volume is set so that it's about as loud as a retail manual's music.");
        }
        catch (OperationCanceledException) { return; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or OutOfMemoryException)
        {
            if (token.IsCancellationRequested || IsDisposed) return;
            Say("");
            Refuse($"{Path.GetFileName(path)}\n\n{e.Message}");
        }
        finally { if (!IsDisposed && loading?.Token == token) UseWaitCursor = false; }
        Changed();
        typing.Stop();
        await CutAsync();
    }

    /// <summary>The frames (at 48 kHz) that the largest known file has room for.</summary>
    private const int Most = Bgm.MostSeconds * Sound.Rate;

    private void Changed()
    {
        if (preview.IsPlayingOn(newWave)) StopPlaying();
        typing.Stop();
        cutting?.Cancel();
        made = null;
        cut = null;
        SetUsable(source is not null && !encoding);
        var problem = source is null ? "" : Typed();
        newInfo.Text = problem;
        newInfo.ForeColor = Ui.Warning;
        if (cut is null) return;
        newWave.Mark(cut.Start, cut.Frames, loops.Checked ? cut.Start + cut.Loop : -1);
        typing.Start();
    }

    private void SetUsable(bool usable)
    {
        newPlay.Enabled = use.Enabled = usable && made is not null;
        newWave.CanPick = usable;
        foreach (var box in new[] { start, length, fade, volume }) box.Enabled = usable;
        loops.Enabled = usable;
        loop.Enabled = usable && loops.Checked;
    }

    private string Typed()
    {
        var whole = source!;
        if (Ui.ParseFrames(start) is not { } from || from >= whole.Frames) return $"The start must be before {Ui.ShowSeconds(whole.Seconds)} s.";
        if (Ui.ParseFrames(length) is not { } asked || asked < Sound.Rate) return "The length must be at least 1 s.";
        var frames = Math.Min(asked, whole.Frames - from);
        if (frames > Most) return $"The console plays at most {Bgm.MostSeconds} s of music; longer music stays silent.";
        if (Ui.ParseFrames(fade) is not { } fading || fading > frames) return "The fade-out must not be longer than the music.";
        if (Ui.ParseNumber(volume) is not { } percent || percent > 1000) return "The volume must be 0 to 1000 %.";
        if (Ui.ParseFrames(loop) is not { } again || loops.Checked && again >= frames) return "The loop must start before the music's end.";
        cut = new SoundCut(from, frames, fading, percent / 100, again);
        return "";
    }

    private async Task CutAsync()
    {
        if (cut is not { } wanted || source is not { } whole) return;
        cutting?.Cancel();
        var token = (cutting = CancellationTokenSource.CreateLinkedTokenSource(closing.Token)).Token;
        var again = loops.Checked;
        try
        {
            var result = await Work(() => converter.CutMusic(wanted, Bgm.Rate, again, token));
            if (token.IsCancellationRequested || IsDisposed) return;
            made = result;
            var peak = 0;
            foreach (var sample in whole.Samples.AsSpan(wanted.Start * 2, wanted.Frames * 2)) peak = Math.Max(peak, Math.Abs((int)sample));
            var clipped = wanted.Volume > 1 && peak * wanted.Volume > 32768;
            var size = Bgm.Size(made.Frames);
            newInfo.Text = Describe(made, size) + (clipped ? "  ·  Too loud: the peaks are cut off" : "") + (size > Bgm.MostSize ? $"  ·  Over {Bgm.MostSeconds} s: the console won't play it" : "");
            newInfo.ForeColor = clipped || size > Bgm.MostSize ? Ui.Warning : MainForm.Muted;
            SetUsable(!encoding);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (token.IsCancellationRequested || IsDisposed) return;
            newInfo.Text = e.Message.ReplaceLineEndings(" ");
            newInfo.ForeColor = Ui.Warning;
        }
    }

    private Task<T> Work<T>(Func<T> job) => working.Run(job);

    /// <summary>An edge of the chosen part was dragged. The loop stays where it is in the sound while it's inside.</summary>
    private void Trim(int from, int to, bool startMoved)
    {
        if (source is null) return;
        const int least = Sound.Rate;
        from = Math.Clamp(from, 0, Math.Max(0, source.Frames - least));
        to = Math.Clamp(to, Math.Min(source.Frames, from + least), source.Frames);
        if (to - from > Most) { if (startMoved) from = to - Most; else to = from + Most; }
        var loopAt = (Ui.ParseFrames(start) ?? 0) + (Ui.ParseFrames(loop) ?? 0);
        filling = true;
        start.Text = Ui.ShowSeconds(from / (double)Sound.Rate);
        length.Text = Ui.ShowSeconds((to - from) / (double)Sound.Rate);
        loop.Text = Ui.ShowSeconds((loopAt >= from && loopAt < to ? loopAt - from : 0) / (double)Sound.Rate);
        filling = false;
        Changed();
    }

    private void PickLoop(int frame)
    {
        if (source is null) return;
        if (Ui.ParseFrames(start) is not { } from || Ui.ParseFrames(length) is not { } frames || frame < from || frame >= from + frames)
        {
            Changed();
            newInfo.Text = "The loop must be inside the chosen part.";
            newInfo.ForeColor = Ui.Warning;
            return;
        }
        filling = true;
        loops.Checked = true;
        loop.Text = Ui.ShowSeconds((frame - from) / (double)Sound.Rate);
        filling = false;
        Changed();
    }

    private void PickStart(int frame)
    {
        if (source is null) return;
        var most = Math.Min(source.Frames, Most);
        var asked = Ui.ParseFrames(length) is { } typed and > 0 ? Math.Min(Math.Min(typed, Most), source.Frames) : most;
        filling = true;
        start.Text = Ui.ShowSeconds(Math.Min(frame, source.Frames - asked) / (double)Sound.Rate);
        length.Text = Ui.ShowSeconds(asked / (double)Sound.Rate);
        filling = false;
        Changed();
    }

    private static string Describe(Music music, long size) =>
        $"{Ui.ShowSeconds(music.Seconds)} s" + (music.Loop is not { } from ? "  ·  plays once" : from < music.Rate / 100 ? "  ·  loops from the beginning" : $"  ·  loops from {Ui.ShowSeconds(from / (double)music.Rate)} s") + $"  ·  {Ui.ShowSize(size)}";

    // ------------------------------------------------------------ playing

    private static SoundPreview.Playable? Playable(Music? music) =>
        music is null ? null : new(music.Frames, music.Rate, music.Loop, from => Wav(music, repeat: music.Loop is not null, from));

    /// <param name="scale">Waveform frames for each frame of the music: the waveform is drawn at the boot sound's rate.</param>
    private void Seek(Button button, Music? music, Waveform wave, int offset, double scale, int frame) => preview.Seek(button, Playable(music), wave, offset, scale, frame);

    private void PlayOrStop(Button button, Music? music, Waveform wave, int offset, double scale) => preview.PlayOrStop(button, Playable(music), wave, offset, scale);

    private static byte[] Wav(Music music, bool repeat, int from = 0) => BootSound.Wav(new Sound(music.Interleaved(), music.Loop ?? 0), repeat, music.Rate, from);

    private void StopPlaying() => preview.Stop();

    // ------------------------------------------------------------ saving

    internal async Task UseAsync()
    {
        if (made is not { } music || encoding) return;
        encoding = true;
        SetUsable(false);
        UseWaitCursor = true;
        Say("Converting…");
        try
        {
            var data = await Work(() => Bgm.Write(music, closing.Token));
            if (IsDisposed) return;
            SafeFile.Write(file, data);
            StopPlaying();
            ReadCurrent();
            Say("Saved in the manual. Put the manual in the build to use it.");
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (!IsDisposed) Refuse(e.Message);
        }
        finally
        {
            encoding = false;
            if (!IsDisposed)
            {
                UseWaitCursor = false;
                SetUsable(source is not null);
            }
        }
    }

    internal void Remove()
    {
        if (!Confirm("Move the manual's music to the Recycle Bin?")) return;
        StopPlaying();
        try { ManualProject.Recycle(file); }
        catch (OperationCanceledException) { return; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Refuse(e.Message);
            return;
        }
        ReadCurrent();
        Say("The manual has no music now.");
    }

    private void SaveAs()
    {
        if (current is null) return;
        using var dialog = new SaveFileDialog { Filter = "WAV|*.wav", FileName = "bgm", AddExtension = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            File.WriteAllBytes(dialog.FileName, Wav(current, repeat: false));
            Say($"Saved {Path.GetFileName(dialog.FileName)}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Refuse(e.Message); }
    }

    private void OpenDialog()
    {
        using var dialog = new OpenFileDialog { Filter = BootSoundPage.Filter, Title = "Choose the music" };
        if (dialog.ShowDialog(this) == DialogResult.OK) Ui.Fire(LoadAsync(dialog.FileName), this);
    }

    private void Say(string text, bool warn = false)
    {
        message.Text = text;
        message.ForeColor = warn ? Ui.Warning : MainForm.Muted;
    }

    // ------------------------------------------------------------ the layout

    private void BuildLayout()
    {
        var layout = Ui.Table((SizeType.Percent, 40), (SizeType.Percent, 60), (SizeType.Absolute, 52));
        layout.Padding = new Padding(14, 14, 14, 4);

        var top = Ui.Card((SizeType.AutoSize, 0), (SizeType.Percent, 100));
        top.Margin = new Padding(0, 0, 0, 10);
        top.Controls.Add(Ui.Row("In this manual", currentInfo, currentPlay, currentSave, remove), 0, 0);
        top.Controls.Add(currentWave, 0, 1);

        var bottom = Ui.Card((SizeType.AutoSize, 0), (SizeType.Percent, 100), (SizeType.AutoSize, 0), (SizeType.Absolute, 24));
        var choose = Ui.PlainButton("Choose file…", () => ChooseFile());
        tips.SetToolTip(choose, "Any sound file ffmpeg reads, or a video's sound. Or drop one on this window.");
        bottom.Controls.Add(Ui.Row("New music", fileName, choose, newPlay), 0, 0);
        bottom.Controls.Add(newWave, 0, 1);
        var fields = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = Padding.Empty };
        foreach (var (name, box, unit) in new (Control, TextBox, string)[] { (Named("Start"), start, "s"), (Named("Length"), length, "s"), (Named("Fade out"), fade, "s"), (Named("Volume"), volume, "%"), (loops, loop, "s") })
        {
            var field = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 14, 0) };
            field.Controls.AddRange([name, box, new Label { Text = unit, AutoSize = true, ForeColor = MainForm.Muted, Margin = new Padding(0, 6, 0, 0) }]);
            fields.Controls.Add(field);
        }
        tips.SetToolTip(loops, "Whether the music goes on from there when it ends. Counted from the new music's start. Or double-click the picture where it should be, or drag its line.");
        tips.SetToolTip(loop, "Where the loop begins, in seconds from the new music's start");
        tips.SetToolTip(start, "Where in the file the music begins, in seconds. Or drag the blue part of the picture; right-click it for more.");
        tips.SetToolTip(length, $"At least 1 s and at most {Bgm.MostSeconds} s: the console plays no longer music, it stays silent. Or drag the blue part's edges.");
        tips.SetToolTip(fade, "Seconds at the end in which the music gets quieter, down to silence. 0 for none.");
        tips.SetToolTip(volume, "Set by itself to about as loud as a retail manual's music. Above 100 % can cut off the loudest parts.");
        tips.SetToolTip(currentPlay, "Plays the manual's music, with the looped part once more");
        tips.SetToolTip(newPlay, "Plays the new music, with the looped part once more");
        tips.SetToolTip(currentSave, "Saves the manual's music as a WAV file");
        tips.SetToolTip(remove, "Moves the manual's music to the Recycle Bin; the manual then has none");
        tips.SetToolTip(use, "Converts the new music and saves it in the manual (bgm.sqsa). Put the manual in the build to hear it on the console.");
        bottom.Controls.Add(fields, 0, 2);
        bottom.Controls.Add(newInfo, 0, 3);

        var ends = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        ends.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        ends.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        ends.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        use.Anchor = AnchorStyles.Right;
        use.Margin = new Padding(12, 0, 0, 0);
        ends.Controls.Add(message, 0, 0);
        ends.Controls.Add(use, 1, 0);

        layout.Controls.Add(top, 0, 0);
        layout.Controls.Add(bottom, 0, 1);
        layout.Controls.Add(ends, 0, 2);
        Controls.Add(layout);
    }

    private static Label Named(string name) => new() { Text = name, AutoSize = true, ForeColor = MainForm.Muted, Margin = new Padding(0, 6, 4, 0) };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            closing.Cancel();
            preview.Dispose();
            typing.Dispose();
            tips.Dispose();
            working.WhenIdle(converter.Dispose);
        }
        base.Dispose(disposing);
    }
}
