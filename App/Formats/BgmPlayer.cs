using System.Media;

namespace WiiUUnityTools;

/// <summary>
/// Plays a manual's background music as the console does: once from the start, then the looped part again and again.
/// </summary>
internal sealed class BgmPlayer : IDisposable
{
    private readonly System.Windows.Forms.Timer toLoop = new();
    private SoundPlayer? player;
    private byte[]? loop;
    private bool disposed;

    public BgmPlayer() => toLoop.Tick += (_, _) => Loop();

    public bool Playing => player is not null;

    /// <summary>Null when the file can't be played, and why.</summary>
    public string? Play(string file)
    {
        Stop();
        if (disposed) return null;
        Music music;
        try { music = Bgm.Read(File.ReadAllBytes(file)); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return "This manual has no music. Add some with Music…"; }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return $"The music can't be read: {e.Message}"; }
        if (music.Frames == 0) return "The music is empty.";
        var samples = music.Interleaved();
        try
        {
            player = new SoundPlayer(new MemoryStream(BootSound.Wav(new Sound(samples, 0), repeat: false, music.Rate)));
            player.Play();
        }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException)
        {
            Stop();
            return e.Message;
        }
        if (music.Loop is { } from && from < music.Frames)
        {
            loop = BootSound.Wav(new Sound(samples[(from * 2)..], 0), repeat: false, music.Rate);
            toLoop.Interval = Math.Max(1, (int)(music.Frames * 1000L / music.Rate));
            toLoop.Start();
        }
        return null;
    }

    private void Loop()
    {
        toLoop.Stop();
        if (player is null || loop is null) return;
        player.Dispose();
        player = new SoundPlayer(new MemoryStream(loop));
        try { player.PlayLooping(); }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException) { Stop(); }
    }

    public void Stop()
    {
        toLoop.Stop();
        player?.Stop();
        player?.Dispose();
        player = null;
        loop = null;
    }

    public void Dispose()
    {
        disposed = true;
        Stop();
        toLoop.Dispose();
    }
}
