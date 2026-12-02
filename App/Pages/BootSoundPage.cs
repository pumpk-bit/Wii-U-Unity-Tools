namespace WiiUUnityTools;

/// <summary>Shows and plays the build's boot sound, and makes a new one from any sound file.</summary>
internal sealed class BootSoundPage : UserControl
{
    internal const string Filter = "Sound and video files|*.wav;*.mp3;*.ogg;*.oga;*.opus;*.flac;*.m4a;*.aac;*.ac3;*.wma;*.aif;*.aiff;*.mka;*.mp4;*.mkv;*.webm;*.mov;*.avi;*.btsnd|All files|*.*";

    private readonly UnityGame game;
    private readonly UnityBuild build;
    private readonly SoundConverter converter = new();
    private readonly Waveform currentWave = new() { Empty = "This build has no boot sound" };
    private readonly Waveform newWave = new() { Empty = "Choose a sound or video file, or drop one here", CanChoose = true, CanPick = true };
    private readonly Label currentInfo = Ui.Info();
    private readonly Label fileName = Ui.Info();
    private readonly Label newInfo = Ui.Info();
    private readonly Label message = Ui.Info();
    private readonly Button currentPlay;
    private readonly Button currentSave;
    private readonly Button newPlay;
    private readonly Button newSave;
    private readonly Button put;
    private readonly TextBox start = Ui.NumberField();
    private readonly TextBox length = Ui.NumberField();
    private readonly TextBox fade = Ui.NumberField();
    private readonly TextBox volume = Ui.NumberField();
    private readonly TextBox loop = Ui.NumberField();
    private readonly CheckBox keep = new() { AutoSize = true, ForeColor = MainForm.Ink, Font = new Font("Segoe UI", 8.5f), UseMnemonic = false };
    private readonly ToolTip tips = new() { AutoPopDelay = 20000 };
    private readonly System.Windows.Forms.Timer typing = new() { Interval = 250 };

    private Sound? current;
    private Sound? source;
    private Sound? made;
    private SoundCut? cut;      // what made is, or is about to be
    private bool filling;
    private CancellationTokenSource? loading;
    private CancellationTokenSource? cutting;
    private readonly BackgroundWork working = new();

    private readonly SoundPreview preview;

    public BootSoundPage(UnityGame game, UnityBuild build)
    {
        this.game = game;
        this.build = build;
        Dock = DockStyle.Fill;
        BackColor = MainForm.Canvas;
        AllowDrop = true;
        DragEnter += (_, e) => { if (Ui.Dropped(e) is not null) e.Effect = DragDropEffects.Copy; };
        DragDrop += (_, e) => { if (Ui.Dropped(e) is { } file) Ui.Fire(LoadAsync(file), this); };

        currentPlay = Ui.PlainButton("Play", () => PlayOrStop(currentPlay!, current, currentWave, 0));
        currentSave = Ui.PlainButton("Save as…", () => SaveAs(current));
        newPlay = Ui.PlainButton("Play", () => PlayOrStop(newPlay!, made, newWave, cut?.Start ?? 0));
        newSave = Ui.PlainButton("Save as…", () => SaveAs(made));
        put = MainForm.PrimaryButton("Put in build", 0, 0, (_, _) => Put());
        ChooseFile = OpenDialog;
        BuildLayout();

        foreach (var box in new[] { start, length, fade, volume, loop }) box.TextChanged += (_, _) => { if (!filling) Changed(); };
        newWave.Picked += PickStart;
        newWave.LoopPicked += PickLoop;
        newWave.Trimmed += Trim;
        currentWave.Seeked += frame => Seek(currentPlay!, current, currentWave, 0, frame);
        newWave.Seeked += frame => Seek(newPlay!, made, newWave, cut?.Start ?? 0, frame);
        newWave.EmptyClicked += Choose;
        preview = new SoundPreview(text => Say(text, warn: true));
        typing.Tick += (_, _) => { typing.Stop(); Ui.Fire(CutAsync(), this); };
        ShowKeep();
        ReadCurrent();
        Changed();
        Say($"The build's sound is kept in its {BuildFiles.MetaBackupFolder} folder when it is replaced.");
    }

    internal Action<string> Refuse = text => MessageBox.Show(text, "Boot sound", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private string BuildFile => Path.Combine(build.Folder, "meta", "bootSound.btsnd");
    private string ProjectFolder => Path.Combine(game.Folder, "WiiUMeta");
    private string ProjectFile => Path.Combine(ProjectFolder, "bootSound.btsnd");

    // ------------------------------------------------------------ the sounds

    private void ReadCurrent()
    {
        current = null;
        try
        {
            current = BootSound.Read(File.ReadAllBytes(BuildFile));
            currentInfo.Text = Describe(current);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { currentInfo.Text = "None"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { currentInfo.Text = e.Message; }
        currentInfo.ForeColor = current is null || current.Frames > BootSound.MaxFrames ? Ui.Warning : MainForm.Muted;
        currentWave.Empty = current is null && File.Exists(BuildFile) ? "The boot sound can't be read" : "This build has no boot sound";
        currentWave.Show(current);
        if (current is not null) currentWave.Mark(0, current.Frames, current.Loop);
        currentPlay.Enabled = currentSave.Enabled = current is not null;
    }

    internal async Task LoadAsync(string file)
    {
        loading?.Cancel();
        cutting?.Cancel();
        typing.Stop();
        var token = (loading = new CancellationTokenSource()).Token;
        Say($"Reading {Path.GetFileName(file)}…");
        UseWaitCursor = true;
        // The old sound can't be cut while its file is being replaced.
        SetUsable(false);
        try
        {
            var read = await Work(() => converter.Load(file, token));
            if (token.IsCancellationRequested || IsDisposed) return;
            StopPlaying();
            source = read;
            newWave.Show(read);
            fileName.Text = Path.GetFileName(file);
            tips.SetToolTip(fileName, file);
            filling = true;
            start.Text = Ui.ShowSeconds(0);
            length.Text = Ui.ShowSeconds(Math.Min(read.Frames, BootSound.MaxFrames) / (double)Sound.Rate);
            fade.Text = Ui.ShowSeconds(0);
            volume.Text = "100";
            loop.Text = Ui.ShowSeconds(read.Loop < BootSound.MaxFrames ? read.Loop / (double)Sound.Rate : 0);
            filling = false;
            Say(read.Seconds >= SoundConverter.MaxSeconds ? $"Only the first {SoundConverter.MaxSeconds / 60} minutes were read. Drag the blue part or its edges to choose it; right-click for more."
                : read.Frames > BootSound.MaxFrames ? $"It is longer than {BootSound.MaxSeconds} seconds. Drag the blue part or its edges to choose it; right-click for more." : "");
        }
        catch (OperationCanceledException) { return; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or OutOfMemoryException)
        {
            if (token.IsCancellationRequested || IsDisposed) return;
            Say("");
            Refuse($"{Path.GetFileName(file)}\n\n{e.Message}");
        }
        finally { if (!IsDisposed && loading?.Token == token) UseWaitCursor = false; }
        Changed();
        typing.Stop();
        await CutAsync();
    }

    /// <summary>Something was typed: the new sound no longer fits it.</summary>
    private void Changed()
    {
        if (preview.IsPlayingOn(newWave)) StopPlaying();
        typing.Stop();
        cutting?.Cancel();
        made = null;
        cut = null;
        SetUsable(source is not null);
        var problem = source is null ? "" : Typed();
        newInfo.Text = problem;
        newInfo.ForeColor = Ui.Warning;
        if (cut is null) return;
        newWave.Mark(cut.Start, cut.Frames, cut.Start + cut.Loop);
        typing.Start();
    }

    private void SetUsable(bool usable)
    {
        newPlay.Enabled = newSave.Enabled = put.Enabled = usable && made is not null;
        newWave.CanPick = usable;
        foreach (var box in new[] { start, length, fade, volume, loop }) box.Enabled = usable;
    }

    private string Typed()
    {
        var whole = source!;
        if (Ui.ParseFrames(start) is not { } from || from >= whole.Frames) return $"The start must be before {Ui.ShowSeconds(whole.Seconds)} s.";
        if (Ui.ParseFrames(length) is not { } asked || asked < 1 || asked > BootSound.MaxFrames) return $"The length must be at most {BootSound.MaxSeconds} s.";
        // A length that goes past the end means: up to the end.
        var frames = Math.Min(asked, whole.Frames - from);
        if (Ui.ParseFrames(fade) is not { } fading || fading > frames) return "The fade-out must not be longer than the sound.";
        if (Ui.ParseNumber(volume) is not { } percent || percent > 1000) return "The volume must be 0 to 1000 %.";
        if (Ui.ParseFrames(loop) is not { } again || again >= frames) return "The loop must start before the sound's end.";
        cut = new SoundCut(from, frames, fading, percent / 100, again);
        return "";
    }

    private async Task CutAsync()
    {
        if (cut is not { } wanted || source is not { } whole) return;
        cutting?.Cancel();
        var token = (cutting = new CancellationTokenSource()).Token;
        try
        {
            var result = await Work(() => converter.Cut(wanted, token));
            if (token.IsCancellationRequested || IsDisposed) return;
            made = result;
            var loud = whole.Samples.AsSpan(wanted.Start * 2, wanted.Frames * 2);
            var peak = 0;
            foreach (var sample in loud) peak = Math.Max(peak, Math.Abs((int)sample));
            var clipped = wanted.Volume > 1 && peak * wanted.Volume > 32768;
            newInfo.Text = Describe(made) + (clipped ? "  ·  Too loud: the peaks are cut off" : "");
            newInfo.ForeColor = clipped ? Ui.Warning : MainForm.Muted;
            SetUsable(true);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (token.IsCancellationRequested || IsDisposed) return;
            newInfo.Text = e.Message.ReplaceLineEndings(" ");
            newInfo.ForeColor = Ui.Warning;
        }
    }

    // The temporary folder is only deleted after the last one.
    private Task<T> Work<T>(Func<T> job) => working.Run(job);

    /// <summary>An edge of the chosen part was dragged. The loop stays where it is in the sound while it's inside.</summary>
    private void Trim(int from, int to, bool startMoved)
    {
        if (source is null) return;
        const int least = Sound.Rate / 10;
        from = Math.Clamp(from, 0, Math.Max(0, source.Frames - least));
        to = Math.Clamp(to, Math.Min(source.Frames, from + least), source.Frames);
        if (to - from > BootSound.MaxFrames) { if (startMoved) from = to - BootSound.MaxFrames; else to = from + BootSound.MaxFrames; }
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

        loop.Text = Ui.ShowSeconds((frame - from) / (double)Sound.Rate);
        filling = false;
        Changed();
    }

    private void PickStart(int frame)
    {
        if (source is null) return;
        // The chosen part keeps its length, as far as there is sound.
        var asked = Ui.ParseFrames(length) is { } typed and > 0 ? Math.Min(Math.Min(typed, BootSound.MaxFrames), source.Frames) : Math.Min(source.Frames, BootSound.MaxFrames);
        filling = true;
        start.Text = Ui.ShowSeconds(Math.Min(frame, source.Frames - asked) / (double)Sound.Rate);
        length.Text = Ui.ShowSeconds(asked / (double)Sound.Rate);
        filling = false;
        Changed();
    }

    private static string Describe(Sound sound) =>
        $"{Ui.ShowSeconds(sound.Seconds)} s" + (sound.Frames > BootSound.MaxFrames ? $", longer than {BootSound.MaxSeconds} s" : "")
        + (sound.Loop == 0 ? "  ·  loops from the beginning" : $"  ·  loops from {Ui.ShowSeconds(sound.Loop / (double)Sound.Rate)} s")
        // Max of an empty file's samples would throw.
        + $"  ·  peak {(sound.Samples.Length == 0 ? 0 : sound.Samples.Max(s => Math.Abs((int)s))) / 32768.0:P0}";

    // ------------------------------------------------------------ playing

    private static SoundPreview.Playable? Playable(Sound? sound) =>
        sound is null ? null : new(sound.Frames, Sound.Rate, sound.Loop, from => BootSound.Wav(sound, repeat: true, from: from));

    private void Seek(Button button, Sound? sound, Waveform wave, int offset, int frame) => preview.Seek(button, Playable(sound), wave, offset, 1, frame);

    private void PlayOrStop(Button button, Sound? sound, Waveform wave, int offset) => preview.PlayOrStop(button, Playable(sound), wave, offset, 1);

    private void StopPlaying() => preview.Stop();

    // ------------------------------------------------------------ saving

    private void Put()
    {
        if (made is null) return;
        var data = BootSound.Write(made);
        var backup = new BuildBackup(build.Folder);
        try
        {
            var text = BuildFiles.Replace(build.Folder, BuildFile, data, backup: backup) ? "Saved in the build. Make a new image to use it." : "The build already has this sound.";
            if (keep is { Checked: true, Enabled: true })
            {
                Directory.CreateDirectory(ProjectFolder);
                BuildFiles.Replace(build.Folder, ProjectFile, data, "WiiUMeta", backup);
                text += " Also saved in the Unity project.";
            }
            Say(text);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Refuse(e.Message);
        }
        StopPlaying();
        ReadCurrent();
    }

    private void SaveAs(Sound? sound)
    {
        if (sound is null) return;
        using var dialog = new SaveFileDialog { Filter = "Boot sound|*.btsnd|WAV|*.wav", FileName = "bootSound", AddExtension = true };
        if (dialog.ShowDialog(this) == DialogResult.OK) SaveTo(sound, dialog.FileName);
    }

    internal void SaveTo(Sound sound, string file)
    {
        try
        {
            File.WriteAllBytes(file, Path.GetExtension(file).Equals(".wav", StringComparison.OrdinalIgnoreCase) ? BootSound.Wav(sound, repeat: false) : BootSound.Write(sound));
            Say($"Saved {Path.GetFileName(file)}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Refuse(e.Message); }
        if (Path.GetFullPath(file).Equals(Path.GetFullPath(BuildFile), StringComparison.OrdinalIgnoreCase)) ReadCurrent();
    }

    // The project's WiiUMetaFiles.cs copies it into each new build, but prefers a bootSound.wav.
    private void ShowKeep()
    {
        keep.Visible = File.Exists(Path.Combine(game.Folder, "Assets", "Editor", "WiiUMetaFiles.cs"));
        var wav = File.Exists(Path.Combine(ProjectFolder, "bootSound.wav"));
        keep.Enabled = !wav;
        keep.Text = wav ? "New builds use the bootSound.wav in the Unity project's WiiUMeta" : "Also for new builds (WiiUMeta in the Unity project)";
    }

    private void Choose() => ChooseFile();

    internal Action ChooseFile;

    private void OpenDialog()
    {
        using var dialog = new OpenFileDialog { Filter = Filter, Title = "Choose a sound" };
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
        var layout = Ui.Table((SizeType.Percent, 38), (SizeType.Percent, 62), (SizeType.Absolute, 56));

        var top = Ui.Card((SizeType.AutoSize, 0), (SizeType.Percent, 100));
        top.Margin = new Padding(0, 0, 0, 10);
        top.Controls.Add(Ui.Row("In this build", currentInfo, currentPlay, currentSave), 0, 0);
        top.Controls.Add(currentWave, 0, 1);

        var bottom = Ui.Card((SizeType.AutoSize, 0), (SizeType.Percent, 100), (SizeType.AutoSize, 0), (SizeType.Absolute, 24));
        var choose = Ui.PlainButton("Choose file…", Choose);
        tips.SetToolTip(choose, "Any sound file ffmpeg reads, or a video's sound, or a .btsnd. It is made 48 kHz stereo.");
        bottom.Controls.Add(Ui.Row("New sound", fileName, choose, newPlay, newSave), 0, 0);
        bottom.Controls.Add(newWave, 0, 1);
        var fields = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = Padding.Empty };
        foreach (var (name, box, unit) in new[] { ("Start", start, "s"), ("Length", length, "s"), ("Fade out", fade, "s"), ("Volume", volume, "%"), ("Loop from", loop, "s") })
        {
            // Together, so that a narrow window doesn't part them.
            var field = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 14, 0) };
            field.Controls.Add(new Label { Text = name, AutoSize = true, ForeColor = MainForm.Muted, Margin = new Padding(0, 6, 4, 0) });
            field.Controls.Add(box);
            field.Controls.Add(new Label { Text = unit, AutoSize = true, ForeColor = MainForm.Muted, Margin = new Padding(0, 6, 0, 0) });
            fields.Controls.Add(field);
        }
        tips.SetToolTip(loop, "Where the sound jumps back to when it reaches its end, for as long as the title loads. Counted from the new sound's start. Or double-click the picture where it should be, or drag its line.");
        tips.SetToolTip(start, "Where in the file the boot sound begins, in seconds. Or drag the blue part of the picture; right-click it for more.");
        tips.SetToolTip(length, $"At most {BootSound.MaxSeconds} s, the SDK's limit for bootSound.btsnd. Or drag the blue part's edges.");
        tips.SetToolTip(fade, "Seconds at the end in which the sound gets quieter, down to silence. 0 for none.");
        tips.SetToolTip(volume, "100 % keeps it as it is. Above 100 % can cut off the loudest parts, which the line below then says.");
        tips.SetToolTip(currentPlay, "Plays the build's boot sound, with the looped part once more. Click the picture to play from there.");
        tips.SetToolTip(newPlay, "Plays the new sound, with the looped part once more. Right-click the picture to play from a point.");
        tips.SetToolTip(currentSave, "Saves the build's boot sound as a .btsnd, or as a .wav to listen to");
        tips.SetToolTip(newSave, "Saves the new sound as a .btsnd, or as a .wav, without putting it in the build");
        tips.SetToolTip(put, $"Writes the new sound to the build's bootSound.btsnd (in meta); the old one is kept in {BuildFiles.MetaBackupFolder}. Make a new image to hear it on the console.");
        tips.SetToolTip(keep, "Also puts it in the Unity project's WiiUMeta folder, which the project's WiiUMetaFiles.cs copies into each new build");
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
            cutting?.Cancel();
            preview.Dispose();
            typing.Dispose();
            tips.Dispose();
            working.WhenIdle(converter.Dispose);
        }
        base.Dispose(disposing);
    }
}
