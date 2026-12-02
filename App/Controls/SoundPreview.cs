using System.Diagnostics;
using System.Media;

namespace WiiUUnityTools;

/// <summary>
/// Plays a sound with a Play button and shows where it is on its waveform: for the Boot Sound page and the manual's
/// music. A looped sound plays its loop once more, to hear how it goes on. One sound plays at a time.
/// </summary>
internal sealed class SoundPreview : IDisposable
{
    /// <summary>A sound to play: its length and loop start in frames, and its WAV from a frame on.</summary>
    public sealed record Playable(int Frames, int Rate, int? Loop, Func<int, byte[]> Wav);

    private readonly Action<string> warn;
    private readonly System.Windows.Forms.Timer position = new() { Interval = 40 };
    private readonly Stopwatch clock = new();
    private SoundPlayer? player;
    // What is playing, where it is drawn (from Offset, Scale waveform frames for each of its frames), and which button plays it.
    private (Playable Sound, Waveform Wave, int Offset, double Scale, Button Button)? playing;
    private int playedFrom;     // the frame of the sound the playing started at

    public SoundPreview(Action<string> warn)
    {
        this.warn = warn;
        position.Tick += (_, _) => ShowPosition();
    }

    public bool IsPlayingOn(Waveform wave) => playing is { } p && p.Wave == wave;

    /// <summary>Plays from where the waveform was clicked.</summary>
    public void Seek(Button button, Playable? sound, Waveform wave, int offset, double scale, int frame)
    {
        if (sound is null) return;
        var at = (int)((frame - offset) / scale);
        if (at < 0 || at >= sound.Frames) return;
        PlayOrStop(button, sound, wave, offset, scale, at, seek: true);
    }

    /// <summary>The button's click: stops what plays, and plays this unless it was what played.</summary>
    public void PlayOrStop(Button button, Playable? sound, Waveform wave, int offset, double scale, int from = 0, bool seek = false)
    {
        var was = playing?.Button;
        Stop();
        if (was == button && !seek || sound is null || !button.Enabled) return;
        try
        {
            player = new SoundPlayer(new MemoryStream(sound.Wav(from)));
            player.Play();
        }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException)
        {
            Stop();
            warn(e.Message);
            return;
        }
        playing = (sound, wave, offset, scale, button);
        playedFrom = from;
        button.Text = "Stop";
        clock.Restart();
        position.Start();
    }

    private void ShowPosition()
    {
        if (playing is not { } p) return;
        var frame = playedFrom + (int)(clock.Elapsed.TotalSeconds * p.Sound.Rate);
        // The loop, once more.
        if (frame >= (p.Sound.Loop is { } loop ? p.Sound.Frames * 2L - loop : p.Sound.Frames)) Stop();
        else p.Wave.Play(p.Offset + (int)((frame < p.Sound.Frames ? frame : frame - p.Sound.Frames + (p.Sound.Loop ?? 0)) * p.Scale));
    }

    public void Stop()
    {
        position.Stop();
        player?.Stop();
        player?.Dispose();
        player = null;
        if (playing is { } p)
        {
            p.Wave.Play(-1);
            p.Button.Text = "Play";
        }
        playing = null;
    }

    public void Dispose()
    {
        Stop();
        position.Dispose();
    }
}
